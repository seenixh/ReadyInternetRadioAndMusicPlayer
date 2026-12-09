using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using InternetRadio.Controls;
using InternetRadio.Models;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>What the app needs from either radio widget (modern or vintage).</summary>
public interface IRadioWidget
{
    void CloseFromApp();
    void ApplyLayoutSettings();

    /// <summary>The radio itself, without its title bar or the units above and below it.</summary>
    FrameworkElement RadioBody { get; }
}

/// <summary>
/// The radio's window in app mode or in widget mode. In app mode it has a title bar on top of its topmost unit, and a
/// taskbar button that minimizes and restores it; in widget mode it has neither, and sits on the desktop.
/// </summary>
internal static class RadioChrome
{
    /// <param name="bar">The title bar, shown only in app mode.</param>
    /// <param name="scale">The radio's size, as its layout transform.</param>
    /// <param name="keepSize">What's inside the title bar: it keeps its size on screen whatever size the radio is, so its
    /// keys stay easy to hit on a small radio. Only its width follows the radio's.</param>
    public static void Attach(Window window, FrameworkElement bar, System.Windows.Media.ScaleTransform scale, FrameworkElement keepSize)
    {
        bool app = !App.Instance.IsWidgetMode;
        window.ShowInTaskbar = app;
        bar.Visibility = app ? Visibility.Visible : Visibility.Collapsed;

        var counter = new System.Windows.Media.ScaleTransform();
        keepSize.LayoutTransform = counter;
        void Sync()
        {
            counter.ScaleX = 1 / Math.Max(0.1, scale.ScaleX);
            counter.ScaleY = 1 / Math.Max(0.1, scale.ScaleY);
        }
        Sync();
        scale.Changed += (_, _) => Sync();

        // A window without a frame doesn't minimize when its taskbar button is clicked, unless it says it can
        if (app)
            window.SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                SetWindowLong(hwnd, GwlStyle, GetWindowLong(hwnd, GwlStyle) | WsMinimizeBox | WsSysMenu);
            };
    }

    private const int GwlStyle = -16, WsMinimizeBox = 0x00020000, WsSysMenu = 0x00080000;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}

/// <summary>Where a widget sits on screen, remembered between runs.</summary>
internal static class WidgetPlacement
{
    /// <summary>Where the radio itself was on screen when widget mode was switched, for the radio's new window.</summary>
    private static Point? _radioSpot;

    /// <summary>Notes where the radio itself is on screen, before its window closes to come back in the other mode.</summary>
    public static void RememberRadioSpot(Window window)
    {
        if (window is not IRadioWidget radio || !window.IsLoaded) return;
        var at = radio.RadioBody.TranslatePoint(new Point(), window);
        _radioSpot = new Point(window.Left + at.X, window.Top + at.Y);
    }

    /// <summary>
    /// Once the radio's new window is placed, it moves so the radio itself is where it was before widget mode was
    /// switched, and the title bar that came (or went) doesn't push it down (or pull it up).
    /// </summary>
    public static void ReturnRadioToSpot(Window window)
    {
        if (_radioSpot is not { } spot || window is not IRadioWidget radio) return;
        _radioSpot = null;
        window.UpdateLayout();
        var at = radio.RadioBody.TranslatePoint(new Point(), window);
        window.Left = spot.X - at.X;
        window.Top = spot.Y - at.Y;
        KeepOnScreen(window);
        Save(window);
    }

    /// <summary>How much of the screen's height the whole radio takes up when it first opens on a new install.</summary>
    private const double FirstShowHeight = 0.55;

    /// <summary>The biggest the radio is made when it first opens: the extra large size.</summary>
    private const double FirstShowLargest = 1.35;

    /// <summary>
    /// The first time on a new install, with every unit showing: the radio is sized to the screen it's on, so all of it
    /// takes up about <see cref="FirstShowHeight"/> of the screen's height (and fits its width), and opens in the middle.
    /// It looks the same size on a small laptop as on a big desktop screen, at any display scaling, up to the extra
    /// large size. On a screen too short for all of it even at the smallest size, the world map is left off; anything
    /// still too tall keeps its top on the screen, so its title bar can be reached.
    /// </summary>
    /// <param name="root">The radio's content, which its size setting scales.</param>
    public static void FitFirstShow(Window window, FrameworkElement root)
    {
        if (!App.Instance.TakeFirstShowFit() || window is not IRadioWidget radio) return;
        var settings = App.Instance.Settings;
        // Measured again after each change, which also catches anything in the layout that doesn't grow with the radio
        for (int pass = 0; pass < 4; pass++)
        {
            window.UpdateLayout();
            double w = root.ActualWidth, h = root.ActualHeight;
            if (w < 1 || h < 1) break;
            var area = ScreenArea(window);
            double now = RadioResize.Clamp(settings.Current.WidgetScale);
            // The margins around the radio don't scale
            double spareWidth = window.ActualWidth - w * now, spareHeight = window.ActualHeight - h * now;
            if (spareHeight + h * RadioResize.Smallest > area.Height && settings.Current.WidgetMap)
            {
                settings.Current.WidgetMap = false;
                settings.Save();
                radio.ApplyLayoutSettings();
                continue;
            }
            double fits = Math.Min((area.Height * FirstShowHeight - spareHeight) / h, (area.Width - 24 - spareWidth) / w);
            double scale = Math.Clamp(Math.Floor(fits * 100) / 100, RadioResize.Smallest, FirstShowLargest);
            if (Math.Abs(scale - now) < 0.005) break;
            settings.Current.WidgetScale = scale;
            settings.Save();
            radio.ApplyLayoutSettings();
        }
        window.UpdateLayout();
        var screen = ScreenArea(window);
        window.Left = screen.Left + Math.Max(0, (screen.Width - window.ActualWidth) / 2);
        window.Top = screen.Top + Math.Max(0, (screen.Height - window.ActualHeight) / 2);
        Save(window);
    }

    /// <summary>The usable part of the screen the window is on, without the taskbar, in the window's own units.</summary>
    internal static Rect ScreenArea(Window window)
    {
        if (PresentationSource.FromVisual(window) is not { CompositionTarget: { } target }) return SystemParameters.WorkArea;
        var area = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle).WorkingArea;
        var fromDevice = target.TransformFromDevice;
        return new Rect(fromDevice.Transform(new Point(area.Left, area.Top)), fromDevice.Transform(new Point(area.Right, area.Bottom)));
    }

    public static void Place(Window window, double fallbackWidth, double fallbackHeight)
    {
        var s = App.Instance.Settings.Current;
        var work = SystemParameters.WorkArea;
        var virtualScreen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        double w = window.ActualWidth > 0 ? window.ActualWidth : fallbackWidth;
        double h = window.ActualHeight > 0 ? window.ActualHeight : fallbackHeight;

        if (s.WidgetLeft is { } left && s.WidgetTop is { } top &&
            virtualScreen.IntersectsWith(new Rect(left + 40, top + 40, Math.Max(1, w - 80), Math.Max(1, h - 80))))
        {
            // Keep the whole radio on screen if it changed size (e.g. after switching styles).
            window.Left = Math.Min(left, virtualScreen.Right - Math.Min(w, virtualScreen.Width));
            window.Top = Math.Min(top, virtualScreen.Bottom - Math.Min(h, virtualScreen.Height));
        }
        else
        {
            window.Left = work.Right - w - 12;
            window.Top = work.Bottom - h - 12;
        }
    }

    /// <summary>Nudges a widget back onto the screen it's on, e.g. after the VU meters made it taller.</summary>
    public static void KeepOnScreen(Window window)
    {
        double w = window.ActualWidth, h = window.ActualHeight;
        if (w <= 0 || h <= 0 || PresentationSource.FromVisual(window) is not { CompositionTarget: { } target }) return;
        var area = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle).WorkingArea;
        var fromDevice = target.TransformFromDevice;
        var topLeft = fromDevice.Transform(new Point(area.Left, area.Top));
        var bottomRight = fromDevice.Transform(new Point(area.Right, area.Bottom));
        double left = Math.Clamp(window.Left, topLeft.X, Math.Max(topLeft.X, bottomRight.X - w));
        double top = Math.Clamp(window.Top, topLeft.Y, Math.Max(topLeft.Y, bottomRight.Y - h));
        if (Math.Abs(left - window.Left) > 0.5) window.Left = left;
        if (Math.Abs(top - window.Top) > 0.5) window.Top = top;
    }

    public static void Save(Window window)
    {
        var s = App.Instance.Settings.Current;
        s.WidgetLeft = window.Left;
        s.WidgetTop = window.Top;
        App.Instance.Settings.Save();
    }
}

