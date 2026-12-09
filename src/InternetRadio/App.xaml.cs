using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using InternetRadio.Services;
using InternetRadio.Services.Visualizer;
using InternetRadio.ViewModels;
using InternetRadio.Views;
using LibVLCSharp.Shared;

namespace InternetRadio;

public partial class App : Application
{
    /// <summary>The app's name, as shown in titles, messages and the notification area.</summary>
    public const string AppName = "Ready Radio";

    private Mutex? _singleInstance;
    private EventWaitHandle? _activateSignal;
    private MainWindow? _mainWindow;
    private Window? _widget;
    private VisualizerWindow? _visualizerWindow;
    private bool _exiting;
    private bool _started;
    private string? _lastNotifiedTrack;
    /// <summary>Windows is signing out or shutting down: an update waits (it would be cut off).</summary>
    private bool _sessionEnding;
    /// <summary>The app is closing to start again (after an import): an update waits.</summary>
    private bool _restarting;
    /// <summary>The app closed to install an update as it started: its installer is already running.</summary>
    private bool _updating;

    public static App Instance => (App)Current;
    public static HttpClient Http { get; } = CreateHttpClient();

    public SettingsService Settings { get; private set; } = null!;
    public LibraryService Library { get; private set; } = null!;
    public StationPresetsService Presets { get; private set; } = null!;
    public MusicLibraryService Music { get; private set; } = null!;
    public RadioBrowserClient Directory { get; private set; } = null!;
    public PlayerService Player { get; private set; } = null!;
    public StreamRecorder Recorder { get; private set; } = null!;
    public SleepTimerService SleepTimer { get; private set; } = null!;
    public AlarmService Alarm { get; private set; } = null!;
    public HealthCheckService Health { get; private set; } = null!;
    public WeatherService Weather { get; private set; } = null!;
    public WeatherAlertService Alerts { get; private set; } = null!;
    public LocalStationsService Local { get; private set; } = null!;
    public SongRatingsService Ratings { get; private set; } = null!;
    public StationRatingsService StationRatings { get; private set; } = null!;
    public AlbumArtService AlbumArt { get; private set; } = null!;
    public VolumeLeveler Leveler { get; private set; } = null!;
    public LikedSongsService Liked { get; private set; } = null!;
    public RecordingScheduler Scheduler { get; private set; } = null!;
    public StationMapService StationMap { get; private set; } = null!;
    public MapMarksService MapMarks { get; private set; } = null!;
    public StationSongProbe SongProbe { get; private set; } = null!;
    public VisualizerService Visualizer { get; private set; } = null!;
    public TrayService? Tray { get; private set; }
    public ExportService Exports { get; private set; } = null!;
    public UpdateService Updates { get; private set; } = null!;
    public MediaControlsService? MediaControls { get; private set; }
    public MainViewModel? MainViewModel { get; private set; }

    public bool IsWidgetVisible => _widget is { IsVisible: true };
    public bool IsMainWindowVisible => _mainWindow is { IsVisible: true };

