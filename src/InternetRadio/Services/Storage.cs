using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using InternetRadio.Models;

namespace InternetRadio.Services;

public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "InternetRadio");

    public static string CacheDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InternetRadio", "Cache");

    public static string LibraryFile => Path.Combine(DataDir, "library.json");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string WeatherFile => Path.Combine(DataDir, "weather.json");
    public static string LikedFile => Path.Combine(DataDir, "liked.json");
    public static string LocalStationsFile => Path.Combine(DataDir, "local.json");
    public static string RatingsFile => Path.Combine(DataDir, "ratings.json");
    public static string StationRatingsFile => Path.Combine(DataDir, "station-ratings.json");
    /// <summary>The covers of liked songs, kept so they stay when the album art cache is cleared out.</summary>
    public static string LikedCoversDir => Path.Combine(DataDir, "Liked covers");
    public static string LogFile => Path.Combine(DataDir, "app.log");
    public static string FaviconDir => Path.Combine(CacheDir, "logos");
    public static string ArtDir => Path.Combine(CacheDir, "art");

    /// <summary>Where people can drop their own Milkdrop presets (.milk files) for the visualizer.</summary>
    public static string PresetsDir => Path.Combine(DataDir, "Presets");

    public static string DefaultRecordingsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Internet Radio Recordings");

    static AppPaths()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(FaviconDir);
            Directory.CreateDirectory(ArtDir);
        }
        catch { /* surfaced later when saving */ }
    }
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message}: {Describe(ex)}");

    private static string Describe(Exception ex)
    {
        var text = $"{ex.GetType().Name}: {ex.Message}";
        for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
            text += $" ---> {inner.GetType().Name}: {inner.Message}";
        return text + Environment.NewLine + ex.StackTrace;
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var file = AppPaths.LogFile;
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 1_000_000)
                    File.Move(file, file + ".old", true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never throw */ }
    }
}

public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly JsonSerializerOptions IndentedOptions = new(Options) { WriteIndented = true };

    public static T? Load<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(stream, Options);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not read {path}", ex);
            try { File.Copy(path, $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}", true); } catch { }
            return null;
        }
    }

    /// <summary>Writes to a temp file first, then swaps it in, so a crash never leaves a half-written file.</summary>
    public static void Save<T>(string path, T data, bool indented = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var stream = File.Create(tmp))
            JsonSerializer.Serialize(stream, data, indented ? IndentedOptions : Options);
        File.Move(tmp, path, true);
    }
}

public sealed class SettingsService
{
    private readonly DispatcherTimer _timer;

    public SettingsService()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _timer.Tick += (_, _) => SaveNow();
    }

    public AppSettings Current { get; private set; } = new();

    /// <summary>There were no settings to load: the app is running for the first time on this PC (for this user).</summary>
    public bool IsFirstRun { get; private set; }

    public void Load()
    {
        var loaded = JsonStore.Load<AppSettings>(AppPaths.SettingsFile);
        IsFirstRun = loaded == null && !File.Exists(AppPaths.SettingsFile);
        Current = loaded ?? new AppSettings();
        Current.Alarm ??= new AlarmSettings();
        Current.Alarm.Days ??= new List<DayOfWeek>();
        Current.StationEqualizers ??= new();
        Current.StationLoudness ??= new();
        Current.SpectrumColors ??= new();
        Current.SpectrumBackgrounds ??= new();
        Current.VuMeterLamps ??= new();
        Current.VuMeterFaces ??= new();
        Current.VuMeterDomes ??= new();
        Current.StationPresets ??= new();
        Current.ColumnSorts ??= new();
        Current.ColumnOrders ??= new();
        Current.HiddenColumns ??= new();
        Current.ScheduledRecordings ??= new();
        foreach (var r in Current.ScheduledRecordings) r.Days ??= new List<DayOfWeek>();
    }

    /// <summary>Debounced save.</summary>
    public void Save()
    {
        _timer.Stop();
        _timer.Start();
    }

    public void SaveNow()
    {
        _timer.Stop();
        try { JsonStore.Save(AppPaths.SettingsFile, Current, indented: true); }
        catch (Exception ex) { Log.Error("Saving settings failed", ex); }
    }
}
