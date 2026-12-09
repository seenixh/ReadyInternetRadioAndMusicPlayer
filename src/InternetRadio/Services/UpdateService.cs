using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Threading;

namespace InternetRadio.Services;

/// <summary>
/// Silent updates. A minute after the app starts, and every 12 hours while it runs, it asks GitHub for the app's newest
/// release (seenixh/ReadyRadio). When that's newer than this version, it downloads the release's installer in the
/// background and keeps it only if it matches the SHA-256 checksum published with it. The installer then runs with no
/// windows when the app closes, or, when Windows starts the app, before it starts (the app comes back by itself once the
/// update is in). Nothing asks or pops up; the log says what happened. Turned off in Settings, it does none of this.
/// </summary>
public sealed class UpdateService
{
    private const string LatestRelease = "https://api.github.com/repos/seenixh/ReadyRadio/releases/latest";
    private const string InstallerPrefix = "ReadyRadio-Setup-";
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Every = TimeSpan.FromHours(12);

    private readonly HttpClient _http;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _timer;

    public UpdateService(HttpClient http, SettingsService settings)
    {
        _http = http;
        _settings = settings;
        _timer = new DispatcherTimer { Interval = FirstCheck };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = Every;
            if (_settings.Current.AutoUpdate) await CheckAsync();
        };
    }

    /// <summary>This version of the app.</summary>
    public static Version Current { get; } = Plain(typeof(App).Assembly.GetName().Version) ?? new Version(0, 0, 0);

    /// <summary>Where a downloaded installer waits: %LOCALAPPDATA%\InternetRadio\Updates (not part of an export).</summary>
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InternetRadio", "Updates");

    /// <summary>Names the installer an update started, while it runs, so the app opened meanwhile waits for it.</summary>
    private static string InstallingFile => Path.Combine(Folder, "installing");

    public bool IsChecking { get; private set; }

    /// <summary>What the Settings page says about updates.</summary>
    public string Status { get; private set; } = "";

    /// <summary>The status changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Clears out installers of versions that are in now (or older), then looks for a newer one on a timer.</summary>
    public void Start()
    {
        try
        {
            if (Directory.Exists(Folder))
            {
                foreach (string file in Directory.GetFiles(Folder))
                {
                    string name = Path.GetFileName(file);
                    bool stale = name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                                 || (VersionOf(name) is { } v && v <= Current);
                    if (stale) File.Delete(file);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Clearing old updates failed", ex);
        }
        ShowState();
        _timer.Start();
    }

    /// <summary>Automatic updates were turned on or off in Settings.</summary>
    public void SettingChanged()
    {
        ShowState();
        if (_settings.Current.AutoUpdate && !IsChecking) _ = CheckAsync();
    }

    private void ShowState()
    {
        if (!_settings.Current.AutoUpdate) SetStatus("Automatic updates are off.");
        else if (FindReady() is { } ready) SetStatus(ReadyText(ready.Version));
        else if (Status.Length == 0 || Status.StartsWith("Automatic", StringComparison.Ordinal))
            SetStatus("Updates install by themselves when there's a new version.");
    }

    private static string ReadyText(Version v) =>
        $"Version {v.ToString(3)} is downloaded and installs when you close the app.";

    /// <summary>
    /// Asks GitHub for the newest release, and when it's newer than this version, downloads and checks its installer
    /// (once: a checked installer that's already here is kept).
    /// </summary>
    public async Task CheckAsync()
    {
        if (IsChecking) return;
        IsChecking = true;
        SetStatus("Checking for updates…");
        try
        {
            using var asking = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _http.SendAsync(request, asking.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(asking.Token));
            var release = json.RootElement;
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            string number = tag.TrimStart('v', 'V');
            if (Plain(Version.TryParse(number, out var parsed) ? parsed : null) is not { } latest)
                throw new InvalidDataException($"The newest release's tag isn't a version number: {tag}");
            if (latest <= Current)
            {
                SetStatus($"Up to date (checked {DateTime.Now:t}).");
                return;
            }

            string name = InstallerPrefix + number + ".exe";
            string? exeUrl = null, sumUrl = null;
            long size = 0;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                string? assetName = asset.GetProperty("name").GetString();
                if (string.Equals(assetName, name, StringComparison.OrdinalIgnoreCase))
                {
                    exeUrl = asset.GetProperty("browser_download_url").GetString();
                    size = asset.GetProperty("size").GetInt64();
                }
                else if (string.Equals(assetName, name + ".sha256", StringComparison.OrdinalIgnoreCase))
                    sumUrl = asset.GetProperty("browser_download_url").GetString();
            }
            if (exeUrl == null || sumUrl == null)
            {
                Log.Info($"Version {number} is out, but its release has no installer with a checksum: not updating");
                SetStatus($"Version {number} is out, but it can't install by itself. Get it from the project's page on GitHub.");
                return;
            }

            string file = Path.Combine(Folder, name);
            if (IsChecked(file))
            {
                SetStatus(ReadyText(latest));
                return;
            }
            string sum = await _http.GetStringAsync(sumUrl, asking.Token);
            string want = sum.Trim().Split(' ', '\t')[0].ToLowerInvariant();
            if (want.Length != 64) throw new InvalidDataException("The release's checksum file has no SHA-256 in it");

            SetStatus($"Downloading version {number}…");
            Log.Info($"Downloading the update to version {number}");
            string got = await Task.Run(() => DownloadAsync(exeUrl, file + ".part"));
            long length = new FileInfo(file + ".part").Length;
            if (got != want || length != size)
            {
                File.Delete(file + ".part");
                throw new InvalidDataException($"The downloaded installer for {number} doesn't match its checksum, so it was thrown away");
            }
            File.Move(file + ".part", file, overwrite: true);
            File.WriteAllText(file + ".ok", got);
            Log.Info($"The update to version {number} is downloaded and checked: it installs when the app closes");
            SetStatus(ReadyText(latest));
        }
        catch (Exception ex)
        {
            Log.Error("Checking for updates failed", ex);
            SetStatus("Couldn't check for updates just now. The app tries again later.");
        }
        finally
        {
            IsChecking = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Downloads the installer to <paramref name="part"/>, and gives its SHA-256 (lowercase hex).</summary>
    private async Task<string> DownloadAsync(string url, string part)
    {
        Directory.CreateDirectory(Folder);
        using var downloading = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using (var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, downloading.Token).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(downloading.Token).ConfigureAwait(false);
            await using var target = File.Create(part);
            await source.CopyToAsync(target, downloading.Token).ConfigureAwait(false);
        }
        await using var read = File.OpenRead(part);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(read, downloading.Token).ConfigureAwait(false));
    }

    private static bool IsChecked(string file) => File.Exists(file) && File.Exists(file + ".ok");

    /// <summary>A downloaded, checked installer for a version newer than this one, if one is waiting.</summary>
    public static (Version Version, string File)? FindReady()
    {
        try
        {
            if (!Directory.Exists(Folder)) return null;
            return Directory.GetFiles(Folder, InstallerPrefix + "*.exe")
                .Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && IsChecked(f))
                .Select(f => (Version: VersionOf(Path.GetFileName(f)), File: f))
                .Where(u => u.Version != null && u.Version > Current)
                .OrderByDescending(u => u.Version)
                .Select(u => ((Version, string)?)(u.Version!, u.File))
                .FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Error("Looking for a downloaded update failed", ex);
            return null;
        }
    }

    /// <summary>
    /// Starts a waiting update's installer, with no windows. With <paramref name="relaunch"/>, the installer starts the
    /// app again once it's done ("autostart" starts it as Windows does). False when there's none, or it can't start.
    /// </summary>
    public static bool Install((Version Version, string File) update, string? relaunch = null)
    {
        try
        {
            string log = Path.Combine(Folder, $"install-{update.Version.ToString(3)}.log");
            string args = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG=\"{log}\"";
            if (relaunch != null) args += " /RELAUNCH=" + relaunch;
            using var setup = Process.Start(new ProcessStartInfo(update.File, args) { UseShellExecute = true, WorkingDirectory = Folder });
            if (setup == null) return false;
            File.WriteAllText(InstallingFile, setup.Id.ToString());
            Log.Info($"Installing the update to version {update.Version.ToString(3)}" + (relaunch != null ? ", then starting again" : ""));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Starting the update's installer failed", ex);
            return false;
        }
    }

    /// <summary>
    /// The app was opened while an update it started is still installing: waits for that to finish (a few seconds,
    /// at most 3 minutes) before going on, so it doesn't run from files being replaced.
    /// </summary>
    public static void WaitForInstaller()
    {
        try
        {
            if (!File.Exists(InstallingFile)) return;
            if (int.TryParse(File.ReadAllText(InstallingFile).Trim(), out int id))
            {
                try
                {
                    using var setup = Process.GetProcessById(id);
                    if (setup.ProcessName.StartsWith(InstallerPrefix, StringComparison.OrdinalIgnoreCase))
                        setup.WaitForExit(TimeSpan.FromMinutes(3));
                }
                catch (ArgumentException)
                {
                    // It's finished
                }
            }
            File.Delete(InstallingFile);
        }
        catch (Exception ex)
        {
            Log.Error("Waiting for an update to finish installing failed", ex);
        }
    }

    /// <summary>"ReadyRadio-Setup-1.3.0.exe" (or its ".ok" or ".log" files) → 1.3.0.</summary>
    private static Version? VersionOf(string name)
    {
        if (!name.StartsWith(InstallerPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        string rest = name[InstallerPrefix.Length..];
        int end = rest.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (end < 0) return null;
        return Plain(Version.TryParse(rest[..end], out var v) ? v : null);
    }

    /// <summary>Major, minor and build only, so 1.2.0 and 1.2.0.0 are the same version.</summary>
    private static Version? Plain(Version? v) => v == null ? null : new Version(v.Major, v.Minor, Math.Max(0, v.Build));

    private void SetStatus(string text)
    {
        Status = text;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