/// <summary>The right-click menu shared by both radio styles, and the building blocks for the app's other menus.</summary>
internal static class WidgetMenu
{
    // Segoe Fluent Icons glyphs used in the menus (the same ones the radio's own buttons use)
    private const string PlayIcon = "\uE768", StopIcon = "\uE71A", BandIcon = "\uE704", StarIcon = "\uE734", StarFilledIcon = "\uE735",
        CoverIcon = "\uE72C", RecordIcon = "\uE7C8", SleepIcon = "\uE708", ScreenIcon = "\uE7F4", MapIcon = "\uE909",
        MetersIcon = "\uEC4A", SpectrumIcon = "\uE9D2", EqualizerIcon = "\uE9E9", VisualizerIcon = "\uE9D9", StyleIcon = "\uE7F5",
        FinishIcon = "\uE771", SizeIcon = "\uE9A6", LibraryIcon = "\uE8F1", HideIcon = "\uE921", ExitIcon = "\uE7E8",
        FullScreenIcon = "\uE740", NextIcon = "\uE893", PreviousIcon = "\uE892", TimerIcon = "\uE916", PaletteIcon = "\uE790",
        ListIcon = "\uE8FD", ResetIcon = "\uE777", OffIcon = "\uE711", SearchIcon = "\uE721", LightIcon = "\uE82F",
        SoundIcon = "\uE767", TextColorIcon = "\uE8D3", WeatherIcon = "\uE753", AlertIcon = "\uE7BA";
    public const string HeartIcon = "\uEB51", HeartFilledIcon = "\uEB52";

    public static void Populate(ContextMenu menu, WidgetViewModel vm, Action applyLayout, bool modern)
    {
        var app = App.Instance;
        var settings = app.Settings;
        var s = settings.Current;
        menu.Items.Clear();

        // What's playing
        bool active = vm.Player.IsActive;
        menu.Items.Add(Command(active ? "Stop" : "Play", active ? StopIcon : PlayIcon, vm.Power, "Space"));
        menu.Items.Add(BandMenu(vm));
        menu.Items.Add(WeatherMenu(vm));
        if (vm.Player.CurrentStation is { IsLocal: false })
            menu.Items.Add(Command(vm.IsFavorite ? "Remove from favorites" : "Add to favorites", vm.IsFavorite ? StarFilledIcon : StarIcon, vm.ToggleFavorite, "F"));
        if (app.Liked.CanLikeCurrent)
            menu.Items.Add(Command(app.Liked.IsCurrentLiked ? "Unlike this song" : "Like this song",
                app.Liked.IsCurrentLiked ? HeartFilledIcon : HeartIcon, () => app.Liked.ToggleCurrent(), "H"));
        if (vm.Art.CanFindAnother)
            menu.Items.Add(Command("Find a different cover", CoverIcon, vm.Art.FindAnother, "C"));
        if (vm.Art.CanSearchByName)
            menu.Items.Add(Command("Search for the cover by name…", SearchIcon,
                () => CoverSearchWindow.Open(Window.GetWindow(menu.PlacementTarget ?? menu))));
        if (vm.Player.CurrentStation is { IsLocal: false } || app.Recorder.IsRecording)
            menu.Items.Add(Command(app.Recorder.IsRecording ? "Stop recording" : "Record this station", RecordIcon, () => _ = ToggleRecordingAsync(vm)));
        menu.Items.Add(SleepMenu());
        menu.Items.Add(SoundMenu());

        // The units on the radio, each with what it's set to
        Section(menu, "On the radio");
        if (modern) menu.Items.Add(ScreenMenu());
        menu.Items.Add(MapMenu());
        menu.Items.Add(MetersMenu(() => Window.GetWindow(menu.PlacementTarget ?? menu)));
        menu.Items.Add(SpectrumMenu(() => Window.GetWindow(menu.PlacementTarget ?? menu)));
        menu.Items.Add(EqualizerMenu());
        menu.Items.Add(VisualizerMenu());

        // How the radio looks
        Section(menu, "Look");
        var style = Submenu("Radio style", StyleIcon, modern ? "Modern" : "Vintage");
        style.Items.Add(Choice("Modern", modern, () => app.SetWidgetStyle("Modern")));
        style.Items.Add(Choice("Vintage", !modern, () => app.SetWidgetStyle("Vintage")));
        if (modern)
        {
            Section(style);
            style.Items.Add(Toggle("Units stand on feet", s.WidgetFeet, () =>
            {
                settings.Current.WidgetFeet = !settings.Current.WidgetFeet;
                settings.Save();
                applyLayout();
            }));
        }
        menu.Items.Add(style);
        menu.Items.Add(FinishMenu());
        menu.Items.Add(TextColorMenu(() => Window.GetWindow(menu.PlacementTarget ?? menu)));
        menu.Items.Add(BacklightMenu());
        var sizes = new[] { ("Small", 0.7), ("Medium", 0.9), ("Large", 1.1), ("Extra large", 1.35) };
        var size = Submenu("Size", SizeIcon, sizes.FirstOrDefault(x => Math.Abs(s.WidgetScale - x.Item2) < 0.01).Item1
            ?? $"{Math.Round(RadioResize.Clamp(s.WidgetScale) * 100)}%");
        foreach (var (label, value) in sizes)
        {
            double v = value;
            size.Items.Add(Choice(label, Math.Abs(s.WidgetScale - v) < 0.01, () =>
            {
                settings.Current.WidgetScale = v;
                settings.Save();
                applyLayout();
            }));
        }
        Section(size, "Or drag the radio's corner, or Ctrl + scroll");
        menu.Items.Add(size);

        Section(menu);
        menu.Items.Add(Toggle("Always on top", s.WidgetTopmost, () =>
        {
            settings.Current.WidgetTopmost = !settings.Current.WidgetTopmost;
            settings.Save();
            applyLayout();
        }));
        menu.Items.Add(Toggle("Static when tuning", s.TuningStatic, () =>
        {
            settings.Current.TuningStatic = !settings.Current.TuningStatic;
            settings.Save();
        }));
        menu.Items.Add(Toggle("Widget mode", app.IsWidgetMode, () => app.SetWidgetMode(!app.IsWidgetMode)));

        Section(menu);
        menu.Items.Add(Command("Open library", LibraryIcon, app.ShowMainWindow));
        menu.Items.Add(app.IsWidgetMode
            ? Command("Hide radio", HideIcon, app.HideWidget)
            : Command("Minimize", HideIcon, app.MinimizeRadio));
        menu.Items.Add(Command($"Exit {App.AppName}", ExitIcon, app.ExitApp));
    }

    private static async Task ToggleRecordingAsync(WidgetViewModel vm)
    {
        var app = App.Instance;
        try
        {
            if (app.Recorder.IsRecording) app.Recorder.Stop();
            else if (vm.Player.CurrentStation is { } s) await app.Recorder.StartAsync(s);
        }
        catch (Exception ex)
        {
            App.ReportError("Couldn't start recording", ex);
        }
    }

    /// <summary>Band submenu (also the drop-down from the radio's band key): which stations Next and Previous step through.</summary>
    public static MenuItem BandMenu(WidgetViewModel vm)
    {
        var root = Submenu("Band", BandIcon, vm.Band.Name);
        foreach (var item in BandChoices(vm)) root.Items.Add(item);
        return root;
    }

    /// <summary>
    /// Weather submenu: the weather band, the weather alerts (what's on now, which to show, notifications) and whether
    /// the radio has its WX key. Alerts are turned on in Settings, which says what they send where.
    /// </summary>
    public static MenuItem WeatherMenu(WidgetViewModel vm)
    {
        var app = App.Instance;
        var alerts = app.Alerts;
        var s = app.Settings.Current;
        var root = Submenu("Weather", WeatherIcon, alerts.IsEnabled ? alerts.ShortStatus : vm.IsWeatherOn ? "Playing" : null);
        string wx = !vm.IsWeatherOn ? "Play the local weather" : vm.IsWeatherBand ? "Back to the band I was on" : "Back to what was playing";
        root.Items.Add(Command(wx, WeatherIcon, vm.ToggleWeather, "X"));
        root.Items.Add(Command("Open Local weather", null, app.ShowWeatherPage));

        Section(root, "Weather alerts");
        if (!alerts.IsEnabled)
        {
            root.Items.Add(Command("Turn on weather alerts…", AlertIcon, app.ShowSettingsPage));
        }
        else
        {
            foreach (var alert in alerts.Alerts.Take(6)) root.Items.Add(AlertItem(alert));
            if (!alerts.HasAlerts)
            {
                var none = Command(alerts.Status, null, () => { });
                none.IsEnabled = false;
                root.Items.Add(none);
            }
            var show = Submenu("Show", null, alerts.Level switch
            {
                WeatherAlertService.WarningsOnly => "Warnings",
                WeatherAlertService.Everything => "Everything",
                _ => "Warnings and watches",
            });
            show.Items.Add(Choice("Warnings only", alerts.Level == WeatherAlertService.WarningsOnly,
                () => alerts.SetLevel(WeatherAlertService.WarningsOnly)));
            show.Items.Add(Choice("Warnings and watches", alerts.Level == WeatherAlertService.WarningsAndWatches,
                () => alerts.SetLevel(WeatherAlertService.WarningsAndWatches)));
            show.Items.Add(Choice("Warnings, watches and advisories", alerts.Level == WeatherAlertService.Everything,
                () => alerts.SetLevel(WeatherAlertService.Everything)));
            root.Items.Add(show);
            root.Items.Add(Toggle("Notify me of new alerts", alerts.Notifies, () => alerts.SetNotifies(!alerts.Notifies)));
            root.Items.Add(InterruptMenu(alerts));
            root.Items.Add(Toggle("Check for weather alerts", true, () => alerts.SetEnabled(false)));
        }

        Section(root);
        root.Items.Add(Toggle("Show the WX key", s.WidgetWxKey, () =>
        {
            s.WidgetWxKey = !s.WidgetWxKey;
            app.Settings.Save();
            app.RefreshWidgetLayout();
        }));
        return root;
    }

