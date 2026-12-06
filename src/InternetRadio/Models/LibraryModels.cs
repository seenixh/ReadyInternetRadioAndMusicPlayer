using System.Text.Json.Serialization;
using InternetRadio.Infrastructure;

namespace InternetRadio.Models;

/// <summary>A user-created list ("folder") of stations. A station can be in many lists.</summary>
public sealed class StationList : ObservableObject
{
    private string _name = "";
    private int _count;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value?.Trim() ?? ""); }
    public List<string> StationIds { get; set; } = new();

    [JsonIgnore]
    public int Count { get => _count; set => Set(ref _count, value); }
}

/// <summary>A song title seen in a stream's metadata.</summary>
public sealed class TrackHistoryEntry
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string? StationId { get; set; }
    public string StationName { get; set; } = "";
    public string Title { get; set; } = "";

    [JsonIgnore] public string TimeText => Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("d MMM HH:mm");
}

public sealed class LibraryData
{
    public int Version { get; set; } = 1;
    public List<Station> Stations { get; set; } = new();
    public List<StationList> Lists { get; set; } = new();
    public List<TrackHistoryEntry> History { get; set; } = new();
}

public sealed class AlarmSettings
{
    public bool Enabled { get; set; }
    public int Hour { get; set; } = 7;
    public int Minute { get; set; }
    public List<DayOfWeek> Days { get; set; } = new()
    {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday,
    };
    public string? StationId { get; set; }
    public int Volume { get; set; } = 50;
    public int FadeInMinutes { get; set; } = 2;
}

public sealed class AppSettings
{
    // Playback
    public int Volume { get; set; } = 70;
    public bool Muted { get; set; }
    public string? LastStationId { get; set; }
    public bool ResumeOnStartup { get; set; }
    public int NetworkCachingMs { get; set; } = 1500;
    /// <summary>The LibVLC preset the equalizer's faders came from; -1 once they've been moved (or never set).</summary>
    public int EqualizerPreset { get; set; } = -1;
    public string? EqualizerPresetName { get; set; }
    /// <summary>The equalizer is switched in.</summary>
    public bool EqualizerOn { get; set; }
    /// <summary>Gain of each of the 10 bands in dB; null until the equalizer has been used.</summary>
    public float[]? EqualizerBands { get; set; }
    public float EqualizerLevel { get; set; }
    public bool EqualizerLowCut { get; set; }
    public bool EqualizerFbq { get; set; } = true;
    /// <summary>How far the faders reach: 12 or 6 dB.</summary>
    public int EqualizerRange { get; set; } = 12;

    // General
    public string Theme { get; set; } = "System";
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public string? RecordingsFolder { get; set; }

    // Main window
    public double? MainLeft { get; set; }
    public double? MainTop { get; set; }
    public double? MainWidth { get; set; }
    public double? MainHeight { get; set; }
    public bool MainMaximized { get; set; }

    // Widget
    public bool WidgetVisible { get; set; } = true;
    public double? WidgetLeft { get; set; }
    public double? WidgetTop { get; set; }
    public bool WidgetTopmost { get; set; } = true;

    /// <summary>Stamp a groove across the modern radio's metal between its units (map, meters, analyzer, radio, equalizer).</summary>
    public bool WidgetGrooves { get; set; } = true;

    /// <summary>
    /// What the panel the radio's units sit in is made of: "Match" (the VU meters' metal) or one of the metals and
    /// woods in <see cref="Controls.PanelFinish.All"/>.
    /// </summary>
    public string PanelFinish { get; set; } = Controls.PanelFinish.MatchKey;
    public double WidgetScale { get; set; } = 0.9;
    public string WidgetBand { get; set; } = "all";
    public bool TuningStatic { get; set; } = true;

    /// <summary>"Modern" (album art screen) or "Vintage" (wooden table radio).</summary>
    public string WidgetStyle { get; set; } = "Modern";

    /// <summary>
    /// What the modern radio's screen shows: "Art", "Visualizer", "VisualizerPanel" (the album art, with the visualizer
    /// beside it in the controls' place while it plays) or "VisualizerFill" (the visualizer across the whole radio while
    /// it plays).
    /// </summary>
    public string WidgetScreen { get; set; } = "Art";

