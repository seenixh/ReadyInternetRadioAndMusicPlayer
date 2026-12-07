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

    /// <summary>
    /// The first time on a new install, with every unit showing: the radio gets smaller if it has to, so all of it fits
    /// on the screen, and it opens in the middle of the screen.
    /// </summary>
    public static void FitFirstShow(Window window, FrameworkElement root, Action applyLayout)
    {
        if (!App.Instance.TakeFirstShowFit()) return;
        var settings = App.Instance.Settings;
        var work = SystemParameters.WorkArea;
        double now = RadioResize.Clamp(settings.Current.WidgetScale);
        window.UpdateLayout();
        double w = root.ActualWidth * now, h = root.ActualHeight * now;
        if (w > 1 && h > 1)
        {
            // The margins around the radio don't scale
            double spareW = window.ActualWidth - w, spareH = window.ActualHeight - h;
            double fits = now * Math.Min((work.Width - 24 - spareW) / w, (work.Height - 24 - spareH) / h);
            double scale = Math.Clamp(Math.Floor(fits * 100) / 100, RadioResize.Smallest, now);
            if (scale < now - 0.001)
            {
                settings.Current.WidgetScale = scale;
                settings.Save();
                applyLayout();
                window.UpdateLayout();
            }
        }
        window.Left = work.Left + Math.Max(0, (work.Width - window.ActualWidth) / 2);
        window.Top = work.Top + Math.Max(0, (work.Height - window.ActualHeight) / 2);
        Save(window);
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
        menu.Items.Add(MetersMenu());
        menu.Items.Add(SpectrumMenu());
        menu.Items.Add(EqualizerMenu());
        menu.Items.Add(VisualizerMenu());

        // How the radio looks
        Section(menu, "Look");
        var style = Submenu("Radio style", StyleIcon, modern ? "Modern" : "Vintage");
        style.Items.Add(Choice("Modern", modern, () => app.SetWidgetStyle("Modern")));
        style.Items.Add(Choice("Vintage", !modern, () => app.SetWidgetStyle("Vintage")));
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

    /// <summary>VU meters submenu: show or hide them, their look, what they measure and where they sit.</summary>
    public static MenuItem MetersMenu()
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
        Section(root, "Needles show");
        root.Items.Add(Choice("Left and right", s.VuMeterMode != "Tone", () => ChangeMeters(x => x.VuMeterMode = "Stereo")));
        root.Items.Add(Choice("Bass and treble", s.VuMeterMode == "Tone", () => ChangeMeters(x => x.VuMeterMode = "Tone")));
        AddPosition(root, s.VuMeterPosition != "Below", above => ChangeMeters(x => x.VuMeterPosition = above ? "Above" : "Below"));
        return root;
    }

    public static void ToggleMeters() => ChangeMeters(x => x.VuMeters = !x.VuMeters);

    /// <summary>Panel finish submenu: the VU meters' own metal, the other metals, and the light and dark woods.</summary>
    public static MenuItem FinishMenu()
    {
        var finish = PanelFinish.Find(App.Instance.Settings.Current.PanelFinish);
        var current = finish?.Key ?? PanelFinish.MatchKey;
        var root = Submenu("Panel finish", FinishIcon, finish?.Name ?? "Matches the meters");
        root.Items.Add(Choice("Match the VU meters", current == PanelFinish.MatchKey, () => SetFinish(PanelFinish.MatchKey)));
        AddGroup("Metal", f => f.Kind == FinishKind.Metal);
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
        root.Items.Add(Command("Pick a color…", PaletteIcon, () => TextColorWindow.Open(owner())));
        Section(root);
        root.Items.Add(Toggle("Keys use the text color too", RadioText.KeysMatch, () => RadioText.UseKeys(!RadioText.KeysMatch)));
        return root;
    }

    /// <summary>A choice with a dot of its color beside its name.</summary>
    private static MenuItem Swatch(string name, System.Windows.Media.Color color, bool chosen, Action action)
    {
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 12, Height = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = new System.Windows.Media.SolidColorBrush(color),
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

    /// <summary>Spectrum analyzer submenu: show or hide it, its look, its pattern and where it sits.</summary>
    public static MenuItem SpectrumMenu()
    {
        var s = App.Instance.Settings.Current;
        var root = Submenu("Spectrum analyzer", SpectrumIcon, OnOff(s.SpectrumAnalyzer));
        root.Items.Add(Toggle("Show spectrum analyzer", s.SpectrumAnalyzer, ToggleSpectrum, "S"));
        Section(root, "Look");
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
        Section(root, "Pattern");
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
        AddPosition(root, s.SpectrumPosition != "Below", above => ChangeMeters(x => x.SpectrumPosition = above ? "Above" : "Below"));
        return root;
    }

    public static void ToggleSpectrum() => ChangeMeters(x => x.SpectrumAnalyzer = !x.SpectrumAnalyzer);

    /// <summary>Equalizer submenu: show or hide the unit, switch it in or out, presets, and where it sits.</summary>
    public static MenuItem EqualizerMenu()
    {
        var app = App.Instance;
        var s = app.Settings.Current;
        var eq = app.Player.Equalizer;
        var names = PlayerService.GetEqualizerPresets();
        var root = Submenu("Equalizer", EqualizerIcon, OnOff(s.EqualizerUnit));
        root.Items.Add(Toggle("Show equalizer", s.EqualizerUnit, ToggleEqualizer, "E"));
        Section(root, "Sound");
        root.Items.Add(Toggle("Equalizer in", eq.On, () => eq.On = !eq.On));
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
        AddPosition(root, s.EqualizerPosition == "Above", above => ChangeMeters(x => x.EqualizerPosition = above ? "Above" : "Below"));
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
        AddPosition(root, s.WidgetMapPosition != "Below", above => ChangeMeters(x => x.WidgetMapPosition = above ? "Above" : "Below"));
        return root;
    }

    public static void ToggleMap() => ChangeMeters(x => x.WidgetMap = !x.WidgetMap);

    /// <summary>The "Position" group of a unit's submenu: above or below the radio.</summary>
    private static void AddPosition(MenuItem root, bool isAbove, Action<bool> set)
    {
        Section(root, "Position");
        root.Items.Add(Choice("Above the radio", isAbove, () => set(true)));
        root.Items.Add(Choice("Below the radio", !isAbove, () => set(false)));
    }

    public static void NextSpectrumLook() => ChangeMeters(x => x.SpectrumLook = Next(SpectrumDeck.Looks, SpectrumDeck.FindLook(x.SpectrumLook)));

    public static void NextSpectrumPattern() => ChangeMeters(x => x.SpectrumPattern = Next(SpectrumDeck.Patterns, SpectrumDeck.FindPattern(x.SpectrumPattern)));

    private static string Next(IReadOnlyList<SpectrumOption> options, SpectrumOption current)
    {
        int i = 0;
        while (i < options.Count && options[i] != current) i++;
        return options[(i + 1) % options.Count].Key;
    }

    public static void ToggleMeterMode() => ChangeMeters(x => x.VuMeterMode = x.VuMeterMode == "Tone" ? "Stereo" : "Tone");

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
    /// <summary>
    /// Shows or hides the VU meters, the spectrum analyzer, the equalizer and the world map, above or below the radio,
    /// without moving the radio on screen. The window's grid has ten rows: the title bar (app mode), map, meters,
    /// analyzer and equalizer above, the radio (row 5), then equalizer, analyzer, meters and map below.
    /// <paramref name="above"/> and <paramref name="below"/> are each unit's margins in those positions.
    /// </summary>
    public static void Apply(Window window, FrameworkElement radio, FrameworkElement meterHost, VuMeterDeck meters,
        FrameworkElement spectrumHost, SpectrumDeck spectrum, FrameworkElement equalizerHost, EqualizerDeck equalizer,
        FrameworkElement mapHost, MapDeck map, Thickness above, Thickness below)
    {
        var s = App.Instance.Settings.Current;
        bool track = window.IsLoaded && window.IsVisible;
        var before = track ? radio.TranslatePoint(new Point(), window) : default;

        Place(mapHost, s.WidgetMap, s.WidgetMapPosition == "Below", 1, 9, above, below);
        Place(meterHost, s.VuMeters, s.VuMeterPosition == "Below", 2, 8, above, below);
        Place(spectrumHost, s.SpectrumAnalyzer, s.SpectrumPosition == "Below", 3, 7, above, below);
        Place(equalizerHost, s.EqualizerUnit, s.EqualizerPosition != "Above", 4, 6, above, below);
        equalizer.PlateKey = s.VuMeterTheme;
        map.PlateKey = s.VuMeterTheme;
        WidgetMap.Sync(map);
        meters.ThemeKey = s.VuMeterTheme;
        meters.ToneMode = s.VuMeterMode == "Tone";
        spectrum.LookKey = s.SpectrumLook;
        spectrum.PatternKey = s.SpectrumPattern;
        if (!track) return;

        window.UpdateLayout();
        var after = radio.TranslatePoint(new Point(), window);
        if (Math.Abs(after.X - before.X) > 0.5) window.Left -= after.X - before.X;
        if (Math.Abs(after.Y - before.Y) > 0.5) window.Top -= after.Y - before.Y;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => WidgetPlacement.KeepOnScreen(window));
    }

    private static void Place(FrameworkElement unit, bool show, bool isBelow, int aboveRow, int belowRow, Thickness above, Thickness below)
    {
        unit.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(unit, isBelow ? belowRow : aboveRow);
        unit.Margin = isBelow ? below : above;
    }
}

/// <summary>Connects a radio's world map unit to the app: its stations, playing them, and the MINE / ALL keys.</summary>
internal static class WidgetMap
{
    private static bool ShowsAll => App.Instance.Settings.Current.WidgetMapSource != MapPageViewModel.LibrarySource;

    public static void Attach(MapDeck deck)
    {
        var app = App.Instance;
        MapActions.Attach(deck.Map, () => deck.Map.Stations);
        deck.ShowsAll = ShowsAll;
        EventHandler onChanged = (_, _) =>
        {
            if (deck.IsVisible) Refresh(deck);
        };
        deck.Loaded += (_, _) =>
        {
            app.StationMap.Changed -= onChanged;
            app.StationMap.Changed += onChanged;
        };
        deck.Unloaded += (_, _) => app.StationMap.Changed -= onChanged;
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
        if (deck.ShowsAll == ShowsAll) return;
        deck.ShowsAll = ShowsAll;
        if (deck.IsVisible) _ = LoadAsync(deck);
    }

    private static void Refresh(MapDeck deck) => deck.Map.Stations = App.Instance.StationMap.Build(deck.ShowsAll);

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