    /// <summary>
    /// The vintage radio's menu button in its corner: keeping the radio on top, the units on it, the library and hiding
    /// the radio. Everything else is on its right-click menu.
    /// </summary>
    public static void PopulateCorner(ContextMenu menu, Action applyLayout)
    {
        var app = App.Instance;
        var settings = app.Settings;
        var s = settings.Current;
        menu.Items.Clear();
        menu.Items.Add(Toggle("Keep on top of other windows", s.WidgetTopmost, () =>
        {
            settings.Current.WidgetTopmost = !settings.Current.WidgetTopmost;
            settings.Save();
            applyLayout();
        }));
        Section(menu, "On the radio");
        menu.Items.Add(Toggle("VU meters", s.VuMeters, ToggleMeters, "M"));
        menu.Items.Add(Toggle("Spectrum analyzer", s.SpectrumAnalyzer, ToggleSpectrum, "S"));
        menu.Items.Add(Toggle("Equalizer", s.EqualizerUnit, ToggleEqualizer, "E"));
        menu.Items.Add(Toggle("World map", s.WidgetMap, ToggleMap, "W"));
        Section(menu);
        menu.Items.Add(Command("Open the library", LibraryIcon, app.ShowMainWindow));
        menu.Items.Add(app.IsWidgetMode
            ? Command("Hide the radio (it keeps playing)", HideIcon, app.HideWidget)
            : Command("Minimize the radio", HideIcon, app.MinimizeRadio));
    }

    /// <summary>
    /// Whether severe weather alerts interrupt the broadcast (switching the radio to the local weather), and which: severe
    /// and extreme warnings, or only one of the two.
    /// </summary>
    private static MenuItem InterruptMenu(WeatherAlertService alerts)
    {
        string which = alerts.InterruptsFor;
        var root = Submenu("Severe alerts interrupt broadcast", null, !alerts.Interrupts ? "Off" : which switch
        {
            WeatherAlertService.ExtremeOnly => "Extreme",
            WeatherAlertService.SevereOnly => "Severe",
            _ => "Severe and extreme",
        });
        root.Items.Add(Choice("Don't interrupt", !alerts.Interrupts, () => alerts.SetInterrupts(false)));
        void Add(string name, string value) => root.Items.Add(Choice(name, alerts.Interrupts && which == value, () =>
        {
            alerts.SetInterruptsFor(value);
            alerts.SetInterrupts(true);
        }));
        Add("Severe and extreme warnings", WeatherAlertService.SevereAndExtreme);
        Add("Extreme warnings only", WeatherAlertService.ExtremeOnly);
        Add("Severe warnings only", WeatherAlertService.SevereOnly);
        return root;
    }

    /// <summary>An alert in the menu: a dot of its color, what it is and until when. It opens Local weather.</summary>
    private static MenuItem AlertItem(WeatherAlert alert)
    {
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 10, Height = 10, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = alert.Brush,
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(dot);
        header.Children.Add(new TextBlock { Text = alert.Summary, VerticalAlignment = VerticalAlignment.Center });
        var item = Command(alert.Summary, null, App.Instance.ShowWeatherPage);
        item.Header = header;
        System.Windows.Automation.AutomationProperties.SetName(item, alert.Summary);
        return item;
    }

    /// <summary>What the WX key says when hovered: the alerts, when there are any.</summary>
    public static string WxToolTip()
    {
        const string key = "Weather: play your local weather station, and press again (or BAND) to go back to what was playing (X)";
        var alerts = App.Instance.Alerts;
        if (!alerts.HasAlerts) return key;
        var lines = alerts.Alerts.Take(4).Select(a => a.Summary).ToList();
        if (alerts.Alerts.Count > 4) lines.Add($"and {alerts.Alerts.Count - 4} more");
        lines.Add("");
        lines.Add("Press WX to listen to your local weather station. Local weather has the details.");
        return string.Join(Environment.NewLine, lines);
    }

    public static IEnumerable<MenuItem> BandChoices(WidgetViewModel vm)
    {
        foreach (var band in vm.Bands)
        {
            var b = band;
            yield return Choice(b.Name, ReferenceEquals(b, vm.Band), () => vm.Band = b);
        }
    }

    private static MenuItem SleepMenu()
    {
        var timer = App.Instance.SleepTimer;
        var root = Submenu("Sleep timer", SleepIcon, timer.IsActive ? $"{timer.RemainingText} left" : "Off");
        root.Items.Add(Heading("Stop playing in"));
        foreach (var (label, minutes) in new[] { ("15 minutes", 15), ("30 minutes", 30), ("45 minutes", 45), ("1 hour", 60), ("1½ hours", 90), ("2 hours", 120) })
        {
            int m = minutes;
            root.Items.Add(Command(label, null, () => timer.Start(m)));
        }
        Section(root);
        var off = Command("Turn off", OffIcon, timer.Cancel);
        off.IsEnabled = timer.IsActive;
        root.Items.Add(off);
        return root;
    }

    private static MenuItem ScreenMenu()
    {
        string current = App.Instance.Settings.Current.WidgetScreen;
        string value = current switch
        {
            "Visualizer" => "Visualizer",
            "VisualizerPanel" => "Beside the art",
            "VisualizerFill" => "Whole radio",
            _ => "Album art",
        };
        var root = Submenu("Screen", ScreenIcon, value);
        root.Items.Add(Choice("Album art", value == "Album art", () => SetScreen("Art")));
        root.Items.Add(Choice("Visualizer", current == "Visualizer", () => SetScreen("Visualizer"), "V"));
        root.Items.Add(Choice("Visualizer beside the album art", current == "VisualizerPanel", () => SetScreen("VisualizerPanel")));
        root.Items.Add(Choice("Visualizer on the whole radio", current == "VisualizerFill", () => SetScreen("VisualizerFill"), "Z"));
        return root;
    }

    public static void SetScreen(string screen)
    {
        var settings = App.Instance.Settings;
        settings.Current.WidgetScreen = screen;
        settings.Save();
        App.Instance.RefreshWidgetLayout();
    }

    private static string OnOff(bool on) => on ? "On" : "Off";

    /// <summary>VU meters submenu: show or hide them, their look, their lamp, face and dome colors, what they measure and where they sit.</summary>
    public static MenuItem MetersMenu(Func<Window?> owner)
    {
        var s = App.Instance.Settings.Current;
        var root = Submenu("VU meters", MetersIcon, OnOff(s.VuMeters));
        root.Items.Add(Toggle("Show VU meters", s.VuMeters, ToggleMeters, "M"));
        Section(root, "Look");
        foreach (var theme in VuTheme.All)
        {
            var key = theme.Key;
            root.Items.Add(Choice(theme.Name, s.VuMeterTheme == key, () => ChangeMeters(x =>
            {
                x.VuMeterTheme = key;
                x.VuMeters = true;
            })));
        }
        string look = VuTheme.Find(s.VuMeterTheme).Key;
        foreach (var part in VuColors.Parts) root.Items.Add(VuColorMenu(look, part, owner));
        root.Items.Add(Toggle("Show the domes", s.VuMeterDomesOn, () => ChangeMeters(x => x.VuMeterDomesOn = !x.VuMeterDomesOn)));
        Section(root, "Needles show · T switches");
        root.Items.Add(Choice("Left and right", s.VuMeterMode != "Tone", () => ChangeMeters(x => x.VuMeterMode = "Stereo")));
        root.Items.Add(Choice("Bass and treble", s.VuMeterMode == "Tone", () => ChangeMeters(x => x.VuMeterMode = "Tone")));
        Section(root);
        root.Items.Add(InsideMetersMenu());
        root.Items.Add(TogetherMenu("With the spectrum analyzer"));
        return root;
    }

    private static readonly (string Key, string Name)[] Backdrops =
    {
        (nameof(MeterBackdrop.None), "Nothing"), (nameof(MeterBackdrop.Visualizer), "The visualizer"),
        (nameof(MeterBackdrop.Spectrum), "The spectrum analyzer"),
    };

    private static readonly double[] BackdropOpacities = { 0.2, 0.35, 0.5, 0.65, 0.8, 1 };

    /// <summary>
    /// What plays inside the meters, behind their scales and needles: nothing, the visualizer or the spectrum analyzer,
    /// and how strongly it shows. Choosing one shows the meters.
    /// </summary>
    private static MenuItem InsideMetersMenu()
    {
        var s = App.Instance.Settings.Current;
        var backdrop = WidgetUnits.BackdropOf(s);
        var root = Submenu("Inside the meters", null, Backdrops.First(b => b.Key == backdrop.ToString()).Name);
        foreach (var (key, name) in Backdrops)
        {
            root.Items.Add(Choice(name, backdrop.ToString() == key, () => ChangeMeters(x =>
            {
                x.VuMeterBackdrop = key;
                x.VuMeters = true;
            })));
        }
        Section(root, "Opacity");
        foreach (double value in BackdropOpacities)
        {
            double v = value;
            var item = Choice($"{Math.Round(v * 100)}%", Math.Abs(s.VuMeterBackdropOpacity - v) < 0.01, () => ChangeMeters(x => x.VuMeterBackdropOpacity = v));
            item.IsEnabled = backdrop != MeterBackdrop.None;
            root.Items.Add(item);
        }
        return root;
    }

