using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InternetRadio.Controls;
using InternetRadio.Services;
using InternetRadio.Services.Visualizer;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>
/// The modern radio: a brushed-metal panel with a square screen that shows the song's album art (or the projectM
/// visualizer), the song details, a tuning bar and the transport controls. The VU meters, when shown, sit on the
/// same panel; the panel's metal follows the meters' look, and the play button and tuner follow the cover's color.
/// </summary>
public partial class ModernRadio : Window, IRadioWidget
{
    /// <summary>
    /// The album color, for the styles in the window's resources (the PLAY key's lit symbol). WPF freezes a brush that a
    /// style or template looks up with DynamicResource, and a frozen brush can't fade to the next color, so they bind to
    /// this instead. Everything else uses the "Accent" resource; both hold the same brush.
    /// </summary>
    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(ModernRadio));

    public Brush AccentBrush
    {
        get => (Brush)GetValue(AccentBrushProperty);
        private set => SetValue(AccentBrushProperty, value);
    }

    private readonly WidgetViewModel _vm;
    private readonly AlbumArtService _art;
    private readonly VisualizerService _vis;
    private SolidColorBrush _accent = new(AlbumArtService.DefaultAccent);
    private readonly DispatcherTimer _saveTimer;
    private readonly ToolTip _tunerTip = new();
    private bool _allowClose;
    private bool _positioned;
    private bool _syncingMode;
    private Backlight? _backlight;

    /// <summary>The grips that move the pieces up and down the stack.</summary>
    private PieceMover? _mover;

    public ModernRadio(WidgetViewModel vm)
    {
        InitializeComponent();
        // The grips sit in the metal's margin, left of each piece. The units sit on the radio's one plate, so a lifted
        // one rides on a card of the same metal.
        _mover = new PieceMover(this, Body, 4, ApplyLayoutSettings,
            () => new BrushedPlate { ThemeKey = App.Instance.Settings.Current.VuMeterTheme }, (WidgetUnits.MapKey, WorldMapDeck), (WidgetUnits.MetersKey, MeterUnit),
            (WidgetUnits.SpectrumKey, SpectrumUnit), (WidgetUnits.EqualizerKey, Equalizer), (WidgetUnits.RadioKey, RadioPart));
        _vm = vm;
        _backlight = new Backlight(this, vm);
        RadioResize.Attach(this, Root, Scale, _backlight, ApplyLayoutSettings);
        RadioChrome.Attach(this, TitleBar, Scale, TitleStrip);
        Back.Light = _backlight;
        _art = vm.Art;
        _vis = vm.Visualizer;
        DataContext = vm;
        Resources["Accent"] = _accent;
        AccentBrush = _accent;

        Tuner.ToolTip = _tunerTip;
        Tuner.Position = vm.NeedlePosition;
        Tuner.PositionClicked += (_, f) => _vm.TuneTo(f);
        Tuner.PositionHovered += (_, f) => _tunerTip.Content = _vm.StationTooltip(f);
        // The picture's corners stay rounded as it grows across the screen
        Picture.SizeChanged += (_, _) => UpdatePictureClip();
        // The screen's own corners are rounded, whatever its height
        LedScreen.SizeChanged += (_, e) => LedScreen.Clip = new RectangleGeometry(new Rect(e.NewSize), 5, 5);
        SizeScreen();
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(TitleText, (_, _) => FitTitle());
        TitleText.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) FitTitle();
        };
        // The grooves in the plate follow the units as they're shown, hidden or moved (cheap when nothing moved)
        Body.LayoutUpdated += (_, _) => UpdateSeams();

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            WidgetPlacement.Save(this);
        };

        vm.PropertyChanged += OnVmChanged;
        _art.PropertyChanged += OnArtChanged;
        _vis.PropertyChanged += OnVisualizerChanged;
        vm.Player.PropertyChanged += OnPlayerChanged;

        Meters.GainSource = () => _vm.Player.OutputGain;
        Meters.ModeClicked += (_, _) => WidgetMenu.ToggleMeterMode();
        Meters.BackdropChosen += (_, backdrop) => WidgetMenu.SetMeterBackdrop(backdrop);
        Meters.BackdropOpacityChosen += (_, opacity) => WidgetMenu.SetMeterBackdropOpacity(opacity);
        MeterUnit.ArrangementChosen += (_, arrangement) => WidgetMenu.SetMetersWithSpectrum(arrangement);
        Meters.StackClicked += (_, _) => WidgetMenu.ToggleStackedMeters();
        Meters.ColorChosen += (_, chosen) => WidgetMenu.SetVuColor(chosen.Part, Meters.ThemeKey, chosen.Spec);
        Meters.CustomColorRequested += (_, part) => ColorWheelWindow.OpenVuColor(this, Meters.ThemeKey, part);
        Meters.IsActive = vm.Player.IsActive;
        Meters.AlbumColor = _art.Accent;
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
        Spectrum.AlbumColor = _art.Accent;
        Equalizer.State = vm.Player.Equalizer;
        Equalizer.GainSource = () => _vm.Player.OutputGain;
        Equalizer.PresetClicked += (_, _) => _vm.Player.NextEqualizerPreset();
        Equalizer.IsActive = vm.Player.IsActive;
        WidgetMap.Attach(WorldMapDeck);

        ApplyLayoutSettings();
        RadioText.Watch();
        RadioText.Changed += OnTextColorChanged;
        ApplyTextColor();
        App.Instance.Alerts.Changed += OnAlertsChanged;
        _blink.Changed += lit => WxLight.Opacity = lit ? 1 : 0.18;
        UpdateWxLight();
        ShowArt(_art.Art, animate: false);
        SetAccent(_art.Accent, animate: false);
        UpdateLogo();
        UpdateLive();

        Loaded += (_, _) =>
        {
            WidgetPlacement.Place(this, 676, 330);
            WidgetPlacement.ReturnRadioToSpot(this);
            WidgetPlacement.FitFirstShow(this, Root);
            _positioned = true;
        };
        LocationChanged += (_, _) =>
        {
            if (!_positioned) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        };
        KeyDown += OnKeyDown;

        Back.PowerCut += (_, _) => CutPower();
        Back.Finished += (_, _) => TurnAround(toBack: false);
        Back.MouseLeftButtonDown += Back_MouseLeftButtonDown;
        Back.ContextMenu = new ContextMenu();
        Back.ContextMenu.Items.Add(WidgetMenu.Command("Turn the radio back around", "\uE7AD", TurnFrontAgain, "Esc"));
        // Hidden while turned around, it comes back facing you
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && (_turned || _turning)) FaceFrontNow();
        };
    }

    // ------------------------------------------------------------------ window management

    public void ApplyLayoutSettings()
    {
        var s = App.Instance.Settings.Current;
        double scale = RadioResize.Clamp(s.WidgetScale);
        Scale.ScaleX = scale;
        Scale.ScaleY = scale;
        Topmost = s.WidgetTopmost;
        ApplyPlate();
        WidgetUnits.Apply(this, RadioPart, MeterUnit, MeterUnit, Meters, SpectrumUnit, SpectrumUnit, Spectrum, Equalizer, Equalizer, WorldMapDeck, WorldMapDeck,
            above: new Thickness(20, 20, 20, 0), below: new Thickness(20, 0, 20, 20), arrange: ArrangeFeet);
        UpdateScreenMode();
        WxButton.Visibility = s.WidgetWxKey ? Visibility.Visible : Visibility.Collapsed;
        _mover?.Sync();
        _backlight?.Refresh();
    }

    /// <summary>
    /// The panel takes the meters' metal. The radio itself is an LCD screen set into it, always dark, so its text and
    /// controls stay light on every metal.
    /// </summary>
    private void ApplyPlate()
    {
        Plate.ThemeKey = App.Instance.Settings.Current.VuMeterTheme;
        Plate.Grooves = App.Instance.Settings.Current.WidgetGrooves;
        Tuner.Ink = Colors.White;
    }

    /// <summary>The shadow each piece casts when the units stand on feet: the vintage radio's pieces' own.</summary>
    private static readonly System.Windows.Media.Effects.DropShadowEffect PieceShadow = Frozen(
        new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 6, Direction = 270, Opacity = 0.55 });

    /// <summary>
    /// With feet on, each unit is a piece of its own that stands on feet on the piece below, as the vintage radio's
    /// are: metal all around each unit, a gap between pieces as deep as the feet are tall, room below the lowest piece
    /// for its feet, and each piece casting the vintage pieces' soft shadow. The title bar stays on the top piece.
    /// Off, the units share one panel and its one shadow.
    /// </summary>
    private void ArrangeFeet()
    {
        bool feet = App.Instance.Settings.Current.WidgetFeet;
        Plate.Feet = feet;
        BodyShadow.Visibility = feet ? Visibility.Collapsed : Visibility.Visible;
        Plate.Effect = feet ? PieceShadow : null;
        RadioPart.Margin = new Thickness(20);
        if (!feet) return;
        const double rim = BrushedPlate.PieceRim, drop = BrushedPlate.FootDrop;
        var units = new FrameworkElement[] { WorldMapDeck, MeterUnit, SpectrumUnit, Equalizer, RadioPart }
            .Where(u => u.Visibility == Visibility.Visible).OrderBy(Grid.GetRow).ToList();
        for (int i = 0; i < units.Count; i++)
            units[i].Margin = new Thickness(20, i == 0 ? rim : 2 * rim + drop, 20, i == units.Count - 1 ? rim + drop : 0);
    }

    /// <summary>
    /// Tells the plate where each unit sits, so it can stamp the grooves between them: where it's laid out, so a unit
    /// lifted off the plate to be moved leaves its grooves where it was.
    /// </summary>
    private void UpdateSeams()
    {
        var units = new List<Rect>();
        var plate = VisualTreeHelper.GetOffset(Plate);
        foreach (var unit in new FrameworkElement[] { TitleBar, WorldMapDeck, MeterUnit, SpectrumUnit, Equalizer, RadioPart })
        {
            if (unit.Visibility != Visibility.Visible || unit.ActualHeight < 1) continue;
            var at = VisualTreeHelper.GetOffset(unit) - plate;
            units.Add(new Rect(new Point(at.X, at.Y), new Size(unit.ActualWidth, unit.ActualHeight)));
        }
        Plate.Units = units;
    }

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
            // Alt+F4, the title bar's close key or the taskbar: the radio hides (in app mode the app keeps playing in
            // the notification area, or exits, as Settings says)
            e.Cancel = true;
            Dispatcher.InvokeAsync(() => App.Instance.HideWidget());
            return;
        }
        if (_positioned) WidgetPlacement.Save(this);
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _saveTimer.Stop();
        _vm.PropertyChanged -= OnVmChanged;
        _art.PropertyChanged -= OnArtChanged;
        _vis.PropertyChanged -= OnVisualizerChanged;
        _vm.Player.PropertyChanged -= OnPlayerChanged;
        RadioText.Changed -= OnTextColorChanged;
        App.Instance.Alerts.Changed -= OnAlertsChanged;
        _blink.Blink(false);
        base.OnClosed(e);
    }

    // ------------------------------------------------------------------ text color

    private void OnTextColorChanged(object? sender, EventArgs e) => ApplyTextColor();

    /// <summary>
    /// The screen's text takes the chosen color (white is the radio's own), in its three strengths. The symbols on the
    /// keys, and the round buttons over the visualizer beside the album art, take it too when that's chosen. The
    /// controls that show over the album art stay light, on the picture.
    /// </summary>
    private void ApplyTextColor()
    {
        var text = RadioText.Shown(vintage: false);
        Resources["Ink"] = Ink(text, 0xF2);
        Resources["InkSoft"] = Ink(text, 0xC8);
        Resources["InkDim"] = Ink(text, 0x85);
        var keys = RadioText.KeyInk;
        Resources["KeyInk"] = Ink(keys ?? VuMeterDeck.OwnKeyInk, 0xFF);
        Resources["GlassInk"] = Ink(keys ?? Colors.White, 0xF2);
    }

    private static SolidColorBrush Ink(Color color, byte alpha)
    {
        var brush = new SolidColorBrush(RadioText.WithAlpha(color, alpha));
        brush.Freeze();
        return brush;
    }

    // ------------------------------------------------------------------ screen: album art or visualizer

    /// <summary>The screen's height with one row of preset buttons; a second row makes it a row taller.</summary>
    private const double ScreenHeight = 212, PresetRowHeight = 19;

    /// <summary>The picture's size beside the controls: square, the screen's height.</summary>
    private double PictureSize => ScreenHeight + (_vm.SecondPresetRow ? PresetRowHeight : 0);

    /// <summary>
    /// Sizes the screen for the preset rows shown: the radio grows by a row for the second, so the song's lines keep
    /// their room, and the square picture beside the controls grows with it.
    /// </summary>
    private void SizeScreen()
    {
        double size = PictureSize;
        RadioPart.Height = size + 12;
        InfoPanel.Margin = new Thickness(size + 18, 8, 10, 4);
        PanelPane.Margin = new Thickness(size - 2, 0, 0, 0);
        if (_face != Face.WholeRadio)
        {
            Picture.BeginAnimation(WidthProperty, null);
            Picture.Width = size;
        }
    }

    /// <summary>
    /// The title takes one line at its full size; one too long for that wraps onto two lines in smaller type (cut
    /// short after that), so it fits the screen.
    /// </summary>
    private void FitTitle()
    {
        double width = TitleText.ActualWidth;
        if (width <= 0) return;
        var text = new FormattedText(TitleText.Text ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(TitleText.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 23, Brushes.White,
            VisualTreeHelper.GetDpi(TitleText).PixelsPerDip);
        bool oneLine = text.WidthIncludingTrailingWhitespace <= width;
        TitleText.FontSize = oneLine ? 23 : 18;
        TitleText.LineHeight = oneLine ? 28 : 21;
        TitleText.MaxHeight = oneLine ? 28 : 42;
    }

    /// <summary>The screen's width, which the visualizer takes when it fills the radio.</summary>
    private const double ScreenWidth = 588;

    private static readonly Geometry WidenIcon = Frozen(Geometry.Parse("M4,3 L1,6 L4,9 M1,6 H6 M12,3 L15,6 L12,9 M15,6 H10"));
    private static readonly Geometry NarrowIcon = Frozen(Geometry.Parse("M3,3 L6,6 L3,9 M1,6 H6 M13,3 L10,6 L13,9 M15,6 H10"));

    private static string ScreenSetting => App.Instance.Settings.Current.WidgetScreen;

    /// <summary>The <see cref="Models.AppSettings.WidgetScreen"/> value for the visualizer on the whole radio.</summary>
    private const string WholeRadio = "VisualizerFill";

    /// <summary>
    /// The <see cref="Models.AppSettings.WidgetScreen"/> value for the album art with the visualizer beside it, in the
    /// controls' place.
    /// </summary>
    private const string BesideArt = "VisualizerPanel";

    /// <summary>The picture shows the visualizer, beside the controls or on the whole radio.</summary>
    private static bool VisualizerMode => ScreenSetting is "Visualizer" or WholeRadio;

    /// <summary>What fills the screen beside the picture: the controls, or the visualizer in their place.</summary>
    private enum Face { Controls, WholeRadio, BesideArt }

    private Face _face;
    private bool _faceShown;

    /// <summary>The visualizer can run: the radio is playing and projectM is there.</summary>
    private bool VisualizerRuns => _vm.Player.IsActive && _vis.IsAvailable;

    private void UpdateScreenMode()
    {
        bool vis = VisualizerMode;
        _syncingMode = true;
        ArtMode.IsChecked = !vis;
        VisMode.IsChecked = vis;
        _syncingMode = false;
        // The visualizer only runs while there's something to listen to; otherwise the screen shows the station.
        bool show = vis && _vm.Player.IsActive;
        Vis.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PresetKeys.Visibility = vis && _vis.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        UpdateKeepKeys();
        FillButton.Visibility = show && _vis.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        BesideButton.Visibility = FillButton.Visibility;
        UpdateCoverButton();
        UpdatePresetText();
        UpdateFace(animate: IsVisible);
    }

    /// <summary>
    /// Shows the controls, or the visualizer in their place: across the whole screen (the picture grows over them), or
    /// beside the album art. The visualizer only takes their place while it runs: when the radio stops, the controls
    /// come back so you can start it again.
    /// </summary>
    private void UpdateFace(bool animate)
    {
        var face = !VisualizerRuns ? Face.Controls
            : ScreenSetting == WholeRadio && Vis.Visibility == Visibility.Visible ? Face.WholeRadio
            : ScreenSetting == BesideArt ? Face.BesideArt
            : Face.Controls;
        FillIcon.Data = face == Face.WholeRadio ? NarrowIcon : WidenIcon;
        FillButton.ToolTip = face == Face.WholeRadio ? "Bring back the radio's controls (Z or Esc)" : "Show the visualizer on the whole radio (Z)";
        if (face == _face && _faceShown) return;
        var was = _face;
        _face = face;
        _faceShown = true;
        UpdatePictureClip();

        // For the whole radio the picture grows across the screen; otherwise it draws back to its square
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        Picture.BeginAnimation(WidthProperty, new DoubleAnimation(face == Face.WholeRadio ? ScreenWidth : PictureSize,
            TimeSpan.FromMilliseconds(animate ? 380 : 0)) { EasingFunction = ease });
        var fillExtras = face == Face.WholeRadio ? Visibility.Visible : Visibility.Collapsed;
        FillInfo.Visibility = fillExtras;
        FillTransport.Visibility = fillExtras;
        FillKeys.Visibility = fillExtras;

        // The controls fade out as the visualizer takes their place, and back in once it has gone
        bool controls = face == Face.Controls;
        InfoPanel.IsHitTestVisible = controls;
        InfoPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(controls ? 1 : 0, TimeSpan.FromMilliseconds(animate ? 220 : 0))
        {
            BeginTime = TimeSpan.FromMilliseconds(animate && controls && was == Face.WholeRadio ? 200 : 0),
        });

        // Beside the album art, the visualizer fades in where the controls were
        if (face == Face.BesideArt)
        {
            PanelPane.Visibility = Visibility.Visible;
            PanelPane.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(animate ? 260 : 0)));
        }
        else
        {
            PanelPane.BeginAnimation(OpacityProperty, null);
            PanelPane.Opacity = 0;
            PanelPane.Visibility = Visibility.Collapsed;
            PanelOverlay.BeginAnimation(OpacityProperty, null);
            PanelOverlay.Opacity = 0;
        }
    }

    /// <summary>
    /// Rounds the picture's corners, except beside the visualizer: there the two meet edge to edge with no seam, and
    /// the screen's own rounded corners clip the outside ones.
    /// </summary>
    private void UpdatePictureClip()
    {
        double radius = _face == Face.BesideArt ? 0 : 4;
        Picture.Clip = new RectangleGeometry(new Rect(Picture.RenderSize), radius, radius);
    }

    /// <summary>Puts the visualizer on the whole radio, or back beside the controls.</summary>
    private static void ToggleFill() => WidgetMenu.SetScreen(ScreenSetting == WholeRadio ? "Visualizer" : WholeRadio);

    /// <summary>Puts the visualizer in the controls' place beside the album art, or brings the controls back.</summary>
    private static void ToggleBesideArt() => WidgetMenu.SetScreen(ScreenSetting == BesideArt ? "Art" : BesideArt);

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private void UpdatePresetText()
    {
        string preset = !_vis.IsAvailable ? "Visualizer unavailable"
            : !_vm.Player.IsActive ? "Starts when the radio plays"
            : _vis.PresetName ?? "Starting…";
        object? presetTip = _vis.IsAvailable && _vis.PresetName != null
            ? $"{_vis.PresetName}\n{_vis.PresetCategory}" + (_vis.IsLocked ? "\nKept on this preset" : "") + $"\nListening to {_vis.AudioSource}"
            : _vis.Error;
        PanelPresetText.Text = preset;
        PanelPresetText.ToolTip = presetTip;
        if (VisualizerMode)
        {
            PresetText.Text = preset;
            PresetText.ToolTip = presetTip;
        }
        else
        {
            PresetText.Text = _art.CoverNote ?? (_art.IsLooking ? "Looking for the cover…" : "");
            PresetText.ToolTip = _art.CoverNote;
        }
    }

    /// <summary>
    /// The cover button shows on the album art while the song is known. The question mark in the middle, to find the
    /// cover by name, shows on hover whenever something plays: there's no cover, or it may be the wrong one.
    /// </summary>
    private void UpdateCoverButton()
    {
        CoverButton.Visibility = !VisualizerMode && _art.CanFindAnother ? Visibility.Visible : Visibility.Collapsed;
        CoverButton.ToolTip = _art.CoverNote is { } note ? $"{note}\nFind a different cover (C)" : "Find a different cover (C)";
        SearchCoverButton.Visibility = !VisualizerMode && (_art.NeedsCover || (_art.HasArt && _art.CanSearchByName))
            ? Visibility.Visible : Visibility.Collapsed;
        SearchCoverButton.ToolTip = _art.HasArt
            ? "Wrong cover? Type the band and song to find the right one"
            : "No cover found. Type the band and song to find one";
    }

    private void ShowArt(ImageSource? art, bool animate)
    {
        var duration = TimeSpan.FromMilliseconds(animate ? 450 : 0);
        if (art != null)
        {
            if (ReferenceEquals(ArtImage.Source, art) && ArtImage.Opacity > 0.99) return;
            // The old cover sits on top and fades away to reveal the new one.
            ArtImageOld.BeginAnimation(OpacityProperty, null);
            ArtImageOld.Source = ArtImage.Source;
            ArtImageOld.Opacity = ArtImage.Source != null ? ArtImage.Opacity : 0;
            ArtImage.BeginAnimation(OpacityProperty, null);
            ArtImage.Source = art;
            ArtImage.Opacity = 1;
            ArtImageOld.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration));
        }
        else
        {
            ArtImageOld.BeginAnimation(OpacityProperty, null);
            ArtImageOld.Opacity = 0;
            ArtImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration));
        }
    }

    private void UpdateLogo()
    {
        bool hasStation = _vm.DisplayStation != null;
        BigLogo.Visibility = hasStation ? Visibility.Visible : Visibility.Collapsed;
        IdleIcon.Visibility = hasStation ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetAccent(Color color, bool animate)
    {
        if (_accent.IsFrozen)
        {
            // In case something froze it after all (see AccentBrush): a frozen brush can't be animated, so swap in a
            // fresh copy. Everything finds it through the resource or the property and picks up the new one.
            _accent = new SolidColorBrush(_accent.Color);
            Resources["Accent"] = _accent;
            AccentBrush = _accent;
            Tuner.InvalidateVisual();
        }
        var glow = Color.FromArgb(0x66, color.R, color.G, color.B);
        if (!animate)
        {
            _accent.BeginAnimation(SolidColorBrush.ColorProperty, null);
            _accent.Color = color;
            LogoGlow.BeginAnimation(GradientStop.ColorProperty, null);
            LogoGlow.Color = glow;
            Tuner.InvalidateVisual();
            return;
        }
        var anim = new ColorAnimation(color, TimeSpan.FromMilliseconds(700)) { EasingFunction = new QuadraticEase() };
        anim.Completed += (_, _) => Tuner.InvalidateVisual();
        _accent.BeginAnimation(SolidColorBrush.ColorProperty, anim);
        LogoGlow.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(glow, TimeSpan.FromMilliseconds(700)));
    }

    private void UpdateLive()
    {
        LiveBadge.Visibility = _vm.Player.State == PlaybackState.Playing && !_vm.IsTuning ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FadeOverlay(double to) => Fade(ScreenOverlay, to);

    private static void Fade(UIElement element, double to) =>
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(160)));

    // ------------------------------------------------------------------ change notifications

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(WidgetViewModel.NeedlePosition):
                Tuner.BeginAnimation(Controls.ModernTuner.PositionProperty,
                    new DoubleAnimation(_vm.NeedlePosition, TimeSpan.FromMilliseconds(_vm.IsTuning ? 160 : 380))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    });
                break;
            case nameof(WidgetViewModel.SecondPresetRow):
                SizeScreen();
                break;
            case nameof(WidgetViewModel.DisplayStation):
                UpdateLogo();
                break;
            case nameof(WidgetViewModel.IsTuning):
            case nameof(WidgetViewModel.IsOn):
                UpdateLive();
                break;
            case nameof(WidgetViewModel.IsWeatherOn):
                UpdateWxLight();
                break;
        }
    }

    // ------------------------------------------------------------------ WX key

    private readonly AlertBlinker _blink = new();
    private static readonly Brush WxOff = FrozenBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

    private void OnAlertsChanged(object? sender, EventArgs e) => UpdateWxLight();

    /// <summary>
    /// The WX key's light: an alert's color while there's a weather alert, blinking until it's been seen; the album's
    /// color while the weather is on (WX, or the weather band); otherwise off.
    /// </summary>
    private void UpdateWxLight()
    {
        var alerts = App.Instance.Alerts;
        if (alerts.Top is { } alert)
        {
            WxLed.Fill = alert.Brush;
            WxGlow.Fill = alert.Brush;
            WxGlow.Visibility = Visibility.Visible;
        }
        else if (_vm.IsWeatherOn)
        {
            WxLed.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
            WxGlow.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
            WxGlow.Visibility = Visibility.Visible;
        }
        else
        {
            WxLed.Fill = WxOff;
            WxGlow.Visibility = Visibility.Hidden;
        }
        _blink.Blink(alerts.HasUnseen);
        WxLight.Opacity = _blink.IsLit ? 1 : 0.18;
        WxButton.ToolTip = WidgetMenu.WxToolTip();

        // The band key's light goes dark while the weather is on, so only one of the two is lit
        if (_vm.IsWeatherOn)
        {
            BandLed.Fill = WxOff;
            BandGlow.Visibility = Visibility.Hidden;
        }
        else
        {
            BandLed.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
            BandGlow.Visibility = Visibility.Visible;
        }
    }

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnArtChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AlbumArtService.Art):
                ShowArt(_art.Art, animate: IsVisible);
                break;
            case nameof(AlbumArtService.Accent):
                SetAccent(_art.Accent, animate: IsVisible);
                Meters.AlbumColor = _art.Accent;
                Spectrum.AlbumColor = _art.Accent;
                break;
            case nameof(AlbumArtService.IsLooking):
            case nameof(AlbumArtService.CoverNote):
                UpdatePresetText();
                UpdateCoverButton();
                break;
            case nameof(AlbumArtService.CanFindAnother):
            case nameof(AlbumArtService.NeedsCover):
            case nameof(AlbumArtService.HasArt):
            case nameof(AlbumArtService.CanSearchByName):
                UpdateCoverButton();
                break;
        }
    }

    private void OnVisualizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VisualizerService.IsLocked))
        {
            UpdateKeepKeys();
            UpdatePresetText();
            return;
        }
        if (e.PropertyName is nameof(VisualizerService.PresetName) or nameof(VisualizerService.Error)
            or nameof(VisualizerService.IsAvailable) or nameof(VisualizerService.AudioSource))
        {
            if (e.PropertyName == nameof(VisualizerService.PresetName)) UpdatePresetText();
            else UpdateScreenMode();
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerService.State))
        {
            UpdateLive();
            UpdateScreenMode();
            Meters.IsActive = _vm.Player.IsActive;
            Spectrum.IsActive = _vm.Player.IsActive;
            Equalizer.IsActive = _vm.Player.IsActive;
        }
    }

    // ------------------------------------------------------------------ input

    private void Body_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed || e.Handled) return;
        if (Knock(e))
        {
            e.Handled = true;
            return;
        }
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    private void Back_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed || e.Handled || _turning) return;
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    private void Info_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            App.Instance.ShowMainWindow();
            e.Handled = true;
        }
    }

    private void Screen_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            App.Instance.ShowVisualizer();
            e.Handled = true;
        }
    }

    private void Screen_MouseEnter(object sender, MouseEventArgs e)
    {
        FadeOverlay(1);
    }

    private void Screen_MouseLeave(object sender, MouseEventArgs e)
    {
        FadeOverlay(0);
    }

    private void ArtMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!_syncingMode && VisualizerMode) WidgetMenu.SetScreen("Art");
    }

    private void VisMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!_syncingMode && !VisualizerMode) WidgetMenu.SetScreen("Visualizer");
    }
    private void FullScreen_Click(object sender, RoutedEventArgs e) => App.Instance.ShowVisualizer();
    private void Fill_Click(object sender, RoutedEventArgs e) => ToggleFill();
    private void PanelBack_Click(object sender, RoutedEventArgs e) => WidgetMenu.SetScreen("Art");
    private void Beside_Click(object sender, RoutedEventArgs e) => WidgetMenu.SetScreen(BesideArt);
    private void PanelToPicture_Click(object sender, RoutedEventArgs e) => WidgetMenu.SetScreen("Visualizer");
    private void PanelFill_Click(object sender, RoutedEventArgs e) => WidgetMenu.SetScreen(WholeRadio);
    private void PanelPane_MouseEnter(object sender, MouseEventArgs e) => Fade(PanelOverlay, 1);
    private void PanelPane_MouseLeave(object sender, MouseEventArgs e) => Fade(PanelOverlay, 0);
    private void NextPreset_Click(object sender, RoutedEventArgs e) => _vis.NextPreset();
    private void PrevPreset_Click(object sender, RoutedEventArgs e) => _vis.PreviousPreset();
    private void Keep_Click(object sender, RoutedEventArgs e) => _vis.IsLocked = !_vis.IsLocked;

    /// <summary>The keep keys show a closed lock while the visualizer stays on its preset, an open one while it changes.</summary>
    private void UpdateKeepKeys()
    {
        foreach (var key in new[] { KeepButton, PanelKeepButton })
        {
            key.Content = _vis.IsLocked ? "" : "";
            key.ToolTip = _vis.IsLocked ? "Kept on this preset: let presets change again" : "Keep this preset";
        }
    }
    private void Cover_Click(object sender, RoutedEventArgs e) => _art.FindAnother();
    private void SearchCover_Click(object sender, RoutedEventArgs e) => CoverSearchWindow.Open(this);

    private void Tuner_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        _vm.Step(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void Volume_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        _vm.ChangeVolume(e.Delta > 0 ? 3 : -3);
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_turned || _turning)
        {
            // Turned around, the radio's controls are out of reach
            if (e.Key == Key.Escape) TurnFrontAgain();
            e.Handled = true;
            return;
        }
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
            case Key.R: PlayRandom(); break;
            case Key.V: WidgetMenu.SetScreen(VisualizerMode ? "Art" : "Visualizer"); break;
            case Key.M: WidgetMenu.ToggleMeters(); break;
            case Key.S: WidgetMenu.ToggleSpectrum(); break;
            case Key.E: WidgetMenu.ToggleEqualizer(); break;
            case Key.W: WidgetMenu.ToggleMap(); break;
            case Key.N when VisualizerMode: _vis.NextPreset(); break;
            case Key.Z: ToggleFill(); break;
            case Key.C: _art.FindAnother(); break;
            case Key.L: Backlight.Toggle(); break;
            case Key.T when Meters.IsVisible: WidgetMenu.ToggleMeterMode(); break;
            case Key.A when Spectrum.IsVisible: WidgetMenu.NextSpectrumLook(); break;
            case Key.P when Spectrum.IsVisible: WidgetMenu.NextSpectrumPattern(); break;
            case Key.I when Equalizer.IsVisible: Equalizer.ToggleIn(); break;
            case Key.Q when Equalizer.IsVisible: Equalizer.NextPreset(); break;
            case Key.Escape when ScreenSetting == WholeRadio: WidgetMenu.SetScreen("Visualizer"); break;
            case Key.Escape when ScreenSetting == BesideArt: WidgetMenu.SetScreen("Art"); break;
            case Key.F11: App.Instance.ShowVisualizer(); break;
            // The preset buttons
            case >= Key.D1 and <= Key.D6: _vm.PressPresetKey(e.Key - Key.D1 + 1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); break;
            case >= Key.NumPad1 and <= Key.NumPad6: _vm.PressPresetKey(e.Key - Key.NumPad1 + 1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); break;
            default: return;
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------ easter egg: new batteries

    /// <summary>Clicks on the bare plate on each side of the radio that it takes to turn it around.</summary>
    private const int KnocksToTurn = 10;

    /// <summary>A longer pause than this between clicks starts the count again.</summary>
    private static readonly TimeSpan KnockGap = TimeSpan.FromSeconds(3);

    /// <summary>Half a turn: from facing you to edge-on.</summary>
    private static readonly Duration HalfTurn = TimeSpan.FromMilliseconds(260);

    private int _leftKnocks, _rightKnocks;
    private DateTime _lastKnock;
    private bool _turned, _turning, _resumeAfterBatteries;
    private int _turn;

    /// <summary>
    /// Counts clicks on the empty plate to the left and right of the radio. Ten on each side, in any order and
    /// without a long pause, turns the radio around to show its back.
    /// </summary>
    private bool Knock(MouseButtonEventArgs e)
    {
        if (_turned || _turning) return false;
        var p = e.GetPosition(RadioPart);
        bool left = p.X < 0, right = p.X > RadioPart.ActualWidth;
        if (p.Y < 0 || p.Y > RadioPart.ActualHeight || !(left || right)) return false;
        var now = DateTime.UtcNow;
        if (now - _lastKnock > KnockGap) _leftKnocks = _rightKnocks = 0;
        _lastKnock = now;
        if (left) _leftKnocks++;
        else _rightKnocks++;
        if (_leftKnocks < KnocksToTurn || _rightKnocks < KnocksToTurn) return false;
        _leftKnocks = _rightKnocks = 0;
        TurnAround(toBack: true);
        return true;
    }

    /// <summary>
    /// Spins the radio about its upright axis: it narrows to its edge and darkens, the other side takes its place, and
    /// it widens again. Back at the front, it plays again if new batteries cut the music.
    /// </summary>
    private void TurnAround(bool toBack)
    {
        if (_turning || _turned == toBack) return;
        _turning = true;
        int turn = ++_turn;
        _backlight?.Dim(true);
        if (toBack) PrepareBack();
        var away = new DoubleAnimation(1, 0, HalfTurn) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseIn } };
        away.Completed += (_, _) =>
        {
            if (turn != _turn) return;
            ShowSide(toBack);
            var toward = new DoubleAnimation(0, 1, HalfTurn) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } };
            toward.Completed += (_, _) =>
            {
                if (turn != _turn) return;
                StopTurning();
                _backlight?.Dim(false);
                _turned = toBack;
                if (!toBack) ResumeAfterBatteries();
            };
            Turn.BeginAnimation(ScaleTransform.ScaleXProperty, toward);
            TurnShade.BeginAnimation(OpacityProperty, new DoubleAnimation(0.6, 0, HalfTurn));
        };
        Turn.BeginAnimation(ScaleTransform.ScaleXProperty, away);
        // It lifts a little as it turns
        Turn.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1, 0.95, HalfTurn) { AutoReverse = true, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        TurnShade.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.6, HalfTurn));
    }

    private void StopTurning()
    {
        Turn.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        Turn.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        TurnShade.BeginAnimation(OpacityProperty, null);
        Turn.ScaleX = Turn.ScaleY = 1;
        TurnShade.Opacity = 0;
        _turning = false;
    }

    private void ShowSide(bool back)
    {
        // The front keeps its place in the layout, so the back is exactly the same size
        Body.Visibility = back ? Visibility.Hidden : Visibility.Visible;
        Back.Visibility = back ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Gives the back the units on the radio now, where they sit, in the plate's own finish.</summary>
    private void PrepareBack()
    {
        var parts = new List<(BackUnit, Rect)>();
        foreach (var (unit, kind) in new (FrameworkElement, BackUnit)[]
                 {
                     (WorldMapDeck, BackUnit.Map), (MeterUnit, BackUnit.Meters), (SpectrumUnit, BackUnit.Spectrum),
                     (Equalizer, BackUnit.Equalizer), (RadioPart, BackUnit.Radio),
                 })
        {
            if (unit.Visibility != Visibility.Visible || unit.ActualHeight < 1) continue;
            parts.Add((kind, new Rect(unit.TranslatePoint(new Point(), Body), new Size(unit.ActualWidth, unit.ActualHeight))));
        }
        var s = App.Instance.Settings.Current;
        Back.Show(parts, new Size(Body.ActualWidth, Body.ActualHeight), s.VuMeterTheme, s.WidgetGrooves);
    }

    /// <summary>The first old battery came out: the music stops until the radio is turned back around.</summary>
    private void CutPower()
    {
        _backlight?.Dim(true); // no batteries, no light

        _resumeAfterBatteries = _vm.Player.IsActive;
        if (_resumeAfterBatteries) _vm.Player.Stop();
    }

    private void ResumeAfterBatteries()
    {
        if (!_resumeAfterBatteries) return;
        _resumeAfterBatteries = false;
        if (!_vm.Player.IsActive) _vm.Power();
    }

    /// <summary>Esc, or the back's menu: the radio turns back around, whatever state its batteries are in.</summary>
    private void TurnFrontAgain()
    {
        if (_turned && !_turning) TurnAround(toBack: false);
    }

    /// <summary>Facing front again at once, with no turn: for when the radio is hidden while it's turned around.</summary>
    private void FaceFrontNow()
    {
        _turn++;
        StopTurning();
        _backlight?.Dim(false);
        ShowSide(false);
        Back.Reset();
        _turned = false;
        ResumeAfterBatteries();
    }

    private void Band_Click(object sender, RoutedEventArgs e)
    {
        // Right after WX, the band key goes back to what was playing; pressed again, it opens the bands
        if (_vm.ReturnFromWeather()) return;
        var menu = new ContextMenu { PlacementTarget = BandButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(WidgetMenu.Heading("Tune through"));
        foreach (var item in WidgetMenu.BandChoices(_vm)) menu.Items.Add(item);
        menu.IsOpen = true;
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => _vm.Step(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => _vm.Step(1);
    /// <summary>The power key (and the visualizer's play key): turns the radio on, or off.</summary>
    private void Power_Click(object sender, RoutedEventArgs e) => _vm.Power();

    /// <summary>A preset button: plays the station on it, or, with none, says how to put one on it.</summary>
    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PresetKey key) _vm.PressPreset(key.Number);
    }
    private void Wx_Click(object sender, RoutedEventArgs e) => _vm.ToggleWeather();
    private void Fav_Click(object sender, RoutedEventArgs e) => _vm.ToggleFavorite();
    private void Like_Click(object sender, RoutedEventArgs e) => _vm.ToggleLike();

    /// <summary>The random key (and R): plays a station picked at random (yours, or the world's), or says why it can't.</summary>
    private void Random_Click(object sender, RoutedEventArgs e) => PlayRandom();

    private async void PlayRandom()
    {
        // With the visualizer on the whole radio, the notes go over its random key, the one in view
        var key = _face == Face.WholeRadio ? FillRandomKey : RandomKey;
        if (await _vm.PlayRandomAsync(note => RadioPresets.ShowRandomNote(key, note)) is { } why)
            RadioPresets.ShowRandomNote(key, why);
    }

    /// <summary>Right-clicking a random key: its own window, to choose the countries it picks from.</summary>
    private void Random_MenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        RadioPresets.OpenRandomPicker(sender as FrameworkElement ?? RandomKey, _vm);
    }

    private void VolumeDown_Click(object sender, RoutedEventArgs e) => StepVolume(-5);
    private void VolumeUp_Click(object sender, RoutedEventArgs e) => StepVolume(5);

    /// <summary>
    /// The volume keys over the visualizer on the whole radio, which hides the fader: they turn it down or up a step,
    /// like ↓ and ↑, and the level shows beside them for a moment.
    /// </summary>
    private void StepVolume(int delta)
    {
        _vm.ChangeVolume(delta);
        var player = _vm.Player;
        FillVolume.Text = player.IsMuted || player.Volume == 0 ? "Muted" : $"Volume {player.Volume}";
        var show = new DoubleAnimationUsingKeyFrames();
        show.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        show.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.2))));
        show.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.6))));
        FillVolume.BeginAnimation(OpacityProperty, show);
    }

    // ------------------------------------------------------------------ the fader's knob mutes

    private Point? _knobDown;
    private int _knobDownVolume;

    /// <summary>
    /// A press on the fader. On its knob, it's noted, so letting go without moving it mutes the radio (or unmutes it).
    /// Elsewhere on it while the radio is muted, it unmutes it, leaving the volume where it was.
    /// </summary>
    private void Fader_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var fader = VolumeFader;
        _knobDown = null;
        if (IsOnKnob(e.OriginalSource as DependencyObject, fader))
        {
            _knobDown = e.GetPosition(fader);
            _knobDownVolume = _vm.Player.Volume;
        }
        else if (_vm.Player.IsMuted && fader.IsMouseOver)
        {
            _vm.Player.IsMuted = false;
            e.Handled = true;
        }
    }

    private void Fader_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_knobDown is not { } down) return;
        _knobDown = null;
        var up = e.GetPosition(VolumeFader);
        // Dragged, it was turning the volume
        if (Math.Abs(up.X - down.X) > 3 || Math.Abs(up.Y - down.Y) > 3 || _vm.Player.Volume != _knobDownVolume) return;
        _vm.Player.IsMuted = !_vm.Player.IsMuted;
    }

    /// <summary>The press is over (or was taken away mid-press, by another window, say).</summary>
    private void Fader_LostMouseCapture(object sender, MouseEventArgs e) => _knobDown = null;

    private static bool IsOnKnob(DependencyObject? element, Slider fader)
    {
        for (var d = element; d != null && !ReferenceEquals(d, fader); d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is Thumb) return true;
        return false;
    }

    /// <summary>
    /// The Options key: what the radio shows, the LED backlight and keeping it on top, ticked in one menu. It stays open
    /// as you tick, so you can change several at once.
    /// </summary>
    private void Options_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Instance.Settings.Current;
        var menu = new ContextMenu { PlacementTarget = OptionsButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(WidgetMenu.Heading("Show on the radio"));
        menu.Items.Add(Option("VU meters", s.VuMeters, WidgetMenu.ToggleMeters, "M"));
        menu.Items.Add(Option("Spectrum analyzer", s.SpectrumAnalyzer, WidgetMenu.ToggleSpectrum, "S"));
        menu.Items.Add(Option("Equalizer", s.EqualizerUnit, WidgetMenu.ToggleEqualizer, "E"));
        menu.Items.Add(Option("World map", s.WidgetMap, WidgetMenu.ToggleMap, "W"));
        // The visualizer in the controls' place, with the album art staying beside it: only while it can run
        var beside = Option("Visualizer beside the album art", ScreenSetting == BesideArt, ToggleBesideArt,
            VisualizerRuns ? null : "while playing");
        beside.IsEnabled = VisualizerRuns;
        menu.Items.Add(beside);
        WidgetMenu.Section(menu);
        menu.Items.Add(Option("LED backlight", s.Backlight, Backlight.Toggle, "L"));
        menu.Items.Add(Option("Always on top", s.WidgetTopmost, TogglePin));
        WidgetMenu.Section(menu);
        menu.Items.Add(WidgetMenu.Command("Open the library", "\uE8F1", () => App.Instance.ShowMainWindow()));
        menu.IsOpen = true;
    }

    /// <summary>An item with a tick, that leaves the menu open when clicked.</summary>
    private static MenuItem Option(string header, bool on, Action action, string? shortcut = null)
    {
        var item = WidgetMenu.Toggle(header, on, action, shortcut);
        item.StaysOpenOnClick = true;
        return item;
    }

    private void TogglePin()
    {
        var s = App.Instance.Settings.Current;
        s.WidgetTopmost = !s.WidgetTopmost;
        App.Instance.Settings.Save();
        ApplyLayoutSettings();
    }

    private void Menu_Opening(object sender, ContextMenuEventArgs e)
    {
        var host = (FrameworkElement)sender;
        var menu = host.ContextMenu ?? new ContextMenu();
        host.ContextMenu = menu;
        WidgetMenu.Populate(menu, _vm, ApplyLayoutSettings, modern: true);
    }
}
