using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InternetRadio.Controls;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>A vintage table-radio desktop widget that plays every station in the library.</summary>
public partial class RadioWidget : Window, IRadioWidget
{
    private static readonly Brush LampOn = MakeLamp(Color.FromRgb(0xFF, 0xB0, 0x60), Color.FromRgb(0xE0, 0x40, 0x10));
    private static readonly Brush LampOff = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x16, 0x0C)));
    private static readonly Brush RecOn = MakeLamp(Color.FromRgb(0xFF, 0x80, 0x80), Color.FromRgb(0xE0, 0x10, 0x10));
    private static readonly Brush RecOff = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x0C, 0x0C)));
    private static readonly Brush ScaleInkOn = Frozen(new SolidColorBrush(Color.FromRgb(0x5A, 0x34, 0x12)));
    private static readonly Brush ScaleInkOff = Frozen(new SolidColorBrush(Color.FromRgb(0x9C, 0x8A, 0x6C)));

    private readonly WidgetViewModel _vm;
    private readonly DispatcherTimer _eyeTimer;
    private readonly DispatcherTimer _saveTimer;
    private readonly ToolTip _dialTip = new();
    private readonly Random _rng = new();
    private bool _allowClose;
    private Backlight? _backlight;

    /// <summary>The grips that move the pieces up and down the stack.</summary>
    private PieceMover? _mover;
    private bool _positioned;
    private double _eyeOpen = 1, _eyeGlow = 0.2, _flicker;
    private double _phase;

    private FrameworkElement? _dragKnob;
    private double _lastAngle;
    private double _knobAccum;

    public RadioWidget(WidgetViewModel vm)
    {
        InitializeComponent();
        // The grips sit on each piece's left edge: the cabinet's rim, or the plate's border around a unit
        _mover = new PieceMover(this, Root, 4, ApplyLayoutSettings, null, (WidgetUnits.MapKey, MapHost), (WidgetUnits.MetersKey, MeterHost),
            (WidgetUnits.SpectrumKey, SpectrumHost), (WidgetUnits.EqualizerKey, EqualizerHost), (WidgetUnits.RadioKey, RadioPart));
        _vm = vm;
        _backlight = new Backlight(this, vm);
        RadioResize.Attach(this, Root, Scale, _backlight, ApplyLayoutSettings);
        RadioChrome.Attach(this, TitleBar, Scale, TitleStrip);
        DataContext = vm;

        Dial.ToolTip = _dialTip;
        Dial.PositionClicked += (_, f) => _vm.TuneTo(f);
        Dial.PositionHovered += (_, f) => _dialTip.Content = _vm.StationTooltip(f);
        Dial.SetValue(Controls.TuningDial.NeedlePositionProperty, _vm.NeedlePosition);

        _eyeTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(45) };
        _eyeTimer.Tick += (_, _) => AnimateEye();
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SavePosition();
        };

        vm.PropertyChanged += OnVmChanged;
        vm.Recorder.PropertyChanged += OnRecorderChanged;
        ApplyPresetRows();

        Meters.GainSource = () => _vm.Player.OutputGain;
        Meters.ModeClicked += (_, _) => WidgetMenu.ToggleMeterMode();
        Meters.BackdropChosen += (_, backdrop) => WidgetMenu.SetMeterBackdrop(backdrop);
        Meters.BackdropOpacityChosen += (_, opacity) => WidgetMenu.SetMeterBackdropOpacity(opacity);
        MeterUnit.ArrangementChosen += (_, arrangement) => WidgetMenu.SetMetersWithSpectrum(arrangement);
        Meters.StackClicked += (_, _) => WidgetMenu.ToggleStackedMeters();
        Meters.ColorChosen += (_, chosen) => WidgetMenu.SetVuColor(chosen.Part, Meters.ThemeKey, chosen.Spec);
        Meters.CustomColorRequested += (_, part) => ColorWheelWindow.OpenVuColor(this, Meters.ThemeKey, part);
        Meters.IsActive = vm.Player.IsActive;
        Meters.AlbumColor = vm.Art.Accent;
        Spectrum.GainSource = () => _vm.Player.OutputGain;
        Spectrum.LookClicked += (_, _) => WidgetMenu.NextSpectrumLook();
        Spectrum.PatternClicked += (_, _) => WidgetMenu.NextSpectrumPattern();
        WidgetUnits.AttachSpectrumGrab(this, Spectrum);
        WidgetUnits.AttachMetersGrab(this, MeterUnit);
        Spectrum.ColorsChosen += (_, spec) => WidgetMenu.SetSpectrumColors(Spectrum.LookKey, spec);
        Spectrum.CustomColorsRequested += (_, _) => ColorWheelWindow.OpenBarColors(this, Spectrum.LookKey);
        Spectrum.BackgroundChosen += (_, spec) => WidgetMenu.SetSpectrumBackground(Spectrum.LookKey, spec);
        Spectrum.CustomBackgroundRequested += (_, _) => ColorWheelWindow.OpenBackground(this, Spectrum.LookKey);
        Spectrum.IsActive = vm.Player.IsActive;
        Spectrum.AlbumColor = vm.Art.Accent;
        Equalizer.State = vm.Player.Equalizer;
        Equalizer.GainSource = () => _vm.Player.OutputGain;
        Equalizer.PresetClicked += (_, _) => _vm.Player.NextEqualizerPreset();
        Equalizer.IsActive = vm.Player.IsActive;
        WidgetMap.Attach(WorldMapDeck);
        vm.Art.PropertyChanged += OnArtChanged;

        ApplyLayoutSettings();
        ApplyFinish();
        PanelFinish.Changed += OnFinishChanged;
        TitleBar.SizeChanged += (_, _) => ApplyTitleBar();
        TitleBar.IsVisibleChanged += (_, _) => ApplyTitleBar();
        MouseEnter += (_, _) => ShowTitleKeys();
        MouseLeave += (_, _) => ShowTitleKeys();
        TitleKeys.IsKeyboardFocusWithinChanged += (_, _) => ShowTitleKeys();
        RadioText.Watch();
        RadioText.Changed += OnTextColorChanged;
        ApplyTextColor();
        UpdateOnState(animate: false);
        WxKey.Tag = _vm.IsWeatherOn ? "Down" : null;
        App.Instance.Alerts.Changed += OnAlertsChanged;
        _blink.Changed += lit => ShowBulb(App.Instance.Alerts.HasAlerts && lit, animate: true);
        UpdateWxLight();
        UpdateRecLamp();

        Loaded += (_, _) =>
        {
            PlaceWindow();
            UpdateMarquee();
            _eyeTimer.Start();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _eyeTimer.Start();
            else _eyeTimer.Stop();
        };
        LocationChanged += (_, _) =>
        {
            if (!_positioned) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        };
        KeyDown += OnKeyDown;
    }

    // ------------------------------------------------------------------ window management

    /// <summary>How far the feet show below each piece: the gap between stacked pieces, so each stands on the next.</summary>
    private const double FootDrop = 9;

    public void ApplyLayoutSettings()
    {
        var s = App.Instance.Settings.Current;
        double scale = RadioResize.Clamp(s.WidgetScale);
        Scale.ScaleX = scale;
        Scale.ScaleY = scale;
        Topmost = s.WidgetTopmost;
        ApplyWxKey(s.WidgetWxKey);
        MeterPlate.ThemeKey = s.VuMeterTheme;
        SpectrumPlate.ThemeKey = s.VuMeterTheme;
        EqualizerPlate.ThemeKey = s.VuMeterTheme;
        MapPlate.ThemeKey = s.VuMeterTheme;
        WidgetUnits.Apply(this, RadioPart, MeterHost, MeterUnit, Meters, SpectrumHost, SpectrumSlot, Spectrum, EqualizerHost, Equalizer, MapHost, WorldMapDeck,
            above: new Thickness(0, 0, 0, FootDrop), below: new Thickness(0, FootDrop, 0, 0));
        // The lowest piece stands on its feet too: they hang below it, so leave room for them in the layout or the
        // scaled window cuts them off
        var pieces = new FrameworkElement[] { MapHost, MeterHost, SpectrumHost, EqualizerHost, RadioPart };
        var lowest = pieces.Where(p => p.Visibility == Visibility.Visible).MaxBy(Grid.GetRow);
        RadioPart.Margin = new Thickness();
        if (lowest != null) lowest.Margin = new Thickness(0, lowest.Margin.Top, 0, FootDrop);
        ApplyTitleBar();
        _mover?.Sync();
        _backlight?.Refresh();
    }

    private void PlaceWindow()
    {
        WidgetPlacement.Place(this, 640, 370);
        WidgetPlacement.ReturnRadioToSpot(this);
        WidgetPlacement.FitFirstShow(this, Root);
        _positioned = true;
    }

    private void SavePosition() => WidgetPlacement.Save(this);

    public FrameworkElement RadioBody => RadioPart;

    public void CloseFromApp()
    {
        _allowClose = true;
        Close();
    }

    // The title bar (app mode)
    private void TitleLibrary_Click(object sender, RoutedEventArgs e) => App.Instance.ShowMainWindow();

    private void TitleMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void TitleClose_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // Alt+F4, the title bar's close key or the taskbar: treat like the hide button (in app mode the app keeps
            // playing in the notification area, or exits, as Settings says).
            e.Cancel = true;
            Dispatcher.InvokeAsync(() => App.Instance.HideWidget());
            return;
        }
        if (_positioned) SavePosition();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _eyeTimer.Stop();
        _vm.PropertyChanged -= OnVmChanged;
        _vm.Recorder.PropertyChanged -= OnRecorderChanged;
        _vm.Art.PropertyChanged -= OnArtChanged;
        PanelFinish.Changed -= OnFinishChanged;
        RadioText.Changed -= OnTextColorChanged;
        App.Instance.Alerts.Changed -= OnAlertsChanged;
        _blink.Blink(false);
        base.OnClosed(e);
    }

    // ------------------------------------------------------------------ text color

    private static readonly Color OwnKeyText = Color.FromRgb(0x4A, 0x2E, 0x14);

    private void OnTextColorChanged(object? sender, EventArgs e) => ApplyTextColor();

    /// <summary>
    /// The station and song on the dial take the chosen color (see <see cref="ApplyDialText"/>). When the keys take it
    /// too, the cream piano keys get a deeper shade of it.
    /// </summary>
    private void ApplyTextColor()
    {
        ApplyDialText();
        var keys = RadioText.KeyInk;
        Resources["KeyText"] = Frozen(new SolidColorBrush(keys is { } onCream ? RadioText.OnCream(onCream) : OwnKeyText));
    }

    // The dial's own ink: dark brown on the lit glass, pale on the dark glass; and the glass's own colors to soften it
    private static readonly Color DialInkOn = Color.FromRgb(0x4A, 0x2A, 0x0E), DialNameOff = Color.FromRgb(0xB8, 0xA2, 0x7E),
        DialGlassOn = Color.FromRgb(0xF7, 0xCF, 0x80), DialGlassOff = Color.FromRgb(0x2A, 0x22, 0x1A);

    /// <summary>
    /// The station and song printed on the dial, under its scales: in the dial's ink (dark while it's lit, pale while
    /// it's dark), or in the chosen text color, a deeper shade of it while the dial is lit so it stays readable. The
    /// song line is a little softer than the station.
    /// </summary>
    private void ApplyDialText()
    {
        bool on = _vm.IsOn;
        var name = RadioText.Text is { } chosen
            ? on ? RadioText.OnCream(chosen) : RadioText.Mix(chosen, DialGlassOff, 0.2)
            : on ? DialInkOn : DialNameOff;
        var glass = on ? DialGlassOn : DialGlassOff;
        NameText.Foreground = Frozen(new SolidColorBrush(name));
        LineText.Foreground = Frozen(new SolidColorBrush(RadioText.Mix(name, glass, 0.22)));
        DialRule.Background = Frozen(new SolidColorBrush(RadioText.WithAlpha(RadioText.Mix(name, glass, 0.35), 0x90)));
    }

    // ------------------------------------------------------------------ panel finish

    private Brush? _ownWood, _ownRim;
    private static readonly Brush OwnLabel = Frozen(new SolidColorBrush(Color.FromRgb(0xF0, 0xDC, 0xB0)));

    private void OnFinishChanged(object? sender, EventArgs e) => ApplyFinish();

    /// <summary>
    /// The cabinet takes the chosen panel finish, like the units on it, and its VOLUME and TUNING labels take the
    /// finish's ink so they stay readable. With no finish chosen (the panel matching the VU meters), or the cabinet's
    /// own wood, it keeps its walnut.
    /// </summary>
    private void ApplyFinish()
    {
        _ownWood ??= Cabinet.Background;
        _ownRim ??= Cabinet.BorderBrush;
        var finish = PanelFinish.Current;
        bool own = finish == null || finish.Key == PanelFinish.CabinetKey;
        CabinetPlate.Visibility = own ? Visibility.Collapsed : Visibility.Visible;
        CabinetWood.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        // Transparent rather than none, so the cabinet still takes clicks to drag the radio and open its menu
        Cabinet.Background = own ? _ownWood : Brushes.Transparent;
        Cabinet.BorderBrush = own ? _ownRim : Brushes.Transparent;
        var label = own ? OwnLabel : Frozen(new SolidColorBrush(finish!.Label));
        VolumeLabel.Foreground = label;
        TuningLabel.Foreground = label;
        ApplyTitleBar();
    }

    // ------------------------------------------------------------------ title bar

    /// <summary>How round the pieces' corners are, and the cabinet's.</summary>
    private const double PieceRound = VuMeterDeck.WindowRadius, CabinetRound = 34;

    /// <summary>The height of the title bar's keys, the tallest thing on it, on screen.</summary>
    private const double TitleContentHeight = 19;

    /// <summary>
    /// The title bar's keys show only while the pointer is over the radio (or one of them has the keyboard's focus), so
    /// the vintage radio looks like a radio the rest of the time. They fade in and out.
    /// </summary>
    private void ShowTitleKeys()
    {
        bool show = IsMouseOver || TitleKeys.IsKeyboardFocusWithin;
        TitleKeys.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 140 : 260)));
    }

    /// <summary>How far the title bar's lower edge lies over the top of the piece under it.</summary>
    private const double TitleOverlap = 8;

    /// <summary>The pieces' height on the radio: their plates are 640 by 330, shown 600 wide.</summary>
    private const double PieceHeight = 330 * 600 / 640.0;

    /// <summary>The cabinet's height, before it grows for a second row of preset buttons or up under the title bar.</summary>
    private const double CabinetHeight = 330;

    private static readonly Brush TitleGold = Frozen(new SolidColorBrush(Color.FromRgb(0xEB, 0xD4, 0x9C)));

    /// <summary>The room the cabinet grows at the bottom for the second row of preset buttons.</summary>
    private double _rowRoom;

    /// <summary>
    /// The title bar is the top of the topmost piece, so the two make one outline. On the radio's cabinet, the cabinet
    /// itself reaches up under the bar, its wood or finish, rim, round corners and shadow all its own, and the bar's
    /// name and keys lie on it. On a piece, the bar has a plate of its own: that piece's finish, shaded as the top of
    /// its plate, with corners as round as its, and a shadow like its. The name takes the ink of what's under it on a
    /// light finish, and stays gold on a dark one.
    /// </summary>
    private void ApplyTitleBar()
    {
        var pieces = new FrameworkElement[] { MapHost, MeterHost, SpectrumHost, EqualizerHost, RadioPart };
        bool shown = TitleBar.Visibility == Visibility.Visible;
        var top = shown ? pieces.Where(p => p.Visibility == Visibility.Visible).MinBy(Grid.GetRow) : null;
        bool onCabinet = top == RadioPart;
        double barHeight = TitleBar.ActualHeight > 1 ? TitleBar.ActualHeight : 32 / Math.Max(0.1, Scale.ScaleY);

        double rise = onCabinet ? Math.Max(0, barHeight - TitleOverlap) : 0;
        var up = new Thickness(0, -rise, 0, 0);
        foreach (var part in new FrameworkElement[] { CabinetShadow, CabinetPlate, Cabinet })
        {
            part.Height = CabinetHeight + _rowRoom + rise;
            part.Margin = up;
        }
        CabinetFace.Margin = new Thickness(22, 20 + rise, 22, 20);

        var own = shown && !onCabinet ? Visibility.Visible : Visibility.Collapsed;
        TitlePlate.Visibility = TitleShadow.Visibility = own;
        double round = Math.Min(PieceRound, barHeight);
        TitlePlate.ThemeKey = App.Instance.Settings.Current.VuMeterTheme;
        TitlePlate.CornerRadius = round;
        TitlePlate.Below = PieceHeight - TitleOverlap;
        TitleShadow.CornerRadius = new CornerRadius(round, round, 0, 0);

        // The name and the keys keep clear of the corners: on the cabinet's round ones they go in from the sides
        double corner = onCabinet ? CabinetRound : round, scale = Math.Max(0.1, Scale.ScaleY);
        double contentTop = Math.Max(0, (barHeight - TitleContentHeight / scale) / 2);
        double inset = contentTop < corner ? (corner - Math.Sqrt(corner * corner - Math.Pow(corner - contentTop, 2))) * scale : 0;
        TitleContent.Margin = new Thickness(Math.Max(12, inset + 10), 0, Math.Max(7, inset + 8), 0);

        var finish = PanelFinish.Current;
        var plate = !onCabinet ? VuMeterDeck.PlateFor(VuTheme.Find(TitlePlate.ThemeKey).Plate)
            : finish == null || finish.Key == PanelFinish.CabinetKey ? null : finish.Plate;
        TitleText.Foreground = plate is { Light: true } ? Frozen(new SolidColorBrush(plate.Label)) : TitleGold;
    }

    // ------------------------------------------------------------------ view-model sync

    /// <summary>
    /// The second row of preset buttons goes under the first, in room the cabinet grows at the bottom for it: the first
    /// row stays under the piano keys, level with the knobs' names.
    /// </summary>
    private void ApplyPresetRows()
    {
        const double rowRoom = 18; // a button and the gap above it
        bool two = _vm.SecondPresetRow;
        _rowRoom = two ? rowRoom : 0;
        ControlsGrid.Margin = new Thickness(0, 8, 0, two ? rowRoom : 0);
        PresetRow.Margin = new Thickness(0, 0, 0, two ? 4 - rowRoom : 4);
        ApplyTitleBar();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(WidgetViewModel.SecondPresetRow):
                ApplyPresetRows();
                break;
            case nameof(WidgetViewModel.NeedlePosition):
                var anim = new DoubleAnimation(_vm.NeedlePosition, TimeSpan.FromMilliseconds(_vm.IsTuning ? 180 : 420))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                Dial.BeginAnimation(Controls.TuningDial.NeedlePositionProperty, anim);
                break;
            case nameof(WidgetViewModel.IsOn):
                UpdateOnState(animate: true);
                Meters.IsActive = _vm.Player.IsActive;
                Spectrum.IsActive = _vm.Player.IsActive;
                Equalizer.IsActive = _vm.Player.IsActive;
                break;
            case nameof(WidgetViewModel.DisplayLine):
                UpdateMarquee();
                break;
            case nameof(WidgetViewModel.IsWeatherOn):
                WxKey.Tag = _vm.IsWeatherOn ? "Down" : null;
                break;
        }
    }

    // ------------------------------------------------------------------ WX key and its alert bulb

    private readonly AlertBlinker _blink = new();

    /// <summary>The bulb's glass with no alert: a dark red jewel.</summary>
    private static readonly Color BulbOffColor = Color.FromRgb(0xC8, 0x2A, 0x18);

    private void OnAlertsChanged(object? sender, EventArgs e) => UpdateWxLight();

    /// <summary>
    /// Shows or hides the WX key. With it there, the keys slim down a little so all seven fit between the knobs; without
    /// it, the alert bulb moves over to sit above BAND.
    /// </summary>
    private void ApplyWxKey(bool show)
    {
        WxHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        var margin = new Thickness(show ? 1 : 1.5, 0, show ? 1 : 1.5, 0);
        foreach (var key in KeyRow.Children.OfType<Button>().Append(WxKey).Append(BandKey).Append(LikeKey))
        {
            key.Width = show ? 25 : 28;
            key.Margin = margin;
        }
        VolumeColumn.Width = TuningColumn.Width = new GridLength(show ? 76 : 82);
        var home = show ? WxHost : BandHost;
        if (AlertBulb.Parent is Panel from && from != home)
        {
            from.Children.Remove(AlertBulb);
            home.Children.Add(AlertBulb);
        }
    }

    /// <summary>
    /// The pilot bulb above the WX key (or BAND, with the WX key hidden), always there: lit in the alert's color while
    /// there's a weather alert, blinking until it's been seen, and a dark red jewel otherwise.
    /// </summary>
    private void UpdateWxLight()
    {
        var alerts = App.Instance.Alerts;
        var color = alerts.Top?.Color ?? BulbOffColor;
        BulbGlass.Fill = BulbBrush(0.4, 0.35, (RadioText.Mix(color, Colors.Black, 0.45), 0), (RadioText.Mix(color, Colors.Black, 0.7), 0.6),
            (RadioText.Mix(color, Colors.Black, 0.85), 1));
        BulbLit.Fill = BulbBrush(0.45, 0.4, (RadioText.Mix(color, Colors.White, 0.85), 0), (RadioText.Mix(color, Colors.White, 0.3), 0.35),
            (color, 0.75), (RadioText.Mix(color, Colors.Black, 0.3), 1));
        BulbGlow.Fill = BulbBrush(0.5, 0.5, (RadioText.WithAlpha(color, 0xB0), 0), (RadioText.WithAlpha(color, 0x48), 0.4),
            (RadioText.WithAlpha(color, 0), 1));
        _blink.Blink(alerts.HasUnseen);
        ShowBulb(alerts.HasAlerts && _blink.IsLit, animate: false);
        WxKey.ToolTip = WidgetMenu.WxToolTip();
    }

    /// <summary>Lights the bulb or puts it out: its filament glows up quickly and fades a little slower.</summary>
    private void ShowBulb(bool lit, bool animate)
    {
        double to = lit ? 1 : 0;
        foreach (UIElement part in new UIElement[] { BulbLit, BulbGlow })
        {
            if (animate) part.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(lit ? 80 : 160)));
            else
            {
                part.BeginAnimation(OpacityProperty, null);
                part.Opacity = to;
            }
        }
    }

    private static Brush BulbBrush(double originX, double originY, params (Color Color, double Offset)[] stops)
    {
        var brush = new RadialGradientBrush { GradientOrigin = new Point(originX, originY), Center = new Point(originX, originY), RadiusX = 0.6, RadiusY = 0.6 };
        if (originX == 0.5) brush.RadiusX = brush.RadiusY = 0.5;
        foreach (var (color, offset) in stops) brush.GradientStops.Add(new GradientStop(color, offset));
        brush.Freeze();
        return brush;
    }

    private void OnArtChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Services.AlbumArtService.Accent)) return;
        Meters.AlbumColor = _vm.Art.Accent;
        Spectrum.AlbumColor = _vm.Art.Accent;
    }

    private void UpdateOnState(bool animate)
    {
        bool on = _vm.IsOn;
        double target = on ? 1 : 0;
        if (animate) DialGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(on ? 700 : 400)));
        else DialGlow.Opacity = target;
        OnLamp.Fill = on ? LampOn : LampOff;
        PowerKey.Tag = _vm.Player.IsActive ? "Down" : null;
        BandText.Foreground = on ? ScaleInkOn : ScaleInkOff;
        PositionTextBlock.Foreground = on ? ScaleInkOn : ScaleInkOff;
        ApplyDialText();
    }

    private void OnRecorderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StreamRecorder.IsRecording)) UpdateRecLamp();
    }

    private void UpdateRecLamp()
    {
        bool rec = _vm.Recorder.IsRecording;
        RecLamp.Fill = rec ? RecOn : RecOff;
        RecLamp.BeginAnimation(OpacityProperty, rec
            ? new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);
        if (!rec) RecLamp.Opacity = 1;
    }

    /// <summary>The magic eye flickers with "signal" while playing and sweeps while tuning or buffering.</summary>
    private void AnimateEye()
    {
        _phase += 0.045;
        var player = _vm.Player;
        double target;
        if (_vm.IsTuning) target = 0.55 + 0.4 * Math.Sin(_phase * 9);
        else if (player.State == PlaybackState.Playing)
        {
            _flicker += (_rng.NextDouble() - 0.5) * 0.08;
            _flicker = Math.Clamp(_flicker * 0.9, -0.06, 0.12);
            target = 0.1 + _flicker;
        }
        else if (player.IsBusy) target = 0.55 + 0.3 * Math.Sin(_phase * 4);
        else target = 1;

        double glowTarget = _vm.IsOn ? 1 : 0.18;
        _eyeOpen += (target - _eyeOpen) * 0.25;
        _eyeGlow += (glowTarget - _eyeGlow) * 0.08;
        if (Math.Abs(Eye.Openness - _eyeOpen) > 0.002) Eye.Openness = _eyeOpen;
        if (Math.Abs(Eye.Glow - _eyeGlow) > 0.002) Eye.Glow = _eyeGlow;
    }

    private void MarqueeHost_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateMarquee();

    /// <summary>
    /// The song line on the dial: centered under the station when it fits, otherwise scrolling back and forth.
    /// </summary>
    private void UpdateMarquee()
    {
        LineText.BeginAnimation(Canvas.LeftProperty, null);
        Canvas.SetLeft(LineText, 0);
        LineText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double overflow = LineText.DesiredSize.Width - MarqueeHost.ActualWidth;
        if (overflow <= 2 || MarqueeHost.ActualWidth <= 0)
        {
            Canvas.SetLeft(LineText, Math.Max(0, -overflow / 2));
            return;
        }

        double scroll = overflow / 30.0;
        var frames = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.5))));
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.5 + scroll))));
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.5 + scroll))));
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.5 + scroll + overflow / 120.0))));
        LineText.BeginAnimation(Canvas.LeftProperty, frames);
    }

    // ------------------------------------------------------------------ input

    private void Cabinet_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    private void Display_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            App.Instance.ShowMainWindow();
            e.Handled = true;
        }
    }

    private void Dial_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        _vm.Step(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void Knob_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        int dir = e.Delta > 0 ? 1 : -1;
        if (ReferenceEquals(sender, VolumeKnob)) _vm.ChangeVolume(3 * dir);
        else _vm.Step(dir);
        e.Handled = true;
    }

    private static double AngleAt(FrameworkElement el, Point p) =>
        Math.Atan2(p.Y - el.ActualHeight / 2, p.X - el.ActualWidth / 2) * 180 / Math.PI;

    private void Knob_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragKnob = (FrameworkElement)sender;
        _lastAngle = AngleAt(_dragKnob, e.GetPosition(_dragKnob));
        _knobAccum = 0;
        _dragKnob.LostMouseCapture -= Knob_LostMouseCapture;
        _dragKnob.LostMouseCapture += Knob_LostMouseCapture;
        _dragKnob.CaptureMouse();
        e.Handled = true;
    }

    private void Knob_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, _dragKnob)) _dragKnob = null;
    }

    private void Knob_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragKnob == null || !ReferenceEquals(sender, _dragKnob) || e.LeftButton != MouseButtonState.Pressed) return;
        double angle = AngleAt(_dragKnob, e.GetPosition(_dragKnob));
        double delta = angle - _lastAngle;
        if (delta > 180) delta -= 360;
        if (delta < -180) delta += 360;
        _lastAngle = angle;
        _knobAccum += delta;

        if (ReferenceEquals(_dragKnob, VolumeKnob))
        {
            int steps = (int)(_knobAccum / 2.7);
            if (steps != 0)
            {
                _vm.ChangeVolume(steps);
                _knobAccum -= steps * 2.7;
            }
        }
        else
        {
            _vm.TurnTuningKnob(delta);
            while (_knobAccum >= 30) { _vm.Step(1, spinKnob: false); _knobAccum -= 30; }
            while (_knobAccum <= -30) { _vm.Step(-1, spinKnob: false); _knobAccum += 30; }
        }
    }

    private void Knob_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragKnob?.ReleaseMouseCapture();
        _dragKnob = null;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space: _vm.Power(); break;
            case Key.Right: _vm.Step(1); break;
            case Key.Left: _vm.Step(-1); break;
            case Key.Up: _vm.ChangeVolume(5); break;
            case Key.Down: _vm.ChangeVolume(-5); break;
            case Key.B: _vm.NextBand(); break;
            case Key.X: _vm.ToggleWeather(); break;
            case Key.F: _vm.ToggleFavorite(); break;
            case Key.H: _vm.ToggleLike(); break;
            case Key.M: WidgetMenu.ToggleMeters(); break;
            case Key.S: WidgetMenu.ToggleSpectrum(); break;
            case Key.E: WidgetMenu.ToggleEqualizer(); break;
            case Key.W: WidgetMenu.ToggleMap(); break;
            case Key.L: Backlight.Toggle(); break;
            case Key.T when Meters.IsVisible: WidgetMenu.ToggleMeterMode(); break;
            case Key.A when Spectrum.IsVisible: WidgetMenu.NextSpectrumLook(); break;
            case Key.P when Spectrum.IsVisible: WidgetMenu.NextSpectrumPattern(); break;
            case Key.I when Equalizer.IsVisible: Equalizer.ToggleIn(); break;
            case Key.Q when Equalizer.IsVisible: Equalizer.NextPreset(); break;
            // The preset buttons
            case >= Key.D1 and <= Key.D6: _vm.PressPresetKey(e.Key - Key.D1 + 1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); break;
            case >= Key.NumPad1 and <= Key.NumPad6: _vm.PressPresetKey(e.Key - Key.NumPad1 + 1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Band_Click(object sender, RoutedEventArgs e) => _vm.NextBand();
    private void Wx_Click(object sender, RoutedEventArgs e) => _vm.ToggleWeather();
    private void Prev_Click(object sender, RoutedEventArgs e) => _vm.Step(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => _vm.Step(1);
    private void Power_Click(object sender, RoutedEventArgs e) => _vm.Power();
    private void Fav_Click(object sender, RoutedEventArgs e) => _vm.ToggleFavorite();
    private void Like_Click(object sender, RoutedEventArgs e) => _vm.ToggleLike();

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PresetKey key) _vm.PressPreset(key.Number);
    }
    /// <summary>The menu button in the corner: keeping the radio on top, the units on it, the library and hiding it.</summary>
    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MenuButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        WidgetMenu.PopulateCorner(menu, ApplyLayoutSettings);
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------------ right-click menu

    private void Menu_Opening(object sender, ContextMenuEventArgs e)
    {
        var host = (FrameworkElement)sender;
        var menu = host.ContextMenu ?? new ContextMenu();
        host.ContextMenu = menu;
        WidgetMenu.Populate(menu, _vm, ApplyLayoutSettings, modern: false);
    }

    // ------------------------------------------------------------------ helpers

    private static Brush Frozen(Brush b)
    {
        b.Freeze();
        return b;
    }

    private static Brush MakeLamp(Color center, Color edge) =>
        Frozen(new RadialGradientBrush(center, edge) { GradientOrigin = new Point(0.4, 0.35) });
}