    /// <summary>
    /// Whether the meters and the analyzer are on pieces of their own or together on one, and how. Putting them
    /// together shows both.
    /// </summary>
    private static MenuItem TogetherMenu(string header)
    {
        var s = App.Instance.Settings.Current;
        string chosen = MeterSpectrumPanel.Find(s.MetersWithSpectrum);
        var root = Submenu(header, null, chosen == MeterSpectrumPanel.Apart ? "Apart" : "Together");
        foreach (var option in MeterSpectrumPanel.Arrangements)
        {
            var key = option.Key;
            root.Items.Add(Choice(option.Name, chosen == key, () => ChangeMeters(x =>
            {
                x.MetersWithSpectrum = key;
                if (key == MeterSpectrumPanel.Apart) return;
                x.VuMeters = true;
                x.SpectrumAnalyzer = true;
            })));
        }
        return root;
    }

    public static void ToggleMeters() => ChangeMeters(x => x.VuMeters = !x.VuMeters);

    /// <summary>
    /// Lamp, face or dome color submenu, for the VU meters' look showing: its own (for the domes, the lamps' color), the
    /// album cover's, a ready-made color, or one picked on the wheel. Each look keeps its own; the album colors look
    /// takes its lamps from the cover.
    /// </summary>
    private static MenuItem VuColorMenu(string look, VuPart part, Func<Window?> owner)
    {
        string title = part switch { VuPart.Lamps => "Lamp color", VuPart.Faces => "Face color", _ => "Dome color" };
        if (part == VuPart.Lamps && look == VuTheme.AlbumKey)
            return new MenuItem { Header = title, Icon = PaletteIcon, InputGestureText = "From the cover", IsEnabled = false };
        if (part == VuPart.Domes && !App.Instance.Settings.Current.VuMeterDomesOn)
            return new MenuItem { Header = title, Icon = PaletteIcon, InputGestureText = "Domes hidden", IsEnabled = false };
        var choices = VuColors.For(part);
        var spec = VuColorOf(part, look);
        var root = Submenu(title, PaletteIcon, choices.NameOf(spec));
        root.Items.Add(Choice(choices.OwnName, spec == VuColors.OwnKey, () => SetVuColor(part, look, VuColors.OwnKey)));
        root.Items.Add(Choice(part == VuPart.Faces ? "Album (the cover's color, deepened)" : "Album (the cover's color)", spec == VuColors.AlbumKey,
            () => SetVuColor(part, look, VuColors.AlbumKey)));
        Section(root, "Colors");
        foreach (var (key, name, color) in choices.Presets)
            root.Items.Add(Swatch(name, color, spec == key, () => SetVuColor(part, look, key)));
        // A color from the wheel shows too, so it's clear it's the one in use
        if (VuColors.IsCustom(spec) && choices.Resolve(spec, default) is { } own)
            root.Items.Add(Swatch($"Your color ({spec})", own, true, () => { }));
        root.Items.Add(Command("Pick a color…", PaletteIcon, () => ColorWheelWindow.OpenVuColor(owner(), look, part)));
        return root;
    }

    /// <summary>Where the settings keep a part's colors, by look.</summary>
    private static Dictionary<string, string> VuColorsKept(AppSettings s, VuPart part) => part switch
    {
        VuPart.Lamps => s.VuMeterLamps,
        VuPart.Faces => s.VuMeterFaces,
        _ => s.VuMeterDomes,
    };

    /// <summary>
    /// The color saved for a part of the VU meters, for a look: a preset's key, "Album", "#RRGGBB", or "Own" for the
    /// look's own (for the domes, the lamps' color).
    /// </summary>
    public static string VuColorOf(VuPart part, string look) =>
        VuColorsKept(App.Instance.Settings.Current, part).TryGetValue(look, out var spec) && !string.IsNullOrWhiteSpace(spec) ? spec : VuColors.OwnKey;

    /// <summary>A VU meter color changed, for one part and look or another.</summary>
    public static event EventHandler? VuColorsChanged;