    /// <summary>What the world map shows: "Library" (your stations) or "Directory" (every station with a location).</summary>
    public string MapSource { get; set; } = "Library";

    // VU meters that sit with the radio
    public bool VuMeters { get; set; }
    /// <summary>One of Controls.VuTheme.All, e.g. "Emerald".</summary>
    public string VuMeterTheme { get; set; } = "Emerald";
    /// <summary>"Stereo" (left and right channels) or "Tone" (bass and treble).</summary>
    public string VuMeterMode { get; set; } = "Stereo";
    /// <summary>"Above" or "Below" the radio.</summary>
    public string VuMeterPosition { get; set; } = "Above";

    // Spectrum analyzer that sits with the radio
    public bool SpectrumAnalyzer { get; set; }
    /// <summary>One of Controls.SpectrumDeck.Looks, e.g. "Led".</summary>
    public string SpectrumLook { get; set; } = "Led";
    /// <summary>One of Controls.SpectrumDeck.Patterns, e.g. "Classic".</summary>
    public string SpectrumPattern { get; set; } = "Classic";
    /// <summary>"Above" or "Below" the radio.</summary>
    public string SpectrumPosition { get; set; } = "Above";

    // Graphic equalizer unit that sits with the radio
    public bool EqualizerUnit { get; set; }
    /// <summary>"Above" or "Below" the radio.</summary>
    public string EqualizerPosition { get; set; } = "Below";

    // World map unit that sits with the radio
    public bool WidgetMap { get; set; }
    /// <summary>"Above" or "Below" the radio.</summary>
    public string WidgetMapPosition { get; set; } = "Above";
    /// <summary>"Directory" (every station with a location) or "Library" (your stations).</summary>
    public string WidgetMapSource { get; set; } = "Directory";

    // Backlight: an LED strip behind the radio that lights up the wall around it
    public bool Backlight { get; set; }
    /// <summary>One of Controls.Backlight.Effects, e.g. "Breathe".</summary>
    public string BacklightEffect { get; set; } = "Breathe";
    /// <summary>The strip's colors, one or more, as #RRGGBB.</summary>
    public List<string> BacklightColors { get; set; } = new() { "#2E6BFF" };
    /// <summary>Take the colors from the album art instead.</summary>
    public bool BacklightAlbumColors { get; set; }
    /// <summary>From 0.05 (dim) to 1 (bright).</summary>
    public double BacklightBrightness { get; set; } = 0.7;
    /// <summary>How fast the effects move: 0.25 to 3 times normal.</summary>
    public double BacklightSpeed { get; set; } = 1;
    /// <summary>How far the light spreads: one of Controls.Backlight.Sizes, e.g. "Medium".</summary>
    public string BacklightSize { get; set; } = "Medium";

    // Album art and visualizer
    /// <summary>Look up cover art for the playing song online (sends artist and title to Apple iTunes and Deezer).</summary>
    public bool AlbumArtLookup { get; set; } = true;
    /// <summary>Seconds between visualizer presets; 0 keeps the same one.</summary>
    public int VisualizerPresetSeconds { get; set; } = 20;
    /// <summary>Preset category, e.g. "Fractal"; empty for all.</summary>
    public string? VisualizerCategory { get; set; }
    public int VisualizerFps { get; set; } = 60;
    /// <summary>Longest side of the visualizer's frames, in pixels.</summary>
    public int VisualizerMaxSize { get; set; } = 1280;

    // Timers
    public bool SleepFadeOut { get; set; } = true;
    public AlarmSettings Alarm { get; set; } = new();

    // Local weather
    public WeatherSettings Weather { get; set; } = new();
}

/// <summary>Where the user is, for finding local weather stations. Coordinates are stored rounded to about 10 km.</summary>
public sealed class WeatherSettings
{
    /// <summary>ISO country code; null means "use the Windows region".</summary>
    public string? CountryCode { get; set; }
    public string? State { get; set; }
    public string? Town { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public int RadiusKm { get; set; } = 160;

    /// <summary>"local", "country" or "all".</summary>
    public string Scope { get; set; } = "local";
}
