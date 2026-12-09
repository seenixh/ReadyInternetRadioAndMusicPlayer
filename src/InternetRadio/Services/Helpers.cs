using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace InternetRadio.Services;

/// <summary>"Start with Windows" via the current user's Run key.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "InternetRadio";

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --autostart");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Error("Updating startup registration failed", ex);
        }
    }

    /// <summary>
    /// When "Start with Windows" is on but points at a program file that's gone (the app was renamed, moved or
    /// reinstalled elsewhere), points it at this one. One that still exists is left alone.
    /// </summary>
    public static void Repair()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is not string command) return;
            string path = command.StartsWith('"') ? command[1..Math.Max(1, command.IndexOf('"', 1))] : command.Split(' ')[0];
            if (File.Exists(path)) return;
            key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --autostart");
            Log.Info($"Start with Windows pointed at a missing program ({path}); now points at this one");
        }
        catch (Exception ex)
        {
            Log.Error("Repairing startup registration failed", ex);
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) != null;
        }
        catch
        {
            return false;
        }
    }
}

public static class Shell
{
    /// <summary>Opens a web page or file with its default app. Only http(s) URLs and local paths are allowed.</summary>
    public static void Open(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        bool isWeb = Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        if (!isWeb && !File.Exists(target) && !Directory.Exists(target)) return;
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { App.ReportError("Couldn't open " + target, ex); }
    }

    /// <summary>Opens Windows Settings at its graphics page, where a PC with two graphics cards picks one for each app.</summary>
    public static void OpenGraphicsSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:display-advancedgraphics") { UseShellExecute = true }); }
        catch (Exception ex) { App.ReportError("Couldn't open Windows Settings", ex); }
    }

    /// <summary>Opens Windows Settings at the location privacy page.</summary>
    public static void OpenLocationSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:privacy-location") { UseShellExecute = true }); }
        catch (Exception ex) { App.ReportError("Couldn't open Windows Settings", ex); }
    }

    public static void ShowInExplorer(string path)
    {
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); }
        catch (Exception ex) { App.ReportError("Couldn't open Explorer", ex); }
    }
}

/// <summary>Short burst of radio static, played when tuning the widget between stations.</summary>
public static class TuningNoise
{
    private static readonly Dictionary<int, byte[]> Cache = new();
    private static SoundPlayer? _player;

    public static void Play(int volume)
    {
        if (volume <= 0) return;
        int bucket = Math.Clamp(volume / 10, 1, 10);
        if (!Cache.TryGetValue(bucket, out var wav))
        {
            wav = Build(bucket / 10.0);
            Cache[bucket] = wav;
        }
        try
        {
            _player?.Stop();
            _player = new SoundPlayer(new MemoryStream(wav));
            _player.Play();
        }
        catch { /* sound is cosmetic */ }
    }

    private static byte[] Build(double level)
    {
        const int rate = 22050;
        int samples = (int)(rate * 0.22);
        var rng = new Random(7);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataBytes = samples * 2;
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataBytes);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(dataBytes);

        double lp = 0;
        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / samples;
            double envelope = Math.Min(1, t * 25) * Math.Pow(1 - t, 1.6);
            double white = rng.NextDouble() * 2 - 1;
            lp = lp * 0.55 + white * 0.45;
            double crackle = rng.NextDouble() < 0.004 ? (rng.NextDouble() * 2 - 1) * 2.2 : 0;
            double whine = Math.Sin(i * 2 * Math.PI * (900 - 600 * t) / rate) * 0.08;
            double v = (lp + crackle + whine) * envelope * 0.22 * level;
            w.Write((short)Math.Clamp(v * short.MaxValue, short.MinValue, short.MaxValue));
        }
        w.Flush();
        return ms.ToArray();
    }
}

/// <summary>Downloads station logos once and keeps them on disk and in memory.</summary>
public static class FaviconCache
{
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> InFlight = new();
    private static readonly Dictionary<string, ImageSource> Memory = new();
    private static readonly LinkedList<string> MemoryOrder = new();
    private static readonly HashSet<string> Failed = new();
    private static readonly SemaphoreSlim Gate = new(6);
    private static readonly object Lock = new();
    private const int MemoryLimit = 1500;

    public static HttpClient? Http { get; set; }

    public static bool TryGetCached(string url, out ImageSource? image)
    {
        lock (Lock)
        {
            if (Memory.TryGetValue(url, out var img))
            {
                image = img;
                return true;
            }
            if (Failed.Contains(url))
            {
                image = null;
                return true;
            }
        }
        image = null;
        return false;
    }

    public static Task<ImageSource?> GetAsync(string url)
    {
        if (TryGetCached(url, out var cached)) return Task.FromResult(cached);
        return InFlight.GetOrAdd(url, u => Task.Run(() => LoadAsync(u)));
    }

    private static async Task<ImageSource?> LoadAsync(string url)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") ||
                uri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                MarkFailed(url);
                return null;
            }

            var file = Path.Combine(AppPaths.FaviconDir, Hash(url));
            byte[]? data = null;
            if (File.Exists(file))
            {
                data = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
            }
            else if (Http != null)
            {
                await Gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                    using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode && (resp.Content.Headers.ContentLength ?? 0) < 2_000_000)
                    {
                        data = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                        if (data.Length > 0 && data.Length < 2_000_000)
                        {
                            try { await File.WriteAllBytesAsync(file, data).ConfigureAwait(false); } catch { }
                        }
                    }
                }
                finally
                {
                    Gate.Release();
                }
            }

            if (data == null || data.Length == 0)
            {
                MarkFailed(url);
                return null;
            }

            var image = Decode(data);
            if (image == null)
            {
                MarkFailed(url);
                try { File.Delete(file); } catch { }
                return null;
            }
            lock (Lock)
            {
                Memory[url] = image;
                MemoryOrder.AddLast(url);
                while (MemoryOrder.Count > MemoryLimit)
                {
                    Memory.Remove(MemoryOrder.First!.Value);
                    MemoryOrder.RemoveFirst();
                }
            }
            return image;
        }
        catch
        {
            MarkFailed(url);
            return null;
        }
        finally
        {
            InFlight.TryRemove(url, out _);
        }
    }

    private static ImageSource? Decode(byte[] data)
    {
        try
        {
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(data);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 96;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp.PixelWidth >= 8 ? bmp : null;
        }
        catch
        {
            return null;
        }
    }

    private static void MarkFailed(string url)
    {
        lock (Lock) Failed.Add(url);
    }

    private static string Hash(string url)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(url));
        return Convert.ToHexString(bytes) + ".img";
    }
}