    /// <summary>Keeps a color for a part of the VU meters, for a look, and shows it on the meters; "Own" puts back the look's own.</summary>
    public static void SetVuColor(VuPart part, string look, string spec)
    {
        ChangeMeters(x =>
        {
            var kept = VuColorsKept(x, part);
            if (string.IsNullOrWhiteSpace(spec) || spec == VuColors.OwnKey) kept.Remove(look);
            else kept[look] = spec;
        });
        VuColorsChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Panel finish submenu: the VU meters' own metal, the other metals, carbon fiber, and the light and dark woods.</summary>
    public static MenuItem FinishMenu()
    {
        var finish = PanelFinish.Find(App.Instance.Settings.Current.PanelFinish);
        var current = finish?.Key ?? PanelFinish.MatchKey;
        var root = Submenu("Panel finish", FinishIcon, finish?.Name ?? "Matches the meters");
        root.Items.Add(Choice("Match the VU meters", current == PanelFinish.MatchKey, () => SetFinish(PanelFinish.MatchKey)));
        AddGroup("Metal", f => f.Kind == FinishKind.Metal);
        AddGroup("Composite", f => f.Kind == FinishKind.Carbon);
        AddGroup("Light wood", f => f.Kind == FinishKind.Wood && f.Light);
        AddGroup("Dark wood", f => f.Kind == FinishKind.Wood && !f.Light);
        return root;

        void AddGroup(string title, Func<PanelFinish, bool> include)
        {
            Section(root, title);
            foreach (var f in PanelFinish.All.Where(include))
            {
                var key = f.Key;
                root.Items.Add(Choice(f.Name, current == key, () => SetFinish(key)));
            }
        }
    }

    /// <summary>
    /// Text color submenu: the radio's own, the album art's, a ready-made color or one from the color wheel, and whether
    /// the keys' symbols and labels take it too.
    /// </summary>
    public static MenuItem TextColorMenu(Func<Window?> owner)
    {
        var key = RadioText.Key;
        var root = Submenu("Text color", TextColorIcon, RadioText.Describe(key));
        root.Items.Add(Choice("Default", key == RadioText.DefaultKey, () => RadioText.Use(RadioText.DefaultKey)));
        root.Items.Add(Choice("Match the album art", key == RadioText.AlbumKey, () => RadioText.Use(RadioText.AlbumKey)));
        Section(root, "Colors");
        foreach (var (name, color) in RadioText.Presets)
        {
            var hex = RadioText.ToHex(color);
            root.Items.Add(Swatch(name, color, key == hex, () => RadioText.Use(hex)));
        }
        // A color from the wheel shows too, so it's clear it's the one in use
        if (RadioText.TryParse(key, out var own) && RadioText.Presets.All(p => RadioText.ToHex(p.Color) != key))
            root.Items.Add(Swatch($"Your color ({key})", own, true, () => { }));
        root.Items.Add(Command("Pick a color…", PaletteIcon, () => ColorWheelWindow.OpenTextColor(owner())));
        Section(root);
        root.Items.Add(Toggle("Keys use the text color too", RadioText.KeysMatch, () => RadioText.UseKeys(!RadioText.KeysMatch)));
        return root;
    }

    /// <summary>A choice with a dot of its color beside its name.</summary>
    private static MenuItem Swatch(string name, System.Windows.Media.Color color, bool chosen, Action action) =>
        Swatch(name, new System.Windows.Media.SolidColorBrush(color), chosen, action);

    /// <summary>A choice with a dot beside its name, filled with its colors.</summary>
    private static MenuItem Swatch(string name, System.Windows.Media.Brush fill, bool chosen, Action action)
    {
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 12, Height = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = fill,
            Stroke = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x50, 0, 0, 0)), StrokeThickness = 1,
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(dot);
        header.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        var item = Choice(name, chosen, action);
        item.Header = header;
        System.Windows.Automation.AutomationProperties.SetName(item, name);
        return item;
    }

    /// <summary>
    /// Backlight submenu: the LED strip behind the radio, on or off, and its effect, colors, brightness, speed and
    /// size. Choosing any of them turns it on.
    /// </summary>
    public static MenuItem BacklightMenu()
    {
        var s = App.Instance.Settings.Current;
        var effect = Backlight.FindEffect(s.BacklightEffect);
        var root = Submenu("Backlight", LightIcon, s.Backlight ? effect.Name : "Off");
        root.Items.Add(Toggle("Light up the wall behind the radio", s.Backlight, Backlight.Toggle, "L"));
        Section(root);

        var effects = Submenu("Effect", null, effect.Name);
        foreach (var e in Backlight.Effects.Where(e => !e.Music)) effects.Items.Add(EffectChoice(e));
        Section(effects, "To the music");
        foreach (var e in Backlight.Effects.Where(e => e.Music)) effects.Items.Add(EffectChoice(e));
        root.Items.Add(effects);

        var chosen = Backlight.FindSet(s.BacklightColors);
        string colorsValue = s.BacklightAlbumColors ? "Album art"
            : chosen?.Name ?? (s.BacklightColors.Count == 1
                ? Backlight.Colors.FirstOrDefault(c => string.Equals(c.Hex, s.BacklightColors[0], StringComparison.OrdinalIgnoreCase))?.Name ?? "1 color"
                : $"{s.BacklightColors.Count} colors");
        var colors = Submenu("Colors", null, colorsValue);
        colors.Items.Add(Toggle("Match the album art", s.BacklightAlbumColors,
            () => Backlight.Change(x => { x.BacklightAlbumColors = !x.BacklightAlbumColors; x.Backlight = true; })));
        Section(colors, "One color");
        foreach (var set in Backlight.ColorSets.Where(c => c.Colors.Length == 1)) colors.Items.Add(SetChoice(set));
        Section(colors, "Several colors");
        foreach (var set in Backlight.ColorSets.Where(c => c.Colors.Length > 1)) colors.Items.Add(SetChoice(set));
        Section(colors);
        colors.Items.Add(Command("Pick your own colors…", PaletteIcon, App.Instance.ShowSettingsPage));
        root.Items.Add(colors);

        var levels = new[] { ("Dim", 0.15), ("Low", 0.35), ("Medium", 0.6), ("High", 0.8), ("Bright", 1.0) };
        var brightness = Submenu("Brightness", null, $"{Math.Round(s.BacklightBrightness * 100)}%");
        foreach (var (label, value) in levels)
        {
            double v = value;
            brightness.Items.Add(Choice($"{label} ({Math.Round(v * 100)}%)", Math.Abs(s.BacklightBrightness - v) < 0.01,
                () => Backlight.Change(x => { x.BacklightBrightness = v; x.Backlight = true; })));
        }
        root.Items.Add(brightness);

        var speeds = new[] { ("Slow", 0.5), ("Normal", 1.0), ("Fast", 1.8), ("Very fast", 2.8) };
        var speed = Submenu("Speed", null, speeds.FirstOrDefault(x => Math.Abs(s.BacklightSpeed - x.Item2) < 0.01).Item1 ?? $"{s.BacklightSpeed:0.#}×");
        foreach (var (label, value) in speeds)
        {
            double v = value;
            speed.Items.Add(Choice(label, Math.Abs(s.BacklightSpeed - v) < 0.01,
                () => Backlight.Change(x => { x.BacklightSpeed = v; x.Backlight = true; })));
        }
        root.Items.Add(speed);

        var size = Backlight.FindSize(s.BacklightSize);
        var sizes = Submenu("Glow size", null, size.Name);
        foreach (var option in Backlight.Sizes)
        {
            var key = option.Key;
            sizes.Items.Add(Choice(option.Name, size.Key == key, () => Backlight.Change(x => { x.BacklightSize = key; x.Backlight = true; })));
        }
        root.Items.Add(sizes);

        Section(root);
        root.Items.Add(Command("More backlight settings…", null, App.Instance.ShowSettingsPage));
        return root;

        MenuItem EffectChoice(BacklightEffect e)
        {
            var key = e.Key;
            return Choice(e.Name, effect.Key == key, () => Backlight.Change(x => { x.BacklightEffect = key; x.Backlight = true; }));
        }

        MenuItem SetChoice(BacklightColorSet set) =>
            Choice(set.Name, !s.BacklightAlbumColors && chosen == set, () => Backlight.Change(x =>
            {
                x.BacklightColors = set.Colors.ToList();
                x.BacklightAlbumColors = false;
                x.Backlight = true;
            }));
    }

    /// <summary>Changes the panel's finish on the radio (and the setting), redrawing every unit on it.</summary>
    public static void SetFinish(string key)
    {
        var settings = App.Instance.Settings;
        settings.Current.PanelFinish = PanelFinish.Find(key)?.Key ?? PanelFinish.MatchKey;
        settings.Save();
        PanelFinish.Use(settings.Current.PanelFinish);
    }

    /// <summary>Spectrum analyzer submenu: show or hide it, its look, its bar and background colors, its pattern and where it sits.</summary>
    public static MenuItem SpectrumMenu(Func<Window?> owner)
    {
        var s = App.Instance.Settings.Current;
        var root = Submenu("Spectrum analyzer", SpectrumIcon, OnOff(s.SpectrumAnalyzer));
        root.Items.Add(Toggle("Show spectrum analyzer", s.SpectrumAnalyzer, ToggleSpectrum, "S"));
        Section(root, "Look · A for the next");
        string look = SpectrumDeck.FindLook(s.SpectrumLook).Key;
        foreach (var option in SpectrumDeck.Looks)
        {
            var key = option.Key;
            root.Items.Add(Choice(option.Name, look == key, () => ChangeMeters(x =>
            {
                x.SpectrumLook = key;
                x.SpectrumAnalyzer = true;
            })));
        }
        root.Items.Add(SpectrumColorsMenu(look, owner));
        root.Items.Add(SpectrumBackgroundMenu(look, owner));
        Section(root, "Pattern · P for the next");
        string pattern = SpectrumDeck.FindPattern(s.SpectrumPattern).Key;
        foreach (var option in SpectrumDeck.Patterns)
        {
            var key = option.Key;
            root.Items.Add(Choice(option.Name, pattern == key, () => ChangeMeters(x =>
            {
                x.SpectrumPattern = key;
                x.SpectrumAnalyzer = true;
            })));
        }
        Section(root);
        root.Items.Add(TogetherMenu("With the VU meters"));
        return root;
    }

    public static void ToggleSpectrum() => ChangeMeters(x => x.SpectrumAnalyzer = !x.SpectrumAnalyzer);

    /// <summary>
    /// Bar colors submenu, for the look showing: its own colors, the album cover's, a ready-made set, or colors picked
    /// on the wheel. Each look keeps its own; the album colors look has nothing to choose.
    /// </summary>
    private static MenuItem SpectrumColorsMenu(string look, Func<Window?> owner)
    {
        if (look == SpectrumDeck.AlbumKey)
            return new MenuItem { Header = "Bar colors", Icon = PaletteIcon, InputGestureText = "From the cover", IsEnabled = false };
        var spec = SpectrumColorsOf(look);
        var root = Submenu("Bar colors", PaletteIcon, SpectrumPalette.NameOf(spec));
        root.Items.Add(Choice("The look's own", spec == SpectrumPalette.OwnKey, () => SetSpectrumColors(look, SpectrumPalette.OwnKey)));
        root.Items.Add(Choice("Album (the cover's color)", spec == SpectrumPalette.AlbumKey, () => SetSpectrumColors(look, SpectrumPalette.AlbumKey)));
        Section(root, "Colors");
        foreach (var preset in SpectrumPalette.Presets)
        {
            var key = preset.Key;
            root.Items.Add(Swatch(preset.Name, Rising(preset.Run), spec == key, () => SetSpectrumColors(look, key)));
        }
        // Colors from the wheel show too, so it's clear they're the ones in use
        if (SpectrumPalette.TryParseCustom(spec, out var foot, out var top, out _))
            root.Items.Add(Swatch("Your colors", Rising(new[] { foot, top }), true, () => { }));
        root.Items.Add(Command("Pick colors…", PaletteIcon, () => ColorWheelWindow.OpenBarColors(owner(), look)));
        return root;
    }

    /// <summary>
    /// Background submenu, for the look showing: its own background, a deep shade of the album cover's color, a
    /// ready-made color, or one picked on the wheel. Each look keeps its own.
    /// </summary>
    private static MenuItem SpectrumBackgroundMenu(string look, Func<Window?> owner)
    {
        var spec = SpectrumBackgroundOf(look);
        var root = Submenu("Background", PaletteIcon, SpectrumBackground.NameOf(spec));
        root.Items.Add(Choice("The look's own", spec == SpectrumBackground.OwnKey, () => SetSpectrumBackground(look, SpectrumBackground.OwnKey)));
        root.Items.Add(Choice("Album (the cover's color, deepened)", spec == SpectrumBackground.AlbumKey,
            () => SetSpectrumBackground(look, SpectrumBackground.AlbumKey)));
        Section(root, "Colors");
        foreach (var (key, name, color) in SpectrumBackground.Presets)
            root.Items.Add(Swatch(name, color, spec == key, () => SetSpectrumBackground(look, key)));
        // A color from the wheel shows too, so it's clear it's the one in use
        if (SpectrumBackground.IsCustom(spec) && SpectrumBackground.Resolve(spec, default) is { } own)
            root.Items.Add(Swatch($"Your color ({spec})", own, true, () => { }));
        root.Items.Add(Command("Pick a color…", PaletteIcon, () => ColorWheelWindow.OpenBackground(owner(), look)));
        return root;
    }

    /// <summary>Colors running from the bottom up, like a bar's.</summary>
    private static System.Windows.Media.Brush Rising(System.Windows.Media.Color[] run)
    {
        var brush = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
        for (int k = 0; k < run.Length; k++) brush.GradientStops.Add(new System.Windows.Media.GradientStop(run[k], k / (double)(run.Length - 1)));
        brush.Freeze();
        return brush;
    }

    /// <summary>The bar colors saved for a look: a preset's key, "Album", three colors, or "Own" for the look's own.</summary>
    public static string SpectrumColorsOf(string look) =>
        App.Instance.Settings.Current.SpectrumColors.TryGetValue(look, out var spec) && !string.IsNullOrWhiteSpace(spec) ? spec : SpectrumPalette.OwnKey;

    /// <summary>The background saved for a look: a preset's key, "Album", "#RRGGBB", or "Own" for the look's own.</summary>
    public static string SpectrumBackgroundOf(string look) =>
        App.Instance.Settings.Current.SpectrumBackgrounds.TryGetValue(look, out var spec) && !string.IsNullOrWhiteSpace(spec) ? spec : SpectrumBackground.OwnKey;

    /// <summary>The bar colors or a background changed, for one look or another.</summary>
    public static event EventHandler? SpectrumColorsChanged;

    /// <summary>Keeps a background for a look, and shows it on the analyzer; "Own" puts back the look's own.</summary>
    public static void SetSpectrumBackground(string look, string spec)
    {
        ChangeMeters(x =>
        {
            if (string.IsNullOrWhiteSpace(spec) || spec == SpectrumBackground.OwnKey) x.SpectrumBackgrounds.Remove(look);
            else x.SpectrumBackgrounds[look] = spec;
        });
        SpectrumColorsChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Keeps bar colors for a look, and shows them on the analyzer; "Own" puts back the look's own.</summary>
    public static void SetSpectrumColors(string look, string spec)
    {
        ChangeMeters(x =>
        {
            if (string.IsNullOrWhiteSpace(spec) || spec == SpectrumPalette.OwnKey) x.SpectrumColors.Remove(look);
            else x.SpectrumColors[look] = spec;
        });
        SpectrumColorsChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Equalizer submenu: show or hide the unit, switch it in or out, presets, and where it sits.</summary>
    public static MenuItem EqualizerMenu()
    {
        var app = App.Instance;
        var s = app.Settings.Current;
        var eq = app.Player.Equalizer;
        var names = PlayerService.GetEqualizerPresets();
        var root = Submenu("Equalizer", EqualizerIcon, OnOff(s.EqualizerUnit));
        root.Items.Add(Toggle("Show equalizer", s.EqualizerUnit, ToggleEqualizer, "E"));
        Section(root, "Sound · Q for the next preset");
        root.Items.Add(Toggle("Equalizer in", eq.On, () => eq.On = !eq.On, "I"));
        root.Items.Add(Toggle("Low cut (75 Hz)", eq.LowCut, () => eq.LowCut = !eq.LowCut));
        var presets = Submenu("Preset", ListIcon, eq.On ? eq.PresetName : "Out");
        for (int i = 0; i < names.Count; i++)
        {
            int index = i;
            presets.Items.Add(Choice(names[i], eq.On && eq.Preset == i, () => app.Player.LoadEqualizerPreset(index)));
        }
        root.Items.Add(presets);
        root.Items.Add(Command("Flat (all faders to 0 dB)", ResetIcon, eq.Flat));
        Section(root, "Stations");
        root.Items.Add(Toggle("Each station keeps its own equalizer", s.EqualizerPerStation,
            () => app.Player.EqualizerPerStation = !app.Player.EqualizerPerStation));
        if (s.EqualizerPerStation && app.Player.HasOwnEqualizer)
        {
            root.Items.Add(Command("Use the standard equalizer for this station", ResetIcon, app.Player.UseStandardEqualizer));
            root.Items.Add(Command("Make this the standard equalizer", null, app.Player.MakeStandardEqualizer));
        }
        Section(root, "Faders");
        root.Items.Add(Toggle("Light by loudness (FBQ)", eq.Fbq, () => eq.Fbq = !eq.Fbq));
        return root;
    }

    public static void ToggleEqualizer() => ChangeMeters(x => x.EqualizerUnit = !x.EqualizerUnit);

    /// <summary>Sound submenu: which device plays the sound, leveling, and an equalizer for each station.</summary>
    public static MenuItem SoundMenu()
    {
        var app = App.Instance;
        var s = app.Settings.Current;
        var root = Submenu("Sound", SoundIcon, s.AudioDevice == null ? "Windows default" : s.AudioDeviceName);
        Section(root, "Play through");
        root.Items.Add(Choice("Windows default", s.AudioDevice == null, () => app.Player.SetOutputDevice(null, null)));
        // The audio engine lists the devices, so they're filled in as the submenu opens
        var looking = new MenuItem { Header = "Looking for devices…", IsEnabled = false };
        root.Items.Add(looking);
        bool filled = false;
        root.SubmenuOpened += async (_, e) =>
        {
            if (filled || !ReferenceEquals(e.OriginalSource, root)) return;
            filled = true;
            var devices = await app.Player.GetOutputDevicesAsync();
            int at = root.Items.IndexOf(looking);
            if (at < 0) return;
            root.Items.Remove(looking);
            foreach (var d in devices)
            {
                var device = d;
                root.Items.Insert(at++, Choice(d.Name, s.AudioDevice == d.Id, () => app.Player.SetOutputDevice(device.Id, device.Name)));
            }
            if (s.AudioDevice is { } id && devices.All(d => d.Id != id))
                root.Items.Insert(at, new MenuItem
                {
                    Header = $"{s.AudioDeviceName ?? "The chosen device"} (not connected)",
                    IsCheckable = true, IsChecked = true, Tag = "Choice", IsEnabled = false,
                });
        };
        Section(root);
        root.Items.Add(Toggle("Level out loudness", s.VolumeLeveling, () => app.Leveler.Enabled = !app.Leveler.Enabled));
        root.Items.Add(Toggle("Each station keeps its own equalizer", s.EqualizerPerStation,
            () => app.Player.EqualizerPerStation = !app.Player.EqualizerPerStation));
        return root;
    }

    /// <summary>World map submenu: show or hide it, whose stations, and where it sits.</summary>
    public static MenuItem MapMenu()
    {
        var s = App.Instance.Settings.Current;
        bool all = s.WidgetMapSource != MapPageViewModel.LibrarySource;
        var root = Submenu("World map", MapIcon, OnOff(s.WidgetMap));
        root.Items.Add(Toggle("Show world map", s.WidgetMap, ToggleMap, "W"));
        root.Items.Add(Toggle("Show the key", s.WidgetMapKeyOpen, () => ChangeMeters(x =>
        {
            x.WidgetMapKeyOpen = !x.WidgetMapKeyOpen;
            if (x.WidgetMapKeyOpen) x.WidgetMap = true;
        })));
        Section(root, "Stations");
        root.Items.Add(Choice("Every station", all, () => ChangeMeters(x =>
        {
            x.WidgetMapSource = MapPageViewModel.DirectorySource;
            x.WidgetMap = true;
        })));
        root.Items.Add(Choice("Your stations", !all, () => ChangeMeters(x =>
        {
            x.WidgetMapSource = MapPageViewModel.LibrarySource;
            x.WidgetMap = true;
        })));
        // Marking the stations clicked, as in the World map page's key and a dot's own menu
        MapActions.AddMarkItems(root);
        return root;
    }

    public static void ToggleMap() => ChangeMeters(x => x.WidgetMap = !x.WidgetMap);

    public static void NextSpectrumLook() => ChangeMeters(x => x.SpectrumLook = Next(SpectrumDeck.Looks, SpectrumDeck.FindLook(x.SpectrumLook)));

    public static void NextSpectrumPattern() => ChangeMeters(x => x.SpectrumPattern = Next(SpectrumDeck.Patterns, SpectrumDeck.FindPattern(x.SpectrumPattern)));

    private static string Next(IReadOnlyList<SpectrumOption> options, SpectrumOption current)
    {
        int i = 0;
        while (i < options.Count && options[i] != current) i++;
        return options[(i + 1) % options.Count].Key;
    }

    public static void ToggleMeterMode() => ChangeMeters(x => x.VuMeterMode = x.VuMeterMode == "Tone" ? "Stereo" : "Tone");

    /// <summary>
    /// The meters' Stack key: stacks them beside the analyzer (putting the two together, if they were apart), or puts
    /// stacked meters side by side again.
    /// </summary>
    public static void ToggleStackedMeters() => ChangeMeters(x => x.MetersWithSpectrum = MeterSpectrumPanel.Restacked(WidgetUnits.Together(x)));

    /// <summary>What plays inside the meters, chosen on their Inside strip.</summary>
    public static void SetMeterBackdrop(MeterBackdrop backdrop) => ChangeMeters(x => x.VuMeterBackdrop = backdrop.ToString());

    /// <summary>How strongly what plays inside the meters shows, chosen on their Inside strip.</summary>
    public static void SetMeterBackdropOpacity(double opacity) =>
        ChangeMeters(x => x.VuMeterBackdropOpacity = Math.Round(Math.Clamp(opacity, 0.1, 1), 2));

    /// <summary>How the meters and the analyzer sit together, after one was dragged to a new place.</summary>
    public static void SetMetersWithSpectrum(string arrangement) => ChangeMeters(x => x.MetersWithSpectrum = MeterSpectrumPanel.Find(arrangement));

    public static void ChangeMeters(Action<AppSettings> change)
    {
        var settings = App.Instance.Settings;
        change(settings.Current);
        settings.Save();
        App.Instance.RefreshWidgetLayout();
    }

    /// <summary>Visualizer submenu: full screen, presets, how often they change, and which style.</summary>
    public static MenuItem VisualizerMenu()
    {
        var app = App.Instance;
        var vis = app.Visualizer;
        var settings = app.Settings;
        var root = Submenu("Visualizer", VisualizerIcon, null);
        root.Items.Add(Command("Full screen", FullScreenIcon, app.ShowVisualizer, "F11"));
        if (!vis.IsAvailable)
        {
            root.Items.Add(new MenuItem { Header = vis.Error, IsEnabled = false });
            return root;
        }
        Section(root, "Presets");
        root.Items.Add(Command("Next preset", NextIcon, vis.NextPreset));
        root.Items.Add(Command("Previous preset", PreviousIcon, vis.PreviousPreset));
        root.Items.Add(Toggle("Keep this preset", vis.IsLocked, () => vis.IsLocked = !vis.IsLocked));

        var timings = new[] { ("Every 10 seconds", 10), ("Every 20 seconds", 20), ("Every 30 seconds", 30), ("Every minute", 60), ("Every 2 minutes", 120), ("Never", 0) };
        int seconds = settings.Current.VisualizerPresetSeconds;
        var every = Submenu("Change preset", TimerIcon, timings.FirstOrDefault(t => t.Item2 == seconds).Item1 ?? $"Every {seconds} seconds");
        foreach (var (label, value) in timings)
        {
            int v = value;
            every.Items.Add(Choice(label, seconds == v, () =>
            {
                settings.Current.VisualizerPresetSeconds = v;
                settings.Save();
                vis.ApplySettings();
            }));
        }
        root.Items.Add(every);

        var current = settings.Current.VisualizerCategory ?? "";
        var styles = Submenu("Style", PaletteIcon, current.Length == 0 ? "All styles" : current);
        styles.Items.Add(Choice("All styles", current.Length == 0, () => SetCategory("")));
        if (vis.Categories.Count > 0) Section(styles);
        foreach (var c in vis.Categories)
        {
            var category = c;
            styles.Items.Add(Choice(category, current == category, () => SetCategory(category)));
        }
        if (vis.Categories.Count == 0) styles.Items.Add(new MenuItem { Header = "Start the visualizer to see its styles", IsEnabled = false });
        root.Items.Add(styles);
        return root;

        void SetCategory(string category)
        {
            settings.Current.VisualizerCategory = category;
            settings.Save();
            vis.ApplySettings();
        }
    }

    // ------------------------------------------------------------------ building blocks (see Themes/Menus.xaml)

    /// <summary>An item that does something, with an icon and its shortcut key.</summary>
    public static MenuItem Command(string header, string? icon, Action action, string? shortcut = null)
    {
        var item = new MenuItem { Header = header, Icon = icon, InputGestureText = shortcut ?? "" };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Something that's on or off: a check mark shows when it's on.</summary>
    public static MenuItem Toggle(string header, bool on, Action action, string? shortcut = null)
    {
        var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = on, InputGestureText = shortcut ?? "" };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>One of several choices: a dot marks the one chosen.</summary>
    public static MenuItem Choice(string header, bool chosen, Action action, string? shortcut = null)
    {
        var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = chosen, Tag = "Choice", InputGestureText = shortcut ?? "" };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>A submenu, with an icon and what it's set to now (shown in gray beside it).</summary>
    public static MenuItem Submenu(string header, string? icon, string? value) =>
        new() { Header = header, Icon = icon, InputGestureText = value ?? "" };

    /// <summary>A small heading over a group of items.</summary>
    public static MenuItem Heading(string text) =>
        new() { Header = text, Style = (Style)Application.Current.FindResource("MenuHeading") };

    /// <summary>Starts a new group: a line (unless the menu is empty or already ends with one), then a heading if given.</summary>
    public static void Section(ItemsControl menu, string? heading = null)
    {
        if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
        if (heading != null) menu.Items.Add(Heading(heading));
    }
}

/// <summary>Puts the VU meters, analyzer, equalizer and map above or below a radio, or hides them, without moving the radio itself.</summary>
internal static class WidgetUnits
{
    public const string MapKey = "map", MetersKey = "meters", SpectrumKey = "spectrum", EqualizerKey = "equalizer", RadioKey = "radio";

    private static readonly string[] Units = { MapKey, MetersKey, SpectrumKey, EqualizerKey };

    /// <summary>Set while a piece is dragged to a new place: the window stays where it is, rather than keeping the radio still.</summary>
    public static bool HoldWindow { get; set; }

    public static bool IsBelow(AppSettings s, string key) => key switch
    {
        MapKey => s.WidgetMapPosition == "Below",
        MetersKey => s.VuMeterPosition == "Below",
        SpectrumKey => s.SpectrumPosition == "Below",
        EqualizerKey => s.EqualizerPosition != "Above",
        _ => false,
    };

    private static void SetBelow(AppSettings s, string key, bool below)
    {
        string value = below ? "Below" : "Above";
        switch (key)
        {
            case MapKey: s.WidgetMapPosition = value; break;
            case MetersKey: s.VuMeterPosition = value; break;
            case SpectrumKey: s.SpectrumPosition = value; break;
            case EqualizerKey: s.EqualizerPosition = value; break;
        }
    }

    /// <summary>
    /// The pieces top to bottom, hidden ones too: the order they were dragged into, or with none, the one from their
    /// positions (map, meters, analyzer and equalizer above the radio, then the same back out below it). A unit moved
    /// to the other side of the radio from a menu goes right next to the radio there.
    /// </summary>
    public static List<string> Order(AppSettings s)
    {
        var order = new List<string>();
        if (s.WidgetOrder != null)
            foreach (string key in s.WidgetOrder)
                if ((key == RadioKey || Units.Contains(key)) && !order.Contains(key)) order.Add(key);
        if (order.Count == 0)
        {
            order.AddRange(Units.Where(k => !IsBelow(s, k)));
            order.Add(RadioKey);
            order.AddRange(Units.Reverse().Where(k => IsBelow(s, k)));
            return order;
        }
        if (!order.Contains(RadioKey)) order.Add(RadioKey);
        foreach (string key in Units)
        {
            if (!order.Contains(key)) order.Add(key);
            bool below = IsBelow(s, key);
            int at = order.IndexOf(key);
            if (below == at > order.IndexOf(RadioKey)) continue;
            order.RemoveAt(at);
            int radio = order.IndexOf(RadioKey);
            order.Insert(below ? radio + 1 : radio, key);
        }
        return order;
    }

    /// <summary>
    /// Lets the analyzer's grab bar change its height: its bottom edge stays where it is on screen, and the radio
    /// moves up as the analyzer grows (as far as the top of the screen). The height is kept when it's let go.
    /// </summary>
    public static void AttachSpectrumGrab(Window window, SpectrumDeck spectrum)
    {
        spectrum.StretchDragged += (_, stretch) => GrowKeepingBottom(window, spectrum, () => spectrum.Stretch = stretch);
        spectrum.StretchPicked += (_, _) =>
        {
            var settings = App.Instance.Settings;
            settings.Current.SpectrumHeight = Math.Round(spectrum.Stretch, 3);
            settings.Save();
            WidgetPlacement.KeepOnScreen(window);
        };
    }

    /// <summary>
    /// Lets the stacked meters' grab bar make them bigger, as the analyzer's does: the piece's bottom edge stays where
    /// it is on screen, and the radio moves up as the meters grow. The size is kept when it's let go.
    /// </summary>
    public static void AttachMetersGrab(Window window, MeterSpectrumPanel meterUnit)
    {
        meterUnit.GrowthDragged += (_, growth) => GrowKeepingBottom(window, meterUnit, () => meterUnit.StackGrowth = growth);
        meterUnit.GrowthPicked += (_, _) =>
        {
            var settings = App.Instance.Settings;
            settings.Current.StackedMetersHeight = Math.Round(meterUnit.StackGrowth, 3);
            settings.Save();
            WidgetPlacement.KeepOnScreen(window);
        };
    }

    /// <summary>
    /// Resizes a piece of the radio while its bottom edge stays where it is on screen: the radio moves up as the piece
    /// grows (as far as the top of the screen) and down as it shrinks.
    /// </summary>
    private static void GrowKeepingBottom(Window window, FrameworkElement piece, Action resize)
    {
        if (!window.IsLoaded || PresentationSource.FromVisual(piece) is not { CompositionTarget: { } target })
        {
            resize();
            return;
        }
        double before = piece.TranslatePoint(new Point(0, piece.ActualHeight), window).Y;
        resize();
        window.UpdateLayout();
        double after = piece.TranslatePoint(new Point(0, piece.ActualHeight), window).Y;
        var area = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(window).Handle).WorkingArea;
        double screenTop = target.TransformFromDevice.Transform(new Point(area.Left, area.Top)).Y;
        // The window lands on whole pixels: going on from where it was meant to be, not where it landed, keeps those
        // roundings from adding up over a drag
        double from = s_meantTop.TryGetValue(window, out var meant) && Math.Abs(meant.Value - window.Top) < 1 ? meant.Value : window.Top;
        double top = Math.Max(screenTop, from - (after - before));
        s_meantTop.AddOrUpdate(window, new StrongBox<double>(top));
        if (Math.Abs(top - window.Top) > 0.1) window.Top = top;
    }

    private static readonly ConditionalWeakTable<Window, StrongBox<double>> s_meantTop = new();

    /// <summary>Keeps the pieces in this order, and each unit's position (above or below the radio) with it.</summary>
    public static void SetOrder(AppSettings s, List<string> order)
    {
        s.WidgetOrder = order.ToList();
        int radio = order.IndexOf(RadioKey);
        foreach (string key in Units) SetBelow(s, key, order.IndexOf(key) > radio);
    }

    /// <summary>
    /// Shows or hides the VU meters, the spectrum analyzer, the equalizer and the world map, and puts the pieces in
    /// their order (<see cref="Order"/>), without moving the radio on screen (unless <see cref="HoldWindow"/>). The
    /// window's grid has the title bar (app mode) in row 0 and the pieces in the rows after it, top to bottom.
    /// <paramref name="above"/> and <paramref name="below"/> are a unit's margins above the radio and below it;
    /// <paramref name="arrange"/>, when given, changes them once every unit is in its row and shown or hidden. With the
    /// meters and the analyzer put together (<see cref="Together"/>), the analyzer moves from
    /// <paramref name="spectrumSlot"/> into <paramref name="meterUnit"/>, on the meters' piece, and its own piece hides.
    /// </summary>
    public static void Apply(Window window, FrameworkElement radio, FrameworkElement meterHost, MeterSpectrumPanel meterUnit,
        VuMeterDeck meters, FrameworkElement spectrumHost, Decorator spectrumSlot, SpectrumDeck spectrum,
        FrameworkElement equalizerHost, EqualizerDeck equalizer, FrameworkElement mapHost, MapDeck map, Thickness above,
        Thickness below, Action? arrange = null)
    {
        var s = App.Instance.Settings.Current;
        bool track = !HoldWindow && window.IsLoaded && window.IsVisible;
        var before = track ? radio.TranslatePoint(new Point(), window) : default;

        var together = Together(s);
        meterUnit.StackGrowth = s.StackedMetersHeight;
        meterUnit.Combine(spectrum, spectrumSlot, together);
        // The meters' Stack key shows while the analyzer is on, to stack them beside it (or put them side by side again)
        meters.CanStack = s.VuMeters && s.SpectrumAnalyzer;
        var order = Order(s);
        int Row(string key) => 1 + order.IndexOf(key);
        Place(mapHost, s.WidgetMap, IsBelow(s, MapKey), Row(MapKey), above, below);
        Place(meterHost, s.VuMeters, IsBelow(s, MetersKey), Row(MetersKey), above, below);
        Place(spectrumHost, s.SpectrumAnalyzer && together == null, IsBelow(s, SpectrumKey), Row(SpectrumKey), above, below);
        Place(equalizerHost, s.EqualizerUnit, IsBelow(s, EqualizerKey), Row(EqualizerKey), above, below);
        Grid.SetRow(radio, Row(RadioKey));
        arrange?.Invoke();
        equalizer.PlateKey = s.VuMeterTheme;
        map.PlateKey = s.VuMeterTheme;
        WidgetMap.Sync(map);
        meters.LampsByLook = s.VuMeterLamps;
        meters.FacesByLook = s.VuMeterFaces;
        meters.DomesByLook = s.VuMeterDomes;
        meters.ShowDomes = s.VuMeterDomesOn;
        meters.ThemeKey = s.VuMeterTheme;
        meters.ToneMode = s.VuMeterMode == "Tone";
        StyleSpectrum(spectrum, s);
        if (together == null) spectrum.Stretch = s.SpectrumHeight;
        // Inside the meters, the analyzers take the analyzer's look and colors
        meters.StyleSpectrum(inside => StyleSpectrum(inside, s));
        meters.Backdrop = BackdropOf(s);
        meters.BackdropOpacity = s.VuMeterBackdropOpacity;
        if (!track) return;

        window.UpdateLayout();
        var after = radio.TranslatePoint(new Point(), window);
        if (Math.Abs(after.X - before.X) > 0.5) window.Left -= after.X - before.X;
        if (Math.Abs(after.Y - before.Y) > 0.5) window.Top -= after.Y - before.Y;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => WidgetPlacement.KeepOnScreen(window));
    }

    private static void StyleSpectrum(SpectrumDeck spectrum, AppSettings s)
    {
        spectrum.ColorsByLook = s.SpectrumColors;
        spectrum.BackgroundsByLook = s.SpectrumBackgrounds;
        spectrum.LookKey = s.SpectrumLook;
        spectrum.PatternKey = s.SpectrumPattern;
    }

    /// <summary>
    /// How the meters and the analyzer share a piece (see <see cref="MeterSpectrumPanel"/>), while both are shown and
    /// put together; null while they're apart.
    /// </summary>
    public static string? Together(AppSettings s)
    {
        string arrangement = MeterSpectrumPanel.Find(s.MetersWithSpectrum);
        return s.VuMeters && s.SpectrumAnalyzer && arrangement != MeterSpectrumPanel.Apart ? arrangement : null;
    }

    /// <summary>What plays inside the meters.</summary>
    public static MeterBackdrop BackdropOf(AppSettings s) =>
        Enum.TryParse<MeterBackdrop>(s.VuMeterBackdrop, out var backdrop) && Enum.IsDefined(backdrop) ? backdrop : MeterBackdrop.None;

    private static void Place(FrameworkElement unit, bool show, bool isBelow, int row, Thickness above, Thickness below)
    {
        unit.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(unit, row);
        unit.Margin = isBelow ? below : above;
    }
}

