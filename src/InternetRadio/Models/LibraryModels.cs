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
public sealed class TrackHistoryEntry : ObservableObject
{
    private string? _ratingKey;
    private bool _keyKnown;

    public DateTime Time { get; set; } = DateTime.Now;
    public string? StationId { get; set; }
    public string StationName { get; set; } = "";
    public string Title { get; set; } = "";

    [JsonIgnore] public string TimeText => Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("d MMM HH:mm");

    /// <summary>What the song's rating is kept under (the same as when it played).</summary>
    [JsonIgnore]
    public string? RatingKey
    {
        get
        {
            if (!_keyKnown)
            {
                _ratingKey = Services.SongKey.ForLine(Title, StationName);
                _keyKnown = true;
            }
            return _ratingKey;
        }
    }

    /// <summary>The user's rating, 0 (none) to 5 stars in quarter steps.</summary>
    [JsonIgnore]
    public double Rating
    {
        get => Services.SongRatingsService.Shared?.Get(RatingKey) ?? 0;
        set
        {
            var parsed = Services.AlbumArtService.Parse(Title, StationName);
            Services.SongRatingsService.Shared?.Set(RatingKey, value, parsed?.Artist, parsed?.Title ?? Title);
        }
    }

    public void RaiseRating() => OnPropertyChanged(nameof(Rating));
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

/// <summary>One station's own equalizer settings.</summary>
public sealed class EqualizerSnapshot
{
    public bool On { get; set; }
    public float[]? Bands { get; set; }
    public float Level { get; set; }
    public bool LowCut { get; set; }
    public int Range { get; set; } = 12;
    public int Preset { get; set; } = -1;
    public string? PresetName { get; set; }
}

/// <summary>A recording that starts on its own: once on a date, or on some days of every week.</summary>
public sealed class ScheduledRecording
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? StationId { get; set; }
    public string StationName { get; set; } = "";
    public int Hour { get; set; } = 20;
    public int Minute { get; set; }
    public int DurationMinutes { get; set; } = 60;
    /// <summary>The day to record on, for a recording that happens once; null when it repeats on <see cref="Days"/>.</summary>
    public DateTime? Date { get; set; }
    public List<DayOfWeek> Days { get; set; } = new();
    public bool Enabled { get; set; } = true;
    /// <summary>When the last recording of this schedule began.</summary>
    public DateTime? LastStarted { get; set; }
}

/// <summary>A song someone liked while it played.</summary>
public sealed class LikedSong : ObservableObject
{
    private System.Windows.Media.ImageSource? _coverImage;
    private bool _coverLoaded;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Time { get; set; } = DateTime.Now;
    /// <summary>The song as the station announced it, e.g. "Artist - Title".</summary>
    public string Line { get; set; } = "";
    public string? Artist { get; set; }
    public string? Title { get; set; }
    public string? Album { get; set; }
    public string? Year { get; set; }
    public string? StationId { get; set; }
    public string StationName { get; set; } = "";
    /// <summary>The cover's file name in the liked songs folder, when there was one.</summary>
    public string? Cover { get; set; }

    [JsonIgnore] public string TimeText => Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("d MMM yyyy");
    [JsonIgnore] public string SongTitle => string.IsNullOrEmpty(Title) ? Line : Title;
    [JsonIgnore] public string ArtistText => Artist ?? "";
    [JsonIgnore] public string AlbumText => string.IsNullOrEmpty(Album) ? "" : string.IsNullOrEmpty(Year) ? Album : $"{Album} ({Year})";

    /// <summary>
    /// What the song's rating is kept under: the same key the song had while it played (a station's line, or the
    /// artist and title of a song from My music).
    /// </summary>
    [JsonIgnore]
    public string? RatingKey => StationName == "My music"
        ? Services.SongKey.For(Artist, Title, Line)
        : Services.SongKey.ForLine(Line, StationName);

    /// <summary>The user's rating, 0 (none) to 5 stars in quarter steps.</summary>
    [JsonIgnore]
    public double Rating
    {
        get => Services.SongRatingsService.Shared?.Get(RatingKey) ?? 0;
        set => Services.SongRatingsService.Shared?.Set(RatingKey, value, Artist, Title ?? Line);
    }

    public void RaiseRating() => OnPropertyChanged(nameof(Rating));

    /// <summary>The cover, small, read into memory so the file can still be deleted.</summary>
    [JsonIgnore]
    public System.Windows.Media.ImageSource? CoverImage
    {
        get
        {
            if (_coverLoaded) return _coverImage;
            _coverLoaded = true;
            if (Cover == null) return null;
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 96;
                bmp.UriSource = new Uri(System.IO.Path.Combine(Services.AppPaths.LikedCoversDir, Cover));
                bmp.EndInit();
                bmp.Freeze();
                _coverImage = bmp;
            }
            catch { }
            return _coverImage;
        }
    }

    /// <summary>Shows what was added to it since (the album or the cover).</summary>
    public void Refresh()
    {
        _coverLoaded = false;
        _coverImage = null;
        OnPropertyChanged(string.Empty);
    }
}

public sealed class AppSettings
{
    // Playback
    public int Volume { get; set; } = 70;
    public bool Muted { get; set; }
    public string? LastStationId { get; set; }
    public bool ResumeOnStartup { get; set; }