    protected override void OnStartup(StartupEventArgs e)
    {
        // Opened while an update installs: wait for it, so the app doesn't run from files being replaced
        UpdateService.WaitForInstaller();

        // ---- single instance: a second launch just brings the first one forward
        string user = Environment.UserName;
        _singleInstance = new Mutex(true, $"InternetRadio.SingleInstance.{user}", out bool isFirst);
        if (!isFirst && e.Args.Contains("--restart", StringComparer.OrdinalIgnoreCase))
        {
            // Started by the app itself to restart (after an import): wait for the one closing to finish
            try { isFirst = _singleInstance.WaitOne(TimeSpan.FromSeconds(20)); }
            catch (AbandonedMutexException) { isFirst = true; }
        }
        _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $"InternetRadio.Activate.{user}");
        if (!isFirst)
        {
            _activateSignal.Set();
            Shutdown();
            return;
        }
        var listener = new Thread(() =>
        {
            while (_activateSignal.WaitOne())
            {
                if (_exiting) break;
                Dispatcher.InvokeAsync(ShowHome);
            }
        }) { IsBackground = true, Name = "ActivationListener" };
        listener.Start();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);
        SessionEnding += (_, _) => _sessionEnding = true;

        // An export imported last time takes the place of the data before any of it loads
        bool imported = ExportService.ApplyPendingImport();
        Settings = new SettingsService();
        Settings.Load();

        // Windows starting the app, with an update downloaded: it installs first, and the app starts again once it's
        // in. Tried once like this for each version, so one that fails can't keep the app from starting.
        bool autostart = e.Args.Contains("--autostart", StringComparer.OrdinalIgnoreCase);
        if (autostart && Settings.Current.AutoUpdate && UpdateService.FindReady() is { } update
            && Settings.Current.UpdateTriedAtStart != update.Version.ToString(3))
        {
            Settings.Current.UpdateTriedAtStart = update.Version.ToString(3);
            Settings.SaveNow();
            if (UpdateService.Install(update, relaunch: "autostart"))
            {
                _updating = true;
                Shutdown();
                return;
            }
        }
        // Windows draws the app on the graphics card unless the user chose the processor: decided for the whole app,
        // before any of its windows opens, so a change waits for a restart
        DrawsOnProcessor = Settings.Current.DrawOnProcessor;
        if (DrawsOnProcessor) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        Infrastructure.Clock.Use24Hour = Settings.Current.Use24HourClock;
        // "Start with Windows" is kept by Windows, not in the app's files: an import sets it the way the export had it
        if (imported) StartupRegistration.Set(Settings.Current.StartWithWindows);
        bool updatedToModes = SettleWidgetMode();
        ApplyTheme(Settings.Current.Theme);
        Controls.PanelFinish.Use(Settings.Current.PanelFinish);

        Library = new LibraryService();
        Library.Load();
        // A deleted list's column sort goes with it
        foreach (string key in Settings.Current.ColumnSorts.Keys.Where(k => k.StartsWith(ViewModels.LibraryPageViewModel.ListSortKey(""), StringComparison.Ordinal)).ToList())
            if (!Library.Lists.Any(l => ViewModels.LibraryPageViewModel.ListSortKey(l.Id) == key)) Settings.Current.ColumnSorts.Remove(key);
        Presets = new StationPresetsService(Settings, Library);
        Music = new MusicLibraryService();
        Music.Load();

        try
        {
            Core.Initialize();
        }
        catch (Exception ex)
        {
            Log.Error("LibVLC failed to load", ex);
            MessageBox.Show($"The audio engine (LibVLC) could not be loaded, so {AppName} can't start.\n\n" + ex.Message,
                AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        FaviconCache.Http = Http;
        Directory = new RadioBrowserClient(Http);
        Player = new PlayerService(Settings, Library, Directory, Http);
        Recorder = new StreamRecorder(Http, Settings);
        SleepTimer = new SleepTimerService(Player, Settings);
        Alarm = new AlarmService(Player, Library, Settings);
        Health = new HealthCheckService(Http);
        Weather = new WeatherService(Directory, Library, Settings, Http);
        Weather.Load();
        Alerts = new WeatherAlertService(Weather, Settings, Http);
        Local = new LocalStationsService(Directory, Library, Weather, Settings);
        Local.Load();
        Player.FindStation = id => Weather.Find(id) ?? Local.Find(id) ?? Music.FindStation(id);
        // Recently played keeps stations that aren't in the library, but not the weather band's
        Library.KeepsPlayOf = s => Weather.Find(s.Id) == null;
        AlbumArt = new AlbumArtService(Player, Settings, Http) { LocalArt = Music.GetCoverAsync };
        Leveler = new VolumeLeveler(Player, Settings);
        Liked = new LikedSongsService(Player, AlbumArt);
        Liked.Load();
        Ratings = new SongRatingsService(Player);
        Ratings.Load();
        Ratings.Changed += (_, key) => ShowRating(key);
        StationRatings = new StationRatingsService();
        StationRatings.Load();
        StationRatings.Changed += (_, _) => ShowStationRatings();
        Scheduler = new RecordingScheduler(Http, Settings, Player);
        StationMap = new StationMapService(Library, Directory);
        if (_fillMapOnFirstRun) _ = FillMapAsync();
        MapMarks = new MapMarksService(Settings);
        MapMarks.Load();
        SongProbe = new StationSongProbe(Http, Player);
        Visualizer = new VisualizerService(Settings);
        Visualizer.OutputGain = () => Player.OutputGain;
        Updates = new UpdateService(Http, Settings);
        Controls.DrawClock.Rate = Controls.DrawClock.Valid(Settings.Current.WidgetFps);
        Controls.StarRating.AllowPartial = Settings.Current.PartialStars;

        Tray = new TrayService(this);
        Exports = new ExportService(this);
        MediaControls = MediaControlsService.TryCreate(Player);

        Player.TrackChanged += OnTrackChanged;
        Player.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(PlayerService.State) or nameof(PlayerService.CurrentStation) or nameof(PlayerService.NowPlaying))
                Tray?.UpdateTooltip(Player.CurrentStation?.Name, Player.NowPlaying, Player.IsActive);
            if (args.PropertyName == nameof(PlayerService.CurrentStation) && Recorder.IsRecording &&
                !ReferenceEquals(Recorder.Station, Player.CurrentStation))
                Recorder.Stop();
        };
        SleepTimer.Elapsed += (_, _) => Tray?.Notify("Sleep timer", "Good night — the radio has been switched off.");
        Alarm.Fired += (_, station) => Tray?.Notify("Good morning!", $"Your alarm is playing {station.Name}.");
        Recorder.Finished += (_, result) =>
        {
            if (result.Error != null) Tray?.Notify("Recording stopped", result.Error);
            else if (result.File != null) Tray?.Notify("Recording saved", Path.GetFileName(result.File));
        };
        Alerts.Arrived += (_, arrived) =>
        {
            // A severe warning interrupts the broadcast, when that's on: the radio plays the local weather
            bool interrupted = Player.IsActive && arrived.Any(Alerts.Interrupting) && InterruptForWeather();
            if (interrupted) Log.Info("A severe weather alert switched the radio to the local weather");
            if (!Alerts.Notifies) return;
            var first = arrived[0];
            string title = arrived.Count == 1 ? first.Event : $"{arrived.Count} weather alerts";
            string text = arrived.Count == 1
                ? first.Headline ?? first.Summary
                : string.Join(Environment.NewLine, arrived.Take(3).Select(a => a.Summary));
            if (interrupted)
                text += Environment.NewLine + (_widget != null ? "Switched to the local weather: press WX to go back." : "Switched to the local weather.");
            Tray?.NotifyAlert(title, text, ShowWeatherPage);
        };
        Scheduler.Started += (_, r) => Tray?.Notify("Recording started", $"{r.StationName}, as scheduled.");
        Scheduler.Finished += (_, result) =>
        {
            if (result.Error != null) Tray?.Notify($"Couldn't record {result.Schedule.StationName}", result.Error);
            else Tray?.Notify("Scheduled recording saved", result.Files.Count == 1
                ? Path.GetFileName(result.Files[0])
                : $"{result.Schedule.StationName}, in {result.Files.Count} parts (the stream dropped in between).");
        };

        MainViewModel = new MainViewModel(this);
        StartupRegistration.Repair();

        bool startHidden = (autostart && Settings.Current.StartMinimized) || e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        bool widgetArg = e.Args.Contains("--widget", StringComparer.OrdinalIgnoreCase);
        if (IsWidgetMode)
        {
            // Widget mode: the library opens, with the radio on the desktop if it was showing
            if (!startHidden) ShowMainWindow();
            if (Settings.Current.WidgetVisible || widgetArg) ShowWidget();
        }
        else if (!startHidden || widgetArg)
        {
            // App mode: the radio is the app
            ShowWidget();
        }
        // The version that ran last, so an update can say it's in
        string version = UpdateService.Current.ToString(3);
        bool updated = Version.TryParse(Settings.Current.LastVersion, out var last) && last < UpdateService.Current;
        if (Settings.Current.LastVersion != version)
        {
            Settings.Current.LastVersion = version;
            Settings.Save();
        }
        if (startHidden && !IsWidgetVisible)
            Tray.Notify(AppName, $"Running in the notification area. Click the {AppName} icon to open it.");
        else if (updatedToModes)
            Tray.Notify($"New in {AppName}", "The radio can now be the app's main window, with a title bar. "
                + "Turn off Widget mode at the bottom of the library, or in Settings.");
        else if (updated)
            Tray.Notify($"{AppName} was updated", $"It's now version {version}.");

        // A restart for a change in Settings comes back to Settings, still playing what was playing
        if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase)) ShowSettingsPage();
        bool resume = Settings.Current.ResumeOnStartup || e.Args.Contains("--resume", StringComparer.OrdinalIgnoreCase);
        if (Settings.IsFirstRun)
            PlayWelcomeStation();
        else if (resume && Library.Get(Settings.Current.LastStationId) is { } lastStation)
            Player.Play(lastStation);
        else if (resume && Music.FindStation(Settings.Current.LastStationId ?? "") is { } song)
            Player.Play(song, Music.Tracks.Select(t => t.Station).ToList());

        // Look for songs added to (or changed in) the music folders since last time, once the app has settled
        if (Music.Folders.Count > 0 || Music.Files.Count > 0)
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => _ = Music.ScanAsync());

        // Weather alerts, when they're turned on
        Alerts.Start();

        // The local stations fill themselves in: look again when the list is a few days old
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => _ = Local.EnsureFreshAsync());

        _started = true;
        Log.Info("Started");

        // Silent updates: a newer version downloads in the background and installs when the app closes
        Updates.Start();
    }

    /// <summary>
    /// What a new install plays as it starts: WFDU 89.1, Fairleigh Dickinson University's station in Teaneck, New
    /// Jersey. It goes in the library, so it's on the dial.
    /// </summary>
    private void PlayWelcomeStation()
    {
        try
        {
            var wfdu = Library.AddOrGet(new Models.Station
            {
                RadioBrowserId = "962d485a-0601-11e8-ae97-52543be04c81",
                Name = "WFDU 89.1 Fairleigh Dickinson University - Teaneck, NJ",
                StreamUrl = "http://peridot.streamguys.com:5350/iheart",
                Homepage = "http://www.wfdu.fm/",
                Country = "The United States Of America",
                CountryCode = "US",
                State = "New Jersey",
                // Teaneck, for the world map (the directory has no location for it)
                Latitude = 40.8932,
                Longitude = -74.0117,
                Language = "english",
                Tags = "americana,eclectic,public radio,teaneck,university radio",
                Codec = "AAC+",
                Bitrate = 36,
            });
            Player.Play(wfdu);
            Log.Info("A new install: playing WFDU");
        }
        catch (Exception ex)
        {
            Log.Error("Playing the first station on a new install failed", ex);
        }
    }

    // ------------------------------------------------------------------ windows

    /// <summary>
    /// Widget mode: the radio sits on the desktop with no title bar, off the taskbar, and the app's shortcut opens the
    /// library. Off (app mode), the radio is the app's main window, with a title bar.
    /// </summary>
    public bool IsWidgetMode => Settings.Current.WidgetMode == true;

    /// <summary>Widget mode was turned on or off.</summary>
    public event EventHandler? WidgetModeChanged;

    /// <summary>Set on a new install: the radio is sized to the screen and opens in the middle of it.</summary>
    private bool _fitRadioOnFirstShow;

    /// <summary>Set on a new install: every station in the directory goes on the world maps right away.</summary>
    private bool _fillMapOnFirstRun;

    /// <summary>
    /// A new install fetches every station with a location from the directory as it starts, for the world maps (the
    /// radio's and the library's) and for the power key's first station, so they're there without waiting.
    /// </summary>
    private async Task FillMapAsync()
    {
        try
        {
            await StationMap.LoadAsync(everyStation: true, refresh: false);
        }
        catch (Exception ex)
        {
            Log.Error("Filling the world map on a new install failed", ex);
        }
    }

    /// <summary>The radio asks this once it's on screen; true only the first time on a new install.</summary>
    public bool TakeFirstShowFit()
    {
        bool fit = _fitRadioOnFirstShow;
        _fitRadioOnFirstShow = false;
        return fit;
    }

    /// <summary>
    /// Settles widget mode the first time this version runs. A new install starts in app mode, with the modern radio
    /// and all its units showing (world map, VU meters, spectrum analyzer and equalizer), sized to the screen once it's
    /// on it, and both world maps showing every station in the directory, fetched as the app starts; clicked dots
    /// aren't marked, and the radio's screen shows the album art (not the visualizer). An update keeps the widget it
    /// had. True when it's an update, so the app can say what's new.
    /// </summary>
    private bool SettleWidgetMode()
    {
        var s = Settings.Current;
        if (s.WidgetMode != null) return false;
        bool update = !Settings.IsFirstRun;
        s.WidgetMode = update;
        if (!update)
        {
            s.WidgetStyle = "Modern";
            // Medium to start with: once the radio is on screen, it's sized to the screen
            s.WidgetScale = 0.9;
            s.WidgetMap = s.VuMeters = s.SpectrumAnalyzer = s.EqualizerUnit = true;
            s.WidgetVisible = true;
            // A main window isn't kept over every other window
            s.WidgetTopmost = false;
            s.MapSource = s.WidgetMapSource = ViewModels.MapPageViewModel.DirectorySource;
            // Clicked dots aren't marked until that's turned on (the World map submenu, or the World map page)
            s.MapMarkClicked = false;
            // The radio's screen shows the album art, looked up online, not the visualizer
            s.WidgetScreen = "Art";
            s.AlbumArtLookup = true;
            _fitRadioOnFirstShow = true;
            _fillMapOnFirstRun = true;
        }
        Settings.Save();
        return update;
    }

    /// <summary>What the app's shortcut, the notification-area icon and a second launch open: the radio in app mode, the library in widget mode.</summary>
    public void ShowHome()
    {
        if (IsWidgetMode) ShowMainWindow();
        else ShowWidget();
    }

    /// <summary>
    /// Turns widget mode on or off. The radio comes back in its new form with the radio itself where it was on screen:
    /// the title bar goes on above it (or comes off).
    /// </summary>
    public void SetWidgetMode(bool on)
    {
        if (_exiting) return;
        if (IsWidgetMode != on)
        {
            Settings.Current.WidgetMode = on;
            Settings.Save();
            if (_widget is IRadioWidget old)
            {
                WidgetPlacement.RememberRadioSpot((Window)old);
                _widget = null;
                old.CloseFromApp();
            }
            MainViewModel?.RaiseWidgetVisibility();
            WidgetModeChanged?.Invoke(this, EventArgs.Empty);
        }
        ShowWidget();
    }

    /// <summary>Minimizes the radio to the taskbar (app mode).</summary>
    public void MinimizeRadio()
    {
        if (_widget != null) _widget.WindowState = WindowState.Minimized;
    }

    public void ShowMainWindow()
    {
        if (_exiting || MainViewModel == null) return;
        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow(MainViewModel);
            _mainWindow.Closed += (_, _) => _mainWindow = null;
        }
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized) _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    public void ShowSettingsPage()
    {
        ShowMainWindow();
        MainViewModel?.Navigate(ViewModels.SectionKind.Settings);
    }

    public void ShowWeatherPage()
    {
        ShowMainWindow();
        MainViewModel?.Navigate(ViewModels.SectionKind.Weather);
    }

    /// <summary>A song's rating changed: the rows showing that song redraw their stars.</summary>
    private void ShowRating(string key)
    {
        foreach (var t in Music.Tracks) if (t.RatingKey == key) t.RaiseRating();
        foreach (var s in Liked.Songs) if (s.RatingKey == key) s.RaiseRating();
        foreach (var h in Library.History) if (h.RatingKey == key) h.RaiseRating();
    }

    /// <summary>A station's rating changed: every copy of it (in the library and in Local stations) redraws its stars.</summary>
    private void ShowStationRatings()
    {
        foreach (var s in Library.Stations) s.RaiseRating();
        foreach (var i in Local.Items)
        {
            i.Station.RaiseRating();
            if (!ReferenceEquals(i.Source, i.Station)) i.Source.RaiseRating();
        }
    }

    public void ShowLocalStationsPage()
    {
        ShowMainWindow();
        MainViewModel?.Navigate(ViewModels.SectionKind.Local);
    }

    /// <summary>Opens the library on the Favorites page (from a preset button's list of favorites).</summary>
    public void ShowFavoritesPage()
    {
        ShowMainWindow();
        MainViewModel?.Navigate(ViewModels.SectionKind.Favorites);
    }

    /// <summary>Main window was closed by the user.</summary>
    public void OnMainWindowClosed()
    {
        // With the radio still on screen, closing the library just closes the library
        if (_exiting || IsWidgetVisible) return;
        if (Settings.Current.CloseToTray) ShowTrayHint();
        else ExitApp();
    }

    /// <summary>The first time every window is closed and the app keeps running, it says where it went.</summary>
    private void ShowTrayHint()
    {
        if (Settings.Current.TrayHintShown) return;
        Settings.Current.TrayHintShown = true;
        Settings.Save();
        Tray?.Notify("Still playing", $"{AppName} keeps running in the notification area. Right-click its icon there to exit.");
    }

    public void ShowWidget()
    {
        if (_exiting || MainViewModel == null) return;
        if (_widget == null)
        {
            var vm = new WidgetViewModel(this);
            Window widget = Settings.Current.WidgetStyle == "Vintage" ? new RadioWidget(vm) : new ModernRadio(vm);
            widget.Closed += (_, _) =>
            {
                if (ReferenceEquals(_widget, widget)) _widget = null;
            };
            _widget = widget;
        }
        _widget.Show();
        if (_widget.WindowState == WindowState.Minimized) _widget.WindowState = WindowState.Normal;
        _widget.Activate();
        Settings.Current.WidgetVisible = true;
        Settings.Save();
        MainViewModel.RaiseWidgetVisibility();
    }

    public void HideWidget()
    {
        if (_exiting) return;
        (_widget as IRadioWidget)?.CloseFromApp();
        _widget = null;
        Settings.Current.WidgetVisible = false;
        Settings.Save();
        MainViewModel?.RaiseWidgetVisibility();
        // In app mode this is closing the app's window: it keeps playing in the notification area, or exits
        if (IsMainWindowVisible) return;
        if (Settings.Current.CloseToTray) ShowTrayHint();
        else ExitApp();
    }

    public void ToggleWidget()
    {
        if (IsWidgetVisible) HideWidget();
        else ShowWidget();
    }

    /// <summary>The time format changed in Settings: everything showing a time of day shows it the new way.</summary>
    public void RefreshTimes()
    {
        foreach (var entry in Library.History) entry.RefreshTime();
        foreach (var song in Liked.Songs) song.RefreshTime();
        Alerts.RefreshTimes();
        Alarm.Refresh();
    }

    public void RefreshWidgetLayout() => (_widget as IRadioWidget)?.ApplyLayoutSettings();

    /// <summary>
    /// A severe weather alert interrupts the broadcast: the radio, when it's open, plays the local weather (and its WX
    /// key goes back); otherwise the first weather station plays. False when there's no weather station to switch to.
    /// </summary>
    private bool InterruptForWeather()
    {
        if (_widget?.DataContext is WidgetViewModel radio)
        {
            radio.InterruptForWeather();
            return radio.IsWeatherOn;
        }
        if (Player.CurrentStation is { } now && Weather.Find(now.Id) != null) return true;
        var stations = Weather.BandStations;
        if (stations.Count == 0) return false;
        Player.Play(stations[0], stations);
        return true;
    }

    /// <summary>Switches between the modern and the vintage radio, keeping it where it was.</summary>
    public void SetWidgetStyle(string style)
    {
        if (Settings.Current.WidgetStyle == style && _widget != null) return;
        Settings.Current.WidgetStyle = style;
        Settings.Save();
        if (_widget == null) return;
        var old = _widget;
        _widget = null;
        (old as IRadioWidget)?.CloseFromApp();
        ShowWidget();
    }

    /// <summary>Opens the full-screen visualizer on the screen of whichever window asked for it.</summary>
    public void ShowVisualizer()
    {
        if (_exiting) return;
        if (_visualizerWindow != null)
        {
            _visualizerWindow.Activate();
            return;
        }
        var near = Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? _widget ?? (Window?)_mainWindow;
        _visualizerWindow = new VisualizerWindow(near);
        _visualizerWindow.Closed += (_, _) => _visualizerWindow = null;
        _visualizerWindow.Show();
    }

    public void ApplyTheme(string theme)
    {
        ThemeMode = theme switch
        {
            "Light" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }

    /// <summary>Saves everything that's waiting to be saved (on exit, and before an export).</summary>
    public void SaveAllNow()
    {
        Settings?.SaveNow();
        Library?.SaveNow();
        Music?.SaveNow();
        Liked?.SaveNow();
        Ratings?.SaveNow();
        StationRatings?.SaveNow();
        MapMarks?.SaveNow();
    }

    /// <summary>Whether this run of the app draws its windows on the processor (see <see cref="AppSettings.DrawOnProcessor"/>).</summary>
    public bool DrawsOnProcessor { get; private set; }

    /// <summary>Closes the app and starts it again (after an import, so the imported data loads). With
    /// <paramref name="keepPlace"/>, it comes back on the Settings page if the library was open, and plays what was playing.</summary>
    public void RestartApp(bool keepPlace = false)
    {
        string args = "--restart";
        if (keepPlace && IsMainWindowVisible) args += " --settings";
        if (keepPlace && Player?.IsActive == true) args += " --resume";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            ReportError($"Couldn't restart {AppName}: close it and open it again to finish", ex);
            return;
        }
        _restarting = true;
        ExitApp();
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try
        {
            Recorder?.Stop();
            Scheduler?.Dispose();
            Leveler?.Dispose();
            SaveAllNow();
            (_widget as IRadioWidget)?.CloseFromApp();
            _visualizerWindow?.Close();
            _mainWindow?.Close();
            MediaControls?.Dispose();
            Tray?.Dispose();
            Visualizer?.Dispose();
            Player?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Error during exit", ex);
        }
        _activateSignal?.Set();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_exiting && Settings != null)
        {
            try
            {
                Settings.SaveNow();
                Library?.SaveNow();
                Music?.SaveNow();
                Liked?.SaveNow();
                Ratings?.SaveNow();
                StationRatings?.SaveNow();
                MapMarks?.SaveNow();
                Tray?.Dispose();
            }
            catch { }
        }
        // A downloaded update installs now, with no windows: not when Windows is signing out or shutting down (it would
        // be cut off), nor when the app is only restarting
        if (!_sessionEnding && !_restarting && !_updating && Settings?.Current.AutoUpdate == true && UpdateService.FindReady() is { } update)
            UpdateService.Install(update);
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    // ------------------------------------------------------------------ notifications & errors

    private void OnTrackChanged(object? sender, TrackChangedEventArgs e)
    {
        if (!Settings.Current.ShowNotifications) return;
        if (_mainWindow is { IsActive: true }) return;
        var key = e.Station.Id + "|" + e.Title;
        if (key == _lastNotifiedTrack) return;
        _lastNotifiedTrack = key;
        Tray?.Notify(e.Station.Name, e.Title);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;
        if (!_started && !_exiting)
        {
            // Failing during startup would otherwise leave an invisible process behind.
            _exiting = true;
            MessageBox.Show($"{AppName} couldn't start.\n\n" + (e.Exception.InnerException ?? e.Exception).Message +
                            "\n\nDetails were written to " + AppPaths.LogFile, AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            try { Tray?.Dispose(); Player?.Dispose(); } catch { }
            Shutdown(1);
        }
    }

    public static void ReportError(string message, Exception ex)
    {
        Log.Error(message, ex);
        var text = ex is HttpRequestException or TaskCanceledException or NotSupportedException or InvalidOperationException
            ? ex.Message
            : $"{message}.\n\n{ex.Message}";
        if (Current?.Dispatcher is not { } ui) return;
        ui.Invoke(() => Dialogs.Message(Dialogs.Owner, AppName, text, Dialogs.WarningIcon, ["OK"]));
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            MaxConnectionsPerServer = 16,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("InternetRadioDesktop/1.0");
        return client;
    }
}