/// <summary>Connects a radio's world map unit to the app: its stations, playing them, and the MINE / ALL keys.</summary>
internal static class WidgetMap
{
    /// <summary>Each map unit's key (shown in its own window beside the radio).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MapDeck, RadioMapKey> Keys = new();

    private static bool ShowsAll => App.Instance.Settings.Current.WidgetMapSource != MapPageViewModel.LibrarySource;

    public static void Attach(MapDeck deck)
    {
        var app = App.Instance;
        MapActions.Attach(deck.Map, () => deck.Map.Stations);
        deck.ShowsAll = ShowsAll;

        // KEY: the key in its own window beside the radio, open until it's closed (with KEY again, its ×, or the menu)
        var key = new RadioMapKey();
        Keys.Add(deck, key);
        key.CloseRequested += (_, _) => WidgetMenu.ChangeMeters(x => x.WidgetMapKeyOpen = false);
        deck.KeyOpen = app.Settings.Current.WidgetMapKeyOpen;
        deck.KeyClicked += (_, _) => WidgetMenu.ChangeMeters(x => x.WidgetMapKeyOpen = !x.WidgetMapKeyOpen);
        RadioMapKeyWindow? keyWindow = null;
        void ShowKey()
        {
            var radio = Window.GetWindow(deck);
            bool show = deck.KeyOpen && deck.IsVisible && radio is { IsVisible: true };
            if (!show)
            {
                keyWindow?.Hide();
                return;
            }
            if (keyWindow != null && keyWindow.Radio != radio)
            {
                keyWindow.Close();
                keyWindow = null;
            }
            if (keyWindow == null)
            {
                keyWindow = new RadioMapKeyWindow(radio!, deck, key);
                var closing = keyWindow;
                closing.Closed += (_, _) =>
                {
                    if (keyWindow == closing) keyWindow = null;
                };
            }
            keyWindow.Place();
            if (!keyWindow.IsVisible) keyWindow.Show();
        }
        // After the radio has laid itself out, so the key goes where the radio really is
        void ShowKeySoon() => deck.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ShowKey);
        deck.KeyOpenChanged += (_, _) => ShowKeySoon();
        deck.IsVisibleChanged += (_, _) => ShowKeySoon();
        EventHandler onMarks = (_, _) => Recount(deck);

