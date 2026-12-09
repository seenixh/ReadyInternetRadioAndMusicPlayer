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
    private bool _inLibrary;

    /// <summary>What a song from My music is kept under as a station ("music:…"), so its entries are known as songs.</summary>
    public const string MusicPrefix = "music:";

    public DateTime Time { get; set; } = DateTime.Now;
    public string? StationId { get; set; }
    public string StationName { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>The station's stream, so it's still known once added to the library or forgotten by Recently played. None for My music.</summary>
    public string? StationUrl { get; set; }

    /// <summary>A song from My music: what its rating is kept under there (the history works it out from the title otherwise).</summary>
    public string? SongKey { get; set; }

    /// <summary>The song played on a station in the library, or came from My music. Kept up to date by the library.</summary>
    [JsonIgnore] public bool InLibrary { get => _inLibrary; set => Set(ref _inLibrary, value); }

    [JsonIgnore] public bool IsMusic => StationId?.StartsWith(MusicPrefix, StringComparison.Ordinal) == true;

    [JsonIgnore] public string TimeText => Time.Date == DateTime.Today ? Clock.Time(Time) : $"{Time:d MMM} {Clock.Time(Time)}";

    /// <summary>The time format changed: the time is shown again.</summary>
    public void RefreshTime() => OnPropertyChanged(nameof(TimeText));

    /// <summary>What the song's rating is kept under (the same as when it played).</summary>
    [JsonIgnore]
    public string? RatingKey
    {
        get
        {
            if (!_keyKnown)
            {
                _ratingKey = SongKey ?? Services.SongKey.ForLine(Title, StationName);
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

    /// <summary>Stations played that aren't in the library, for Recently played and Most played.</summary>
    public List<Station> Played { get; set; } = new();
}

/// <summary>A column a page's list is sorted by, and which way.</summary>
public sealed class ColumnSort
{
    /// <summary>The property sorted on: the column's sort member path.</summary>
    public string Path { get; set; } = "";
    public bool Descending { get; set; }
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

    [JsonIgnore] public string TimeText => Time.Date == DateTime.Today ? Clock.Time(Time) : Time.ToString("d MMM yyyy");

    /// <summary>The time format changed: the time is shown again.</summary>
    public void RefreshTime() => OnPropertyChanged(nameof(TimeText));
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

    /// <summary>
    /// The stations on the radio's preset buttons (1 to 12), by station id, in button order (null for an empty one).
    /// </summary>
    public List<string?> StationPresets { get; set; } = new();

    /// <summary>The radio shows a second row of preset buttons, 7 to 12, under the first.</summary>
    public bool SecondPresetRow { get; set; }

    /// <summary>
    /// The countries (two-letter codes) the radio's random key picks stations from. Empty, it picks from every station.
    /// </summary>
    public List<string> RandomCountries { get; set; } = new();

    /// <summary>The random key picks from every station in the world (the world map's), not just your own.</summary>
    public bool RandomFromWorld { get; set; }
    public bool ResumeOnStartup { get; set; }

    /// <summary>Song history keeps the songs played from My music too. Off, they're left out (and the ones there are hidden).</summary>
    public bool HistoryKeepsMusic { get; set; } = true;

    /// <summary>Ratings can be given in quarter stars (¼, ½, ¾), not just whole stars.</summary>
    public bool PartialStars { get; set; }

    /// <summary>The order the user dragged the tabs of a tabbed page into ("stations", "history"), by page name.</summary>
    public Dictionary<string, List<string>> TabOrder { get; set; } = new();

    /// <summary>
    /// The column each page's list was last sorted by, by page ("recently-played", "list:&lt;id&gt;", "song-history"…),
    /// first column first. A page that isn't here shows its own order.
    /// </summary>
    public Dictionary<string, List<ColumnSort>> ColumnSorts { get; set; } = new();

    /// <summary>
    /// The order the user dragged each page's columns into, by page ("library" for all the library's pages), as column
    /// headers. A page that isn't here shows its columns in their own order.
    /// </summary>
    public Dictionary<string, List<string>> ColumnOrders { get; set; } = new();

    /// <summary>
    /// The columns the user hid on each page (right-click a column header), by page as <see cref="ColumnOrders"/> is
    /// ("library" for all the library's pages), as column headers. A page that isn't here shows all its columns.
    /// </summary>
    public Dictionary<string, List<string>> HiddenColumns { get; set; } = new();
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
    /// <summary>Times of day read "16:30" rather than "4:30 PM" (the default).</summary>
    public bool Use24HourClock { get; set; }
    /// <summary>Draw the app's windows on the processor instead of the graphics card (the default), for a graphics
    /// driver that draws them wrong. It takes effect when the app starts. The visualizer uses the graphics card either way.</summary>
    public bool DrawOnProcessor { get; set; }
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    /// <summary>The version that last ran, so the app can say when it was updated.</summary>
    public string? LastVersion { get; set; }
    /// <summary>
    /// The update last installed as Windows started the app: tried once that way, so a failing one can't keep the app
    /// from starting (it's still installed when the app closes).
    /// </summary>
    public string? UpdateTriedAtStart { get; set; }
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

    /// <summary>
    /// Stand the modern radio's units on feet: each is a piece of its own, standing on the piece below, as the vintage
    /// radio's are. Off (the default), they share one panel.
    /// </summary>
    public bool WidgetFeet { get; set; }

    /// <summary>How many times a second the radio's meters, analyzer, equalizer and backlight redraw (30, 20 or 15).</summary>
    public int WidgetFps { get; set; } = 30;

    /// <summary>
    /// What the panel the radio's units sit in is made of: "Match" (the VU meters' metal) or one of the metals, woods
    /// or carbon fiber in <see cref="Controls.PanelFinish.All"/>.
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
    /// <summary>Clicking a dot on the world map marks it, so you can see which stations you've tried.</summary>
    public bool MapMarkClicked { get; set; } = true;
    /// <summary>How a clicked dot is marked: "Line" (a line through it) or "Color" (another color).</summary>
    public string MapMarkStyle { get; set; } = "Line";
    /// <summary>The marks on clicked dots are kept but not shown, on the World map page and the radio's map.</summary>
    public bool MapMarksHidden { get; set; }
    /// <summary>The World map page's key is open (it stays open until closed).</summary>
    public bool MapKeyOpen { get; set; }

    // VU meters that sit with the radio
    public bool VuMeters { get; set; }
    /// <summary>One of Controls.VuTheme.All, e.g. "Emerald".</summary>
    public string VuMeterTheme { get; set; } = "Emerald";
    /// <summary>"Stereo" (left and right channels) or "Tone" (bass and treble).</summary>
    public string VuMeterMode { get; set; } = "Stereo";
    /// <summary>"Above" or "Below" the radio.</summary>
    public string VuMeterPosition { get; set; } = "Above";
    /// <summary>
    /// The lamp color chosen for each look, by look key (see Controls.VuColors): a preset's key, "Album", or
    /// "#RRGGBB". A look that isn't here keeps its own lamps.
    /// </summary>
    public Dictionary<string, string> VuMeterLamps { get; set; } = new();
    /// <summary>
    /// The meter face color chosen for each look, by look key (see Controls.VuColors): a preset's key, "Album", or
    /// "#RRGGBB". A look that isn't here keeps its own faces.
    /// </summary>
    public Dictionary<string, string> VuMeterFaces { get; set; } = new();
    /// <summary>
    /// The color chosen for the glowing domes at the bottom of the meters, for each look, by look key (see
    /// Controls.VuColors): a preset's key, "Album", or "#RRGGBB". A look that isn't here lights its domes like its lamps.
    /// </summary>
    public Dictionary<string, string> VuMeterDomes { get; set; } = new();
    /// <summary>The meters have their glowing domes; without them the needles rise from the faces' bottom edges.</summary>
    public bool VuMeterDomesOn { get; set; } = true;
    /// <summary>
    /// The meters and the spectrum analyzer on one piece, while both are shown: "Apart" (each on a piece of its own),
    /// "MetersLeft" (both meters, then the analyzer), "MetersRight" (the analyzer, then both meters) or "MetersAround"
    /// (the analyzer between the two meters), or "StackedLeft" and "StackedRight" (the meters one above the other, then
    /// the analyzer, or the other way round). See Controls.MeterSpectrumPanel.
    /// </summary>
    public string MetersWithSpectrum { get; set; } = "Apart";
    /// <summary>
    /// How tall the stacked meters are beside the analyzer, from 1 (as tall as the analyzer) to 2 (twice that), as
    /// dragged by their grab bar.
    /// </summary>
    public double StackedMetersHeight { get; set; } = 1;
    /// <summary>
    /// What plays inside the meters, behind their scales and needles: "None", "Visualizer" or "Spectrum" (an analyzer
    /// in each meter, in the analyzer's look and colors). See Controls.MeterBackdrop.
    /// </summary>
    public string VuMeterBackdrop { get; set; } = "None";
    /// <summary>How strongly what plays inside the meters shows, from 0.1 (faint) to 1 (in place of the faces).</summary>
    public double VuMeterBackdropOpacity { get; set; } = 0.5;

    // Spectrum analyzer that sits with the radio
    public bool SpectrumAnalyzer { get; set; }
    /// <summary>One of Controls.SpectrumDeck.Looks, e.g. "Led".</summary>
    public string SpectrumLook { get; set; } = "Led";
    /// <summary>One of Controls.SpectrumDeck.Patterns, e.g. "Classic".</summary>
    public string SpectrumPattern { get; set; } = "Classic";
    /// <summary>How tall the analyzer is, from 1 (its usual height) to 2 (twice that), as dragged by its grab bar.</summary>
    public double SpectrumHeight { get; set; } = 1;
    /// <summary>
    /// The bar colors chosen for each look, by look key (see Controls.SpectrumPalette): a preset's key, "Album", or
    /// "#RRGGBB,#RRGGBB,#RRGGBB" (foot, top, peak). A look that isn't here keeps its own colors.
    /// </summary>
    public Dictionary<string, string> SpectrumColors { get; set; } = new();
    /// <summary>
    /// The background color chosen for each look's display, by look key (see Controls.SpectrumBackground): a preset's
    /// key, "Album", or "#RRGGBB". A look that isn't here keeps its own background.
    /// </summary>
    public Dictionary<string, string> SpectrumBackgrounds { get; set; } = new();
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

    /// <summary>
    /// The order of the radio's pieces, top to bottom: "map", "meters", "spectrum", "equalizer" and "radio", as the user
    /// dragged them by their grips. Null: the order from each unit's position (above or below the radio). The positions
    /// always agree with it: a piece before "radio" is above it.
    /// </summary>
    public List<string>? WidgetOrder { get; set; }
    /// <summary>"Directory" (every station with a location) or "Library" (your stations).</summary>
    public string WidgetMapSource { get; set; } = "Directory";
    /// <summary>The key to the radio's map is open (KEY, or World map in the radio's menu; it stays open until closed).</summary>
    public bool WidgetMapKeyOpen { get; set; }
    /// <summary>The size of the radio map's key, as a scale of its standard size (resized with its grip or Ctrl + wheel).</summary>
    public double WidgetMapKeyScale { get; set; } = 1;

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