    /// <summary>Ratings can be given in quarter stars (¼, ½, ¾), not just whole stars.</summary>
    public bool PartialStars { get; set; }

    /// <summary>The order the user dragged the tabs of a tabbed page into ("stations", "history"), by page name.</summary>
    public Dictionary<string, List<string>> TabOrder { get; set; } = new();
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
    /// <summary>Each station keeps its own equalizer; the settings above are then the standard one for the rest.</summary>
    public bool EqualizerPerStation { get; set; }
    /// <summary>The equalizer of each station that has its own, by station id ("music" for the songs in My music).</summary>
    public Dictionary<string, EqualizerSnapshot> StationEqualizers { get; set; } = new();

    /// <summary>Evens out how loud stations are, turning loud ones down and quiet ones up.</summary>
    public bool VolumeLeveling { get; set; } = true;
    /// <summary>How loud each station has been measured to be (dB below full scale), so leveling starts it at the right volume.</summary>
    public Dictionary<string, double> StationLoudness { get; set; } = new();

    /// <summary>The sound device to play through (its Windows endpoint id); null plays through the Windows default.</summary>
    public string? AudioDevice { get; set; }
    /// <summary>That device's name, to show while it's unplugged.</summary>
    public string? AudioDeviceName { get; set; }

    // General
    public string Theme { get; set; } = "System";
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public string? RecordingsFolder { get; set; }

    // Export (see Services.ExportService)
    /// <summary>Export everything to <see cref="AutoExportFolder"/> on a schedule.</summary>
    public bool AutoExport { get; set; }
    public string? AutoExportFolder { get; set; }
    /// <summary>How often: "Day", "Week" or "Month".</summary>
    public string AutoExportEvery { get; set; } = "Week";
    /// <summary>How many of the newest exports to keep in the folder; 0 keeps them all.</summary>
    public int AutoExportKeep { get; set; } = 10;
    public DateTime? LastAutoExport { get; set; }
    public string? LastAutoExportFile { get; set; }
    /// <summary>Why the last scheduled export failed, until one works.</summary>
    public string? LastAutoExportError { get; set; }
    /// <summary>Recordings that start on their own at a set time, once or every week.</summary>
    public List<ScheduledRecording> ScheduledRecordings { get; set; } = new();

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

    /// <summary>
    /// Widget mode: the radio sits on the desktop with no title bar and stays off the taskbar, and the app's shortcut
    /// opens the library. Off (app mode), the radio is the app's main window, with a title bar. Null until the app has
    /// settled it: a new install starts in app mode, and an update from a version without it keeps the widget.
    /// </summary>
    public bool? WidgetMode { get; set; }

    /// <summary>Stamp a groove across the modern radio's metal between its units (map, meters, analyzer, radio, equalizer).</summary>
    public bool WidgetGrooves { get; set; } = true;

    /// <summary>How many times a second the radio's meters, analyzer, equalizer and backlight redraw (30, 20 or 15).</summary>
    public int WidgetFps { get; set; } = 30;

    /// <summary>
    /// What the panel the radio's units sit in is made of: "Match" (the VU meters' metal) or one of the metals and
    /// woods in <see cref="Controls.PanelFinish.All"/>.
    /// </summary>
    public string PanelFinish { get; set; } = Controls.PanelFinish.MatchKey;
    /// <summary>The color of the radio's text: "Default" (each radio's own), "Album" (the album art's) or "#RRGGBB".</summary>
    public string RadioTextColor { get; set; } = Controls.RadioText.DefaultKey;
    /// <summary>The symbols and labels on the radio's keys take the text's color too.</summary>
    public bool RadioKeysMatchText { get; set; }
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

    /// <summary>The radio has a WX key for the weather band (and, with alerts on, the alert light).</summary>
    public bool WidgetWxKey { get; set; } = true;

    /// <summary>Check the US National Weather Service for alerts at the user's area. Off until the user turns it on.</summary>
    public bool WeatherAlerts { get; set; }

    /// <summary>Which alerts to show: "Warnings", "Watches" (warnings and watches) or "All".</summary>
    public string WeatherAlertLevel { get; set; } = "Watches";

    /// <summary>A Windows notification when a new alert arrives.</summary>
    public bool WeatherAlertNotify { get; set; } = true;

    /// <summary>A severe warning that arrives while the radio plays switches it to the weather band.</summary>
    public bool WeatherAlertInterrupt { get; set; }

    /// <summary>Which warnings interrupt: "Both" (severe and extreme), "Extreme" or "Severe".</summary>
    public string WeatherAlertInterruptFor { get; set; } = "Both";
}

/// <summary>Where the user is, for finding local weather stations. Coordinates are stored rounded to about 10 km.</summary>
public sealed class WeatherSettings
{
    /// <summary>ISO country code; null means "use the Windows region".</summary>
    public string? CountryCode { get; set; }
    public string? State { get; set; }
    public string? Town { get; set; }

    /// <summary>The ZIP or postal code the coordinates were found from; null when they came from Windows or aren't set.</summary>
    public string? PostalCode { get; set; }

    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    /// <summary>How far to look, 32 to 241 km (20 to 150 miles); 161 km is 100 miles.</summary>
    public int RadiusKm { get; set; } = 161;

    /// <summary>"local", "country" or "all".</summary>
    public string Scope { get; set; } = "local";
}