        EventHandler onChanged = (_, _) =>
        {
            if (deck.IsVisible) Refresh(deck);
        };
        deck.Loaded += (_, _) =>
        {
            app.StationMap.Changed -= onChanged;
            app.StationMap.Changed += onChanged;
            app.MapMarks.Changed -= onMarks;
            app.MapMarks.Changed += onMarks;
            Recount(deck);
        };
        deck.Unloaded += (_, _) =>
        {
            app.StationMap.Changed -= onChanged;
            app.MapMarks.Changed -= onMarks;
            keyWindow?.Close();
        };
        // The station list is only fetched (or read from this PC) once the map is on screen
        deck.IsVisibleChanged += (_, _) =>
        {
            if (deck.IsVisible) _ = LoadAsync(deck);
        };
        deck.SourceClicked += (_, all) => WidgetMenu.ChangeMeters(x =>
            x.WidgetMapSource = all ? MapPageViewModel.DirectorySource : MapPageViewModel.LibrarySource);
    }

    /// <summary>Follows the settings after they changed (e.g. MINE / ALL from the menu).</summary>
    public static void Sync(MapDeck deck)
    {
        deck.KeyOpen = App.Instance.Settings.Current.WidgetMapKeyOpen;
        if (deck.ShowsAll == ShowsAll) return;
        deck.ShowsAll = ShowsAll;
        if (deck.IsVisible) _ = LoadAsync(deck);
    }

    private static void Refresh(MapDeck deck)
    {
        deck.Map.Stations = App.Instance.StationMap.Build(deck.ShowsAll);
        Recount(deck);
    }

    /// <summary>The key's counts follow the map's stations and the marks.</summary>
    private static void Recount(MapDeck deck)
    {
        if (Keys.TryGetValue(deck, out var key)) key.Model.Refresh(deck.Map.Stations, deck.ShowsAll);
    }

    private static async Task LoadAsync(MapDeck deck)
    {
        try
        {
            Refresh(deck);
            await App.Instance.StationMap.LoadAsync(deck.ShowsAll, refresh: false);
            Refresh(deck);
        }
        catch (Exception ex)
        {
            Log.Error("Loading the radio's map failed", ex);
        }
    }
}
