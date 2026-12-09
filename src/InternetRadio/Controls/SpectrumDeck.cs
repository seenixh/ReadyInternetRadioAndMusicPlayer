using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using InternetRadio.Services.Visualizer;
using static InternetRadio.Controls.VuMeterDeck;

namespace InternetRadio.Controls;

/// <summary>A choice for menus and settings: the key stored in settings, and the name people see.</summary>
public sealed record SpectrumOption(string Key, string Name);

/// <summary>
/// A spectrum analyzer that sits on the radio's panel like the VU meters: a display window as wide as the panel,
/// showing what the radio is playing split into frequency bands. Click its right half for the next look (LED
/// segments, glowing lines, a waterfall...) and its left half for the next pattern (bass on the left, bass in the
/// middle, or the two stereo channels side by side or one above the other). Pointing at it shows keys for those, and
/// one for the colors of the bars and the background. Everything that doesn't move is drawn once and kept as a bitmap; for most looks each
/// frame only changes a clip that reveals the lit bars.
/// </summary>
public sealed class SpectrumDeck : FrameworkElement
{
    public const double DeckWidth = 600;
    /// <summary>Its usual height; the grab bar along its top makes it up to <see cref="MaxStretch"/> times that.</summary>
    public const double DeckHeight = 128;
    public const double MaxStretch = 2;
    /// <summary>The tallest it gets: beside the VU meters stacked and grown to their biggest.</summary>
    public const double MaxStretchBesideMeters = 2.5;
    public const string AlbumKey = "Album";

    public static IReadOnlyList<SpectrumOption> Looks { get; } = new SpectrumOption[]
    {
        new("Led", "Hi-fi LED"),
        new("Rainbow", "Rainbow"),
        new("Arcade", "Arcade"),
        new("Lines", "Fine lines"),
        new("Mountain", "Mountain"),
        new("Acrylic", "Acrylic"),
        new("Crystal", "Crystal stacks"),
        new("Matrix", "LED matrix"),
        new("Vfd", "Fluorescent display"),
        new("Waterfall", "Waterfall"),
        new("Neon", "Neon skyline"),
        new(AlbumKey, "Album colors"),
    };

    public static IReadOnlyList<SpectrumOption> Patterns { get; } = new SpectrumOption[]
    {
        new("Classic", "Bass to treble"),
        new("Mirror", "Bass in the middle"),
        new("Sides", "Stereo, side by side"),
        new("UpDown", "Stereo, up and down"),
    };

    public static SpectrumOption FindLook(string? key) => Looks.FirstOrDefault(l => l.Key == key) ?? Looks[0];
    public static SpectrumOption FindPattern(string? key) => Patterns.FirstOrDefault(p => p.Key == key) ?? Patterns[0];

    // Layout, in the deck's own units: the display window fills the deck
    private double _width = DeckWidth, _height = DeckHeight;
    private Rect WindowRect => new(0, 0, _width, _height);
    private const double BezelWidth = 6;
    private Rect FaceRect => new(BezelWidth, BezelWidth, _width - 2 * BezelWidth, _height - 2 * BezelWidth);
    /// <summary>The display's face at the usual height: taller, the segmented looks get more segments of the same size.</summary>
    internal const double UsualFaceHeight = DeckHeight - 2 * BezelWidth;

    // How long the name of a new look or pattern shows, then how long it takes to fade
    private static readonly TimeSpan CaptionHold = TimeSpan.FromSeconds(1.1);
    private static readonly TimeSpan CaptionFade = TimeSpan.FromSeconds(0.45);

    // Ballistics, in display heights (0–1)
    private const float Attack = 0.7f;        // share of the way to a louder level each frame
    private const double FallRate = 1.6;      // heights a second
    private const double PeakHold = 0.55;     // seconds a peak marker waits before it drops
    private const double PeakGravity = 2.2;   // heights a second, per second

    private readonly VisualCollection _children;
    private readonly DrawingVisual _background = new();
    private readonly ContainerVisual _litClip = new();
    private readonly DrawingVisual _lit = new();
    private readonly DrawingVisual _frame = new();
    private readonly DrawingVisual _front = new();
    private readonly DrawingVisual _caption = new();
    private Geometry _faceClip = Frozen(new RectangleGeometry(new Rect(BezelWidth, BezelWidth, DeckWidth - 2 * BezelWidth, DeckHeight - 2 * BezelWidth), 4, 4));
    private bool _canStretch = true, _captions = true;
    private Thickness _stripReach;

    // The grab bar at the middle of the top edge, shown with the keys: drag it up to make the display taller
    private readonly Border _grab, _grabPill;
    private bool _stretching;
    private double _pressY, _pressHeight, _pixelsPerUnit;

    // The Pattern, Colors and Look buttons, shown while the pointer is over the display, and the strip of colors for
    // the bars or the background
    private readonly Grid _keys = new() { Opacity = 0, IsHitTestVisible = false };
    private readonly Button _patternButton, _colorsButton, _lookButton;
    private readonly StackPanel _rightKeys = new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, BezelWidth + 6, BezelWidth + 7, 0),
    };
    private readonly Border _colorsPanel;
    private readonly StackPanel _swatches = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _colorsName = new()
    {
        FontFamily = new FontFamily("Segoe UI"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private Button _barsTab = null!, _backgroundTab = null!;
    private bool _colorsOpen, _showingBackground;
    internal static readonly TimeSpan KeyFade = TimeSpan.FromMilliseconds(160);
    internal static readonly ControlTemplate KeyTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="Bg" CornerRadius="9" Background="#D0101014" BorderBrush="#4CFFFFFF" BorderThickness="1" Padding="8,2,6,3">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Bg" Property="Background" Value="#F42A2A31" />
              <Setter TargetName="Bg" Property="BorderBrush" Value="#99FFFFFF" />
            </Trigger>
            <Trigger Property="IsPressed" Value="True">
              <Setter TargetName="Bg" Property="Background" Value="#FF000000" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    // A swatch in the strip of bar colors: a ring that brightens under the pointer, and is white around the one in use
    internal static readonly ControlTemplate SwatchTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="Ring" CornerRadius="5" Background="#FF000000" BorderBrush="#40FFFFFF" BorderThickness="1.5" Padding="1.5">
            <ContentPresenter />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Ring" Property="BorderBrush" Value="#B8FFFFFF" />
            </Trigger>
            <Trigger Property="Tag" Value="On">
              <Setter TargetName="Ring" Property="BorderBrush" Value="#FFFFFFFF" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    // The strip's Bars and Background tabs: underlined when showing (their text brightens in code: see TabInk)
    internal static readonly ControlTemplate TabTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="Line" Background="Transparent" BorderBrush="Transparent" BorderThickness="0,0,0,1.5" Padding="0,0,0,1">
            <ContentPresenter />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="Tag" Value="On">
              <Setter TargetName="Line" Property="BorderBrush" Value="#B0FFFFFF" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    // The bar colors and background colors: what's saved for each look, what has been painted, and a swatch under
    // the pointer
    private Dictionary<string, string> _colors = new(), _backgrounds = new();
    private string? _colorsSpec, _previewSpec, _paintedSpec;
    private string? _backSpec, _previewBack, _paintedBack;
    // Colors being picked on the color wheel, for one look, shown on every analyzer showing that look
    private static (string Look, string Spec)? s_wheel, s_wheelBack;
    private static event Action? WheelChanged;

    private readonly SpectrumAnalysis _analysis = new();
    private readonly double[] _monoPower = new double[SpectrumAnalysis.Bins];
    private readonly Dictionary<int, SpectrumBands> _bandSets = new();
    private SpectrumBands _bands = null!;
    private float[] _bandLeft = Array.Empty<float>(), _bandRight = Array.Empty<float>(), _bandMono = Array.Empty<float>();

    private SpectrumDesign _design = null!;
    private SpectrumLayout _layout = null!;
    private readonly SpectrumFrame _values = new();
    private float[] _targetUp = Array.Empty<float>(), _targetDown = Array.Empty<float>();
    private float[] _holdUp = Array.Empty<float>(), _holdDown = Array.Empty<float>();
    private float[] _fallUp = Array.Empty<float>(), _fallDown = Array.Empty<float>();

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastDraw, _lastAudio = -10;
    private long _drawSlot = -1;
    private int _settleFrames;
    private bool _rendering;
    private IDisposable? _lease;
    private double _pixelsPerDip = 1;

    private string _lookKey = Looks[0].Key;
    private string _patternKey = Patterns[0].Key;
    private string _pattern = Patterns[0].Key; // the pattern the look shows: one that can't go up and down shows side by side
    private bool _isActive;
    private Color _albumColor = Color.FromRgb(0xFF, 0x7A, 0x45);

    public SpectrumDeck()
    {
        _children = new VisualCollection(this);
        _children.Add(_background);
        _litClip.Children.Add(_lit);
        _children.Add(_litClip);
        _children.Add(_frame);
        _children.Add(_front);
        _children.Add(_caption);
        foreach (var still in new[] { _background, _lit, _front })
            still.CacheMode = new BitmapCache { SnapsToDevicePixels = true };

        _patternButton = MakeKey("Pattern", Chevron, 8, "Next pattern", () => PatternClicked?.Invoke(this, EventArgs.Empty));
        _patternButton.HorizontalAlignment = HorizontalAlignment.Left;
        _patternButton.VerticalAlignment = VerticalAlignment.Top;
        _patternButton.Margin = new Thickness(BezelWidth + 7, BezelWidth + 6, 0, 0);
        _colorsButton = MakeKey("Colors", PaletteGlyph, 10, "Analyzer colors", () => ShowColors(!_colorsOpen));
        _colorsButton.Margin = new Thickness(0, 0, 6, 0);
        _lookButton = MakeKey("Look", Chevron, 8, "Next look", () => LookClicked?.Invoke(this, EventArgs.Empty));
        _rightKeys.Children.Add(_colorsButton);
        _rightKeys.Children.Add(_lookButton);
        _colorsPanel = MakeColorsPanel();
        AutomationProperties.SetAcceleratorKey(_lookButton, "A");
        AutomationProperties.SetAcceleratorKey(_patternButton, "P");
        _grab = MakeGrab(out _grabPill);
        _keys.Children.Add(_patternButton);
        _keys.Children.Add(_rightKeys);
        _keys.Children.Add(_grab);
        _keys.Children.Add(_colorsPanel);
        _children.Add(_keys);
        UpdateKeyTips();

        Loaded += (_, _) =>
        {
            WheelChanged -= OnWheelChanged;
            WheelChanged += OnWheelChanged;
            RenderAll();
            UpdateRunning();
        };
        Unloaded += (_, _) =>
        {
            WheelChanged -= OnWheelChanged;
            UpdateRunning();
        };
        IsVisibleChanged += (_, _) => UpdateRunning();
        RenderAll();
    }

    /// <summary>Someone clicked the right half of the display: they want the next look.</summary>
    public event EventHandler? LookClicked;

    /// <summary>
    /// The grab bar is being dragged: the height it asks for, from 1 (the usual height) to <see cref="MaxStretch"/>.
    /// Whoever handles it sets <see cref="Stretch"/> (keeping the display's bottom edge still, say); with no handler,
    /// the deck takes the height itself.
    /// </summary>
    public event EventHandler<double>? StretchDragged;

    /// <summary>The grab bar was let go (or double-clicked): <see cref="Stretch"/> is the height to keep.</summary>
    public event EventHandler? StretchPicked;

    /// <summary>
    /// How tall the display is, from 1 (its usual height) to <see cref="MaxStretch"/> (twice that) with its own grab
    /// bar; beside stacked VU meters grown tall, up to <see cref="MaxStretchBesideMeters"/>, as tall as they are.
    /// </summary>
    public double Stretch
    {
        get => _height / DeckHeight;
        set
        {
            double height = DeckHeight * Math.Clamp(double.IsFinite(value) ? value : 1, 1, MaxStretchBesideMeters);
            if (Math.Abs(height - _height) < 0.01) return;
            _height = height;
            Resized();
        }
    }

    /// <summary>
    /// How wide the display is, in its own units: as wide as the panel (<see cref="DeckWidth"/>) on a piece of its
    /// own, narrower beside the VU meters (wider beside small stacked ones). Its bars get narrower with it.
    /// </summary>
    public double DisplayWidth
    {
        get => _width;
        set
        {
            // Wider than the panel only beside meters stacked small, where it takes the room of a meter as well
            double width = Math.Clamp(double.IsFinite(value) ? value : DeckWidth, 200, 1.25 * DeckWidth);
            if (Math.Abs(width - _width) < 0.01) return;
            _width = width;
            Resized();
        }
    }

    private void Resized()
    {
        _faceClip = Frozen(new RectangleGeometry(FaceRect, 4, 4));
        InvalidateMeasure();
        if (_design != null) Paint();
    }

    /// <summary>
    /// Whether the grab bar shows, to make the display taller. Beside the VU meters it keeps the usual height, as tall
    /// as the meters beside it.
    /// </summary>
    public bool CanStretch
    {
        get => _canStretch;
        set
        {
            _canStretch = value;
            _grab.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Whether the name of a new look, pattern or colors shows across the display for a moment. Inside the VU meters,
    /// where only the bars play, it doesn't.
    /// </summary>
    public bool Captions
    {
        get => _captions;
        set => _captions = value;
    }

    /// <summary>
    /// How far past the display's left and right edges its strip of colors may reach, in its own units: beside the VU
    /// meters, the display is too narrow for all the swatches, so the strip runs along the whole piece, over the meters.
    /// </summary>
    public Thickness StripReach
    {
        get => _stripReach;
        set
        {
            _stripReach = value;
            _colorsPanel.Margin = new Thickness(BezelWidth + 4 - value.Left, 0, BezelWidth + 4 - value.Right, BezelWidth + 4);
        }
    }

    /// <summary>Someone clicked the left half of the display: they want the next pattern.</summary>
    public event EventHandler? PatternClicked;

    /// <summary>
    /// Someone picked colors for the bars of the look showing now: a preset's key, "Album", "Own" for the look's own
    /// colors, or three colors (see <see cref="SpectrumPalette"/>). The display already shows them; the radio keeps them.
    /// </summary>
    public event EventHandler<string>? ColorsChosen;

    /// <summary>Someone wants to pick their own colors for the bars of the look showing now, on the color wheel.</summary>
    public event EventHandler? CustomColorsRequested;

    /// <summary>
    /// Someone picked a background for the look showing now: a preset's key, "Album", "Own" for the look's own, or
    /// "#RRGGBB" (see <see cref="SpectrumBackground"/>). The display already shows it; the radio keeps it.
    /// </summary>
    public event EventHandler<string>? BackgroundChosen;

    /// <summary>Someone wants to pick their own background for the look showing now, on the color wheel.</summary>
    public event EventHandler? CustomBackgroundRequested;

    /// <summary>How much the volume setting has scaled the sound being measured; the analyzer divides it back out.</summary>
    public Func<double>? GainSource { get; set; }

    public string LookKey
    {
        get => _lookKey;
        set
        {
            value = FindLook(value).Key;
            if (value == _lookKey) return;
            _lookKey = value;
            _colorsSpec = SavedColors(value);
            _backSpec = SavedBackground(value);
            _previewSpec = _previewBack = null;
            RenderAll();
            UpdateKeyTips();
            if (_colorsOpen) FillSwatches();
            ShowCaption("LOOK", FindLook(value).Name);
        }
    }

    public string PatternKey
    {
        get => _patternKey;
        set
        {
            value = FindPattern(value).Key;
            if (value == _patternKey) return;
            _patternKey = value;
            RenderAll();
            UpdateKeyTips();
            ShowCaption("PATTERN", FindPattern(value).Name);
        }
    }

    /// <summary>The radio is playing: the bars follow the sound. Otherwise they fall away.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (value == _isActive) return;
            _isActive = value;
            UpdateRunning();
        }
    }

    /// <summary>
    /// The bar colors chosen for each look, by look: a preset's key, "Album" or three colors. A look that isn't in it
    /// keeps its own colors.
    /// </summary>
    public IReadOnlyDictionary<string, string> ColorsByLook
    {
        get => _colors;
        set
        {
            _colors = new Dictionary<string, string>(value ?? new Dictionary<string, string>());
            var spec = SavedColors(_lookKey);
            if (spec == _colorsSpec) return;
            _colorsSpec = spec;
            Paint();
            UpdateKeyTips();
            if (_colorsOpen) FillSwatches();
            ShowCaption("COLORS", SpectrumPalette.NameOf(spec));
        }
    }

    /// <summary>
    /// The background chosen for each look, by look: a preset's key, "Album" or "#RRGGBB". A look that isn't in it
    /// keeps its own background.
    /// </summary>
    public IReadOnlyDictionary<string, string> BackgroundsByLook
    {
        get => _backgrounds;
        set
        {
            _backgrounds = new Dictionary<string, string>(value ?? new Dictionary<string, string>());
            var spec = SavedBackground(_lookKey);
            if (spec == _backSpec) return;
            _backSpec = spec;
            Paint();
            UpdateKeyTips();
            if (_colorsOpen) FillSwatches();
            ShowCaption("BACKGROUND", SpectrumBackground.NameOf(spec));
        }
    }

    /// <summary>
    /// Shows colors being picked on the color wheel on every analyzer showing <paramref name="look"/>, before they're
    /// chosen. Null puts back the colors each one had.
    /// </summary>
    public static void PreviewColors(string? look, string? spec)
    {
        s_wheel = look != null && spec != null ? (look, spec) : null;
        WheelChanged?.Invoke();
    }

    /// <summary>Like <see cref="PreviewColors"/>, for a background being picked on the color wheel.</summary>
    public static void PreviewBackground(string? look, string? spec)
    {
        s_wheelBack = look != null && spec != null ? (look, spec) : null;
        WheelChanged?.Invoke();
    }

    /// <summary>The album cover's color, used by the "Album colors" look and the "Album" bar colors.</summary>
    public Color AlbumColor
    {
        get => _albumColor;
        set
        {
            if (value == _albumColor) return;
            _albumColor = value;
            if (_lookKey == AlbumKey) RenderAll();
            else if (ShownColors == SpectrumPalette.AlbumKey || ShownBackground == SpectrumBackground.AlbumKey) Paint();
            if (_colorsOpen) FillSwatches();
        }
    }

    private string? SavedColors(string look) =>
        _colors.TryGetValue(look, out var spec) && !string.IsNullOrWhiteSpace(spec) && spec != SpectrumPalette.OwnKey ? spec : null;

    /// <summary>The colors the bars show: a swatch under the pointer, colors being picked on the wheel, or the saved ones.</summary>
    private string? ShownColors => _lookKey == AlbumKey ? null
        : _previewSpec ?? (s_wheel is { } w && w.Look == _lookKey ? w.Spec : null) ?? _colorsSpec;

    private string? SavedBackground(string look) =>
        _backgrounds.TryGetValue(look, out var spec) && !string.IsNullOrWhiteSpace(spec) && spec != SpectrumBackground.OwnKey ? spec : null;

    /// <summary>The background the display shows: a swatch under the pointer, one being picked on the wheel, or the saved one.</summary>
    private string? ShownBackground =>
        _previewBack ?? (s_wheelBack is { } w && w.Look == _lookKey ? w.Spec : null) ?? _backSpec;

    private void OnWheelChanged() => RepaintIfChanged();

    /// <summary>Paints the display again if the colors it should show aren't the ones it shows.</summary>
    private void RepaintIfChanged()
    {
        if (ShownColors != _paintedSpec || ShownBackground != _paintedBack) Paint();
    }

    // ------------------------------------------------------------------ element plumbing

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];

    protected override AutomationPeer OnCreateAutomationPeer() => new DeckAccess.GroupPeer(this, "Spectrum analyzer");

    protected override Size MeasureOverride(Size availableSize)
    {
        _keys.Measure(new Size(_width, _height));
        return new(_width, _height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _keys.Arrange(new Rect(0, 0, _width, _height));
        return new(_width, _height);
    }

    // ------------------------------------------------------------------ the grab bar

    private static readonly Brush GrabFill = Frozen(new SolidColorBrush(Color.FromArgb(0xCC, 0x10, 0x10, 0x13)));
    private static readonly Brush GrabEdge = Frozen(new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GrabEdgeLit = Frozen(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GrabLine = Frozen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GrabLineLit = Frozen(new SolidColorBrush(Colors.White));

    /// <summary>
    /// A small pill with two ridges, on the middle of the display's top edge, in a wider strip that's easy to catch.
    /// Drag it up to make the display taller, down to make it shorter; double-click it for the usual height.
    /// </summary>
    private Border MakeGrab(out Border pill)
    {
        var ridges = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
        for (int i = 0; i < 2; i++)
            ridges.Children.Add(new Border { Width = 24, Height = 1.2, Background = GrabLine, Margin = new Thickness(0, i == 0 ? 0 : 2, 0, 0) });
        pill = new Border
        {
            Width = 56, Height = 10, CornerRadius = new CornerRadius(5), Background = GrabFill, BorderBrush = GrabEdge,
            BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0), Child = ridges,
        };
        var grab = new Border
        {
            Width = 90, Height = 20, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.SizeNS, Child = pill,
            ToolTip = "Drag up to make the analyzer taller, down to make it shorter. Double-click for its usual height.",
        };
        AutomationProperties.SetName(grab, "Analyzer height");
        var lit = pill;
        void Ink()
        {
            bool on = grab.IsMouseOver || _stretching;
            lit.BorderBrush = on ? GrabEdgeLit : GrabEdge;
            foreach (var ridge in ((Panel)lit.Child).Children.OfType<Border>()) ridge.Background = on ? GrabLineLit : GrabLine;
        }
        grab.MouseEnter += (_, _) => Ink();
        grab.MouseLeave += (_, _) => Ink();
        grab.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2)
            {
                PickStretch(1);
                StretchPicked?.Invoke(this, EventArgs.Empty);
                return;
            }
            var top = PointToScreen(new Point(0, 0));
            var down = PointToScreen(new Point(0, 100));
            _pixelsPerUnit = Math.Max(0.01, (down.Y - top.Y) / 100);
            _pressY = PointToScreen(e.GetPosition(this)).Y;
            _pressHeight = _height;
            _stretching = true;
            grab.CaptureMouse();
            Ink();
        };
        grab.MouseMove += (_, e) =>
        {
            if (!_stretching || !grab.IsMouseCaptured) return;
            // On screen, so it doesn't matter that the radio moves up as the display grows
            double y = PointToScreen(e.GetPosition(this)).Y;
            double height = Math.Clamp(_pressHeight + (_pressY - y) / _pixelsPerUnit, DeckHeight, DeckHeight * MaxStretch);
            if (Math.Abs(height - _height) >= 0.5) PickStretch(height / DeckHeight);
        };
        grab.MouseLeftButtonUp += (_, e) =>
        {
            if (grab.IsMouseCaptured) grab.ReleaseMouseCapture();
            e.Handled = true;
        };
        grab.LostMouseCapture += (_, _) =>
        {
            if (!_stretching) return;
            _stretching = false;
            Ink();
            StretchPicked?.Invoke(this, EventArgs.Empty);
            if (!IsMouseOver) ShowKeys(false);
        };
        return grab;
    }

    private void PickStretch(double stretch)
    {
        if (StretchDragged != null) StretchDragged.Invoke(this, stretch);
        else Stretch = stretch;
    }

    internal const string Chevron = "\uE76C", PaletteGlyph = "\uE790";

    /// <summary>How much bigger than the size asked for the keys' symbols are drawn.</summary>
    internal const double KeyGlyphScale = 1.5;

    // The keys that show over the displays while the pointer is on them: like the strips' keys, a size bigger
    private static readonly ControlTemplate HoverKeyTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="Bg" CornerRadius="11" Background="#D0101014" BorderBrush="#4CFFFFFF" BorderThickness="1" Padding="10,3,8,4">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Bg" Property="Background" Value="#F42A2A31" />
              <Setter TargetName="Bg" Property="BorderBrush" Value="#99FFFFFF" />
            </Trigger>
            <Trigger Property="IsPressed" Value="True">
              <Setter TargetName="Bg" Property="Background" Value="#FF000000" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    /// <summary>A key for the top of the display: its name and a symbol (an arrow for "next").</summary>
    internal static Button MakeKey(string name, string glyph, double glyphSize, string automationName, Action click)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new TextBlock
        {
            Text = name, FontFamily = new FontFamily("Segoe UI"), FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center,
        });
        label.Children.Add(new TextBlock
        {
            Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = glyphSize * KeyGlyphScale,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(5, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var key = new Button { Template = HoverKeyTemplate, Content = label, Focusable = false, Cursor = Cursors.Hand };
        AutomationProperties.SetName(key, automationName);
        key.Click += (_, _) => click();
        return key;
    }

    private void UpdateKeyTips()
    {
        _lookButton.ToolTip = $"Next look (now {FindLook(_lookKey).Name})";
        _patternButton.ToolTip = $"Next pattern (now {FindPattern(_patternKey).Name.ToLowerInvariant()})";
        // Clicking the display itself does the same: its right half the look, its left half the pattern
        AutomationProperties.SetItemStatus(_lookButton, $"Look: {FindLook(_lookKey).Name}");
        AutomationProperties.SetItemStatus(_patternButton, $"Pattern: {FindPattern(_patternKey).Name}");
        string background = SpectrumBackground.NameOf(_backSpec).ToLowerInvariant();
        // The album colors look takes its bars' colors from the cover: only its background can change
        _colorsButton.ToolTip = _lookKey == AlbumKey
            ? $"Background color (now {background})"
            : $"Colors for the bars and background (bars: {SpectrumPalette.NameOf(_colorsSpec).ToLowerInvariant()}, background: {background})";
    }

    /// <summary>The keys fade in while the pointer is over the display, and out when it leaves.</summary>
    private void ShowKeys(bool show)
    {
        _keys.IsHitTestVisible = show;
        _keys.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, KeyFade));
        if (!show) ShowColors(false);
    }

    // ------------------------------------------------------------------ bar and background colors

    /// <summary>
    /// The strip of colors along the bottom of the display, for the bars or (on its other tab) the background: the
    /// look's own, the album cover's, the presets, and one to pick on a color wheel. Pointing at a swatch shows it on
    /// the display above; clicking one chooses it.
    /// </summary>
    private Border MakeColorsPanel()
    {
        _barsTab = MakeTab("BARS", "Bar colors", background: false);
        _backgroundTab = MakeTab("BACKGROUND", "Background colors", background: true);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 1) };
        tabs.Children.Add(_barsTab);
        tabs.Children.Add(_backgroundTab);
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 98, Margin = new Thickness(0, 0, 8, 0) };
        label.Children.Add(tabs);
        label.Children.Add(_colorsName);

        var close = new Button
        {
            Template = KeyTemplate, Focusable = false, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0), ToolTip = "Close",
            Content = new TextBlock
            {
                Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9,
                Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(-2, 2, 0, 1),
            },
        };
        AutomationProperties.SetName(close, "Close analyzer colors");
        close.Click += (_, _) => ShowColors(false);

        var row = new DockPanel();
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(label);
        row.Children.Add(close);
        row.Children.Add(_swatches);

        var panel = new Border
        {
            Child = row, Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x0E, 0x0E, 0x11)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x4C, 0xFF, 0xFF, 0xFF)),
            Padding = new Thickness(10, 5, 6, 5), VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(BezelWidth + 4, 0, BezelWidth + 4, BezelWidth + 4),
        };
        AutomationProperties.SetName(panel, "Analyzer colors");
        // A click between the swatches stays here, rather than changing the look or pattern underneath
        panel.MouseLeftButtonDown += (_, e) => e.Handled = true;
        // Off the swatches, the display goes back to the colors in use
        panel.MouseLeave += (_, _) => ClearPreview();
        return panel;
    }

    private Button MakeTab(string text, string name, bool background)
    {
        var tab = new Button
        {
            Template = TabTemplate, Focusable = false, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 9, 0),
            Content = new TextBlock { Text = text, FontFamily = new FontFamily("Segoe UI"), FontSize = 8, FontWeight = FontWeights.Bold },
        };
        AutomationProperties.SetName(tab, name);
        tab.Click += (_, _) =>
        {
            ClearPreview();
            _showingBackground = background;
            FillSwatches();
        };
        tab.MouseEnter += (_, _) => TabInk(tab);
        tab.MouseLeave += (_, _) => TabInk(tab);
        return tab;
    }

    /// <summary>A tab's text: white while it shows, brighter under the pointer, dim otherwise.</summary>
    internal static void TabInk(Button tab)
    {
        byte alpha = Equals(tab.Tag, "On") ? (byte)0xFF : tab.IsMouseOver ? (byte)0xD8 : (byte)0x80;
        ((TextBlock)tab.Content).Foreground = new SolidColorBrush(Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF));
    }

    /// <summary>Opens or closes the strip of colors. Closing it puts back the colors in use.</summary>
    private void ShowColors(bool open)
    {
        if (open == _colorsOpen) return;
        _colorsOpen = open;
        if (open) FillSwatches();
        _colorsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        // The keys make room, so more of the display shows above the strip
        _patternButton.Visibility = _rightKeys.Visibility = open ? Visibility.Hidden : Visibility.Visible;
        if (!open) ClearPreview();
    }

    private void FillSwatches()
    {
        // The album colors look takes its bars' colors from the cover: it only has a background to choose
        if (_lookKey == AlbumKey) _showingBackground = true;
        _barsTab.Visibility = _lookKey == AlbumKey ? Visibility.Collapsed : Visibility.Visible;
        _barsTab.Tag = _showingBackground ? null : "On";
        _backgroundTab.Tag = _showingBackground ? "On" : null;
        TabInk(_barsTab);
        TabInk(_backgroundTab);
        _swatches.Children.Clear();
        if (_showingBackground)
        {
            // Each background with a few bars in the colors they have now, to show how they'll look on it
            var (run, peak) = BarsNow();
            AddSwatch(true, SpectrumBackground.OwnKey, "The look's own", "This look's own background", Swatch(run, peak, _design.OwnBackground));
            AddSwatch(true, SpectrumBackground.AlbumKey, "Album", "A deep shade of the album cover's color, changing with each song",
                Swatch(run, peak, SpectrumBackground.Resolve(SpectrumBackground.AlbumKey, _albumColor)));
            foreach (var (key, name, color) in SpectrumBackground.Presets) AddSwatch(true, key, name, name, Swatch(run, peak, color));
            AddSwatch(true, null, "Custom…", "Pick your own background color on a color wheel", WheelSwatch());
        }
        else
        {
            var own = _design.OwnColors;
            AddSwatch(false, SpectrumPalette.OwnKey, "The look's own", "This look's own colors", Swatch(own.Run, own.Peak));
            var album = SpectrumPalette.Resolve(SpectrumPalette.AlbumKey, _albumColor)!;
            AddSwatch(false, SpectrumPalette.AlbumKey, "Album", "The album cover's color, changing with each song", Swatch(album.Run, album.Peak));
            foreach (var p in SpectrumPalette.Presets) AddSwatch(false, p.Key, p.Name, p.Name, Swatch(p.Run, p.Peak));
            AddSwatch(false, null, "Custom…", "Pick your own colors on a color wheel", WheelSwatch());
        }
        _colorsName.Text = ChosenName;
    }

    /// <summary>The name of the colors in use, on the tab showing.</summary>
    private string ChosenName => _showingBackground ? SpectrumBackground.NameOf(_backSpec) : SpectrumPalette.NameOf(_colorsSpec);

    /// <summary>The bars' colors as they are now.</summary>
    private (Color[] Run, Color Peak) BarsNow()
    {
        var palette = SpectrumPalette.Resolve(_lookKey == AlbumKey ? SpectrumPalette.AlbumKey : _colorsSpec, _albumColor);
        return palette != null ? (palette.Run, palette.Peak) : _design.OwnColors;
    }

    /// <summary>
    /// A swatch for the strip, for the bars' colors or the background; a null <paramref name="spec"/> is the one that
    /// opens the color wheel.
    /// </summary>
    private void AddSwatch(bool background, string? spec, string name, string tip, ImageSource picture)
    {
        string? current = background ? _backSpec : _colorsSpec;
        bool chosen = spec == null
            ? (background ? SpectrumBackground.IsCustom(current) : SpectrumPalette.IsCustom(current))
            : spec == SpectrumPalette.OwnKey ? current == null : spec == current;
        var swatch = new Button
        {
            Template = SwatchTemplate, Focusable = false, Cursor = Cursors.Hand, Width = 30, Height = 25, ToolTip = tip,
            Margin = new Thickness(0, 0, 4, 0), Tag = chosen ? "On" : null,
            Content = new Image { Source = picture, Stretch = System.Windows.Media.Stretch.Fill },
        };
        AutomationProperties.SetName(swatch, spec == null
            ? (background ? "Custom background" : "Custom colors")
            : (background ? $"{name} background" : name));
        swatch.MouseEnter += (_, _) =>
        {
            _colorsName.Text = name;
            if (spec != null) Preview(background, spec);
        };
        swatch.Click += (_, _) =>
        {
            if (spec == null)
            {
                ShowColors(false);
                (background ? CustomBackgroundRequested : CustomColorsRequested)?.Invoke(this, EventArgs.Empty);
                return;
            }
            // Shown at once; the radio saves it, and passes it to its other analyzer
            var saved = spec == SpectrumPalette.OwnKey ? null : spec;
            var kept = background ? _backgrounds : _colors;
            bool changed = saved != (background ? _backSpec : _colorsSpec);
            if (background) _backSpec = saved;
            else _colorsSpec = saved;
            if (saved == null) kept.Remove(_lookKey);
            else kept[_lookKey] = saved;
            ShowColors(false);
            RepaintIfChanged();
            if (changed)
            {
                UpdateKeyTips();
                ShowCaption(background ? "BACKGROUND" : "COLORS", name);
            }
            (background ? BackgroundChosen : ColorsChosen)?.Invoke(this, spec);
        };
        _swatches.Children.Add(swatch);
    }

    /// <summary>Shows a swatch's colors on the display while the pointer is on it.</summary>
    private void Preview(bool background, string spec)
    {
        if (spec == SpectrumPalette.OwnKey) spec = "";
        if (background) _previewBack = spec;
        else _previewSpec = spec;
        RepaintIfChanged();
    }

    /// <summary>Puts back the colors in use, once the pointer is off the swatches.</summary>
    private void ClearPreview()
    {
        _previewSpec = _previewBack = null;
        _colorsName.Text = ChosenName;
        RepaintIfChanged();
    }

    /// <summary>
    /// A little analyzer in a palette's colors: five bars of different heights, each with its peak, on black or on
    /// a background color.
    /// </summary>
    private static ImageSource Swatch(Color[] run, Color peak, Color? back = null)
    {
        const double W = 26, H = 20, Foot = 19, Tall = 15;
        var picture = new DrawingGroup();
        using (var dc = picture.Open())
        {
            dc.DrawRectangle(back is { } b ? Vertical(b, Mix(b, Colors.Black, 0.35)) : Brushes.Black, null, new Rect(0, 0, W, H));
            var fill = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, Foot), EndPoint = new Point(0, Foot - Tall) };
            for (int k = 0; k < run.Length; k++) fill.GradientStops.Add(new GradientStop(run[k], k / (double)Math.Max(1, run.Length - 1)));
            fill.Freeze();
            var tip = Frozen(new SolidColorBrush(peak));
            double[] levels = { 0.55, 0.92, 0.72, 0.4, 0.8 };
            for (int i = 0; i < levels.Length; i++)
            {
                double x = 1.6 + i * 4.8, h = levels[i] * Tall;
                dc.DrawRectangle(fill, null, new Rect(x, Foot - h, 3.6, h));
                dc.DrawRectangle(tip, null, new Rect(x, Foot - Math.Min(Tall, h + 2.4) - 1.2, 3.6, 1.2));
            }
        }
        picture.Freeze();
        return Frozen(new DrawingImage(picture));
    }

    /// <summary>A small color wheel, for the swatch that opens the big one.</summary>
    internal static ImageSource WheelSwatch()
    {
        const double W = 26, H = 20, R = 8.2;
        var center = new Point(W / 2, H / 2);
        var picture = new DrawingGroup();
        using (var dc = picture.Open())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, W, H));
            const int Slices = 24;
            for (int k = 0; k < Slices; k++)
            {
                double a0 = (k - 0.5) * 2 * Math.PI / Slices, a1 = (k + 0.55) * 2 * Math.PI / Slices;
                var slice = new StreamGeometry();
                using (var ctx = slice.Open())
                {
                    ctx.BeginFigure(center, true, true);
                    ctx.LineTo(new Point(center.X + R * Math.Sin(a0), center.Y - R * Math.Cos(a0)), false, false);
                    ctx.ArcTo(new Point(center.X + R * Math.Sin(a1), center.Y - R * Math.Cos(a1)), new Size(R, R), 0, false, SweepDirection.Clockwise, false, false);
                }
                slice.Freeze();
                dc.DrawGeometry(Frozen(new SolidColorBrush(RadioText.FromHsv(k * 360.0 / Slices, 0.9, 1))), null, slice);
            }
            var middle = new RadialGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255));
            middle.Freeze();
            dc.DrawEllipse(middle, null, center, R * 0.75, R * 0.75);
        }
        picture.Freeze();
        return Frozen(new DrawingImage(picture));
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        ShowKeys(true);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RenderAll();
    }

    /// <summary>Clicks on the right half change the look; clicks on the left half change the pattern.</summary>
    private bool IsLookSide(Point p) => p.X >= _width / 2;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!e.Handled && !_stretching && WindowRect.Contains(p))
        {
            (IsLookSide(p) ? LookClicked : PatternClicked)?.Invoke(this, EventArgs.Empty);
            e.Handled = true; // a click here changes the display rather than dragging the radio
        }
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // Clicking either half still works, as a shortcut; the keys say what each does
        Cursor = WindowRect.Contains(e.GetPosition(this)) ? Cursors.Hand : null;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Cursor = null;
        // The grab bar keeps the pointer while it's dragged past the edge
        if (!_stretching) ShowKeys(false);
    }

    // ------------------------------------------------------------------ running

    private void UpdateRunning()
    {
        bool shown = IsLoaded && IsVisible;
        bool listen = shown && _isActive;
        if (listen && _lease == null)
        {
            _lease = AudioTap.Shared.Acquire();
        }
        else if (!listen && _lease != null)
        {
            var lease = _lease;
            _lease = null;
            Task.Run(lease.Dispose); // stopping the capture can take a moment
        }

        if (shown && !_rendering)
        {
            _rendering = true;
            _settleFrames = 0;
            _lastDraw = _clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnFrame;
        }
        else if (!shown) StopRendering();
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        // Every change makes Windows redraw the whole see-through radio window, so draw 30 times a second, on the
        // same frames as the VU meters.
        if (!DrawClock.Tick(e, ref _drawSlot)) return;
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastDraw, 0, 0.1);
        _lastDraw = now;

        double gain = GainSource?.Invoke() ?? 1;
        if (_lease != null && gain > 1e-6 && _analysis.Update(AudioTap.Shared, gain))
        {
            _lastAudio = now;
            SetTargets();
        }
        bool hearing = _isActive && gain > 1e-6 && now - _lastAudio <= 0.25;
        if (!hearing)
        {
            Array.Clear(_targetUp);
            Array.Clear(_targetDown);
        }
        if (_design.Restyle(dt, hearing)) DrawStill();

        Move(_values.Up, _targetUp, _values.PeakUp, _holdUp, _fallUp, dt);
        if (_layout.Split) Move(_values.Down, _targetDown, _values.PeakDown, _holdDown, _fallDown, dt);
        DrawNow(advance: true);

        if (!_isActive && IsQuiet())
        {
            if (++_settleFrames > _design.SettleFrames) StopRendering();
        }
        else _settleFrames = 0;
    }

    private bool IsQuiet()
    {
        foreach (var v in _values.PeakUp) if (v > 0.001f) return false;
        foreach (var v in _values.PeakDown) if (v > 0.001f) return false;
        return true;
    }

    private void SetTargets()
    {
        var left = _analysis.Left;
        var right = _analysis.Right;
        var l = _layout;
        switch (l.Pattern)
        {
            case "Classic":
            case "Mirror":
                for (int k = 0; k < _monoPower.Length; k++) _monoPower[k] = 0.5 * (left[k] + right[k]);
                _bands.Measure(_monoPower, _bandMono);
                for (int i = 0; i < l.Columns; i++) _targetUp[i] = _bandMono[l.BandOf(i)];
                break;
            case "Sides":
                _bands.Measure(left, _bandLeft);
                _bands.Measure(right, _bandRight);
                for (int i = 0; i < l.Columns; i++) _targetUp[i] = (i < l.Columns / 2 ? _bandLeft : _bandRight)[l.BandOf(i)];
                break;
            default: // up and down: left channel above the line, right channel below it
                _bands.Measure(left, _bandLeft);
                _bands.Measure(right, _bandRight);
                for (int i = 0; i < l.Columns; i++)
                {
                    _targetUp[i] = _bandLeft[i];
                    _targetDown[i] = _bandRight[i];
                }
                break;
        }
    }

    private static void Move(float[] value, float[] target, float[] peak, float[] hold, float[] fall, double dt)
    {
        for (int i = 0; i < value.Length; i++)
        {
            float v = value[i], t = target[i];
            v = t > v ? v + (t - v) * Attack : Math.Max(t, v - (float)(FallRate * dt));
            value[i] = v;
            if (v >= peak[i])
            {
                peak[i] = v;
                hold[i] = (float)PeakHold;
                fall[i] = 0;
            }
            else if (hold[i] > 0) hold[i] -= (float)dt;
            else
            {
                fall[i] += (float)(PeakGravity * dt);
                peak[i] = Math.Max(v, peak[i] - (float)(fall[i] * dt));
            }
        }
    }

    // ------------------------------------------------------------------ drawing

    private void RenderAll()
    {
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _design = SpectrumDesign.Create(_lookKey);
        string pattern = _patternKey == "UpDown" && !_design.CanSplit ? "Sides" : _patternKey;
        int columns = _design.Columns;
        int bands = pattern is "Mirror" or "Sides" ? columns / 2 : columns;
        if (!_bandSets.TryGetValue(bands, out var set)) _bandSets[bands] = set = new SpectrumBands(bands);
        _bands = set;
        if (_bandMono.Length != bands)
        {
            _bandLeft = new float[bands];
            _bandRight = new float[bands];
            _bandMono = new float[bands];
        }
        if (_values.Up.Length != columns)
        {
            _values.Resize(columns);
            _targetUp = new float[columns];
            _targetDown = new float[columns];
            _holdUp = new float[columns];
            _holdDown = new float[columns];
            _fallUp = new float[columns];
            _fallDown = new float[columns];
        }
        if (pattern != "UpDown")
        {
            Array.Clear(_values.Down);
            Array.Clear(_values.PeakDown);
        }

        _pattern = pattern;
        Paint();
    }

    /// <summary>Lays out and draws the look as it is now, in the colors its bars should show.</summary>
    private void Paint()
    {
        _paintedSpec = ShownColors;
        _paintedBack = ShownBackground;
        var palette = SpectrumPalette.Resolve(_paintedSpec, _albumColor);
        var background = SpectrumBackground.Resolve(_paintedBack, _albumColor);
        _layout = new SpectrumLayout(_design, _pattern, FaceRect, _bands.Centers, _albumColor, palette, background, _pixelsPerDip);
        _design.Prepare(_layout);

        DrawStill();
        using (var dc = _front.RenderOpen())
        {
            dc.PushClip(_faceClip);
            _design.DrawGlass(dc, _layout);
            dc.Pop();
        }
        DrawNow(advance: false);
        if (IsLoaded && IsVisible && !_rendering) UpdateRunning();
    }

    /// <summary>Draws the display's background and its fully lit bars, which only change with the look's colors.</summary>
    private void DrawStill()
    {
        using (var dc = _background.RenderOpen())
        {
            DrawWindow(dc);
            dc.PushClip(_faceClip);
            _design.DrawFace(dc, _layout);
            dc.Pop();
        }
        using (var dc = _lit.RenderOpen())
        {
            if (_design.HasLitLayer)
            {
                dc.PushClip(_faceClip);
                _design.DrawLit(dc, _layout);
                dc.Pop();
            }
        }
    }

    /// <summary>Shows the current levels: moves the clip over the lit bars and draws whatever moves.</summary>
    private void DrawNow(bool advance)
    {
        var l = _layout;
        if (_design.HasLitLayer)
        {
            var clip = new StreamGeometry();
            using (var ctx = clip.Open())
            {
                double side = _design.ClipSide(l), right = _design.ClipRight(l), over = _design.ClipOverTop(l);
                for (int i = 0; i < l.Columns; i++)
                {
                    double x0 = l.Left(i) - side, x1 = l.Left(i) + l.Bar + side + right;
                    double h = l.Height(_values.Up[i]);
                    if (h > 0) AddRect(ctx, x0, l.UpBase - h - over, x1, l.UpBase);
                    if (l.Split)
                    {
                        double d = l.Height(_values.Down[i]);
                        if (d > 0) AddRect(ctx, x0, l.DownBase, x1, l.DownBase + d + over);
                    }
                    else if (l.Reflect > 0 && h > 0) AddRect(ctx, x0, l.DownBase, x1, l.DownBase + h * l.Reflect + 1);
                }
            }
            clip.Freeze();
            _litClip.Clip = clip;
        }
        if (advance) _design.Advance(l, _values);
        using var dc = _frame.RenderOpen();
        dc.PushClip(_faceClip);
        _design.DrawFrame(dc, l, _values);
        dc.Pop();
    }

    private static void AddRect(StreamGeometryContext ctx, double x0, double y0, double x1, double y1)
    {
        ctx.BeginFigure(new Point(x0, y0), true, true);
        ctx.LineTo(new Point(x1, y0), false, false);
        ctx.LineTo(new Point(x1, y1), false, false);
        ctx.LineTo(new Point(x0, y1), false, false);
    }

    private void DrawWindow(DrawingContext dc)
    {
        // The same dark frame as a VU meter window
        dc.DrawRoundedRectangle(Vertical(Hex(0x2C2C2F), Hex(0x0C0C0E)), Pen(Color.FromArgb(0xB0, 0, 0, 0), 1), WindowRect, WindowRadius, WindowRadius);
        dc.DrawRoundedRectangle(null, Pen(Color.FromArgb(0x16, 255, 255, 255), 1),
            new Rect(WindowRect.X + 1.5, WindowRect.Y + 1.5, WindowRect.Width - 3, WindowRect.Height - 3), 7, 7);
        dc.DrawRoundedRectangle(Brushes.Black, null, FaceRect, 4, 4);
    }

    /// <summary>Briefly names the look or pattern that has just come up, in the middle of the display.</summary>
    private void ShowCaption(string what, string name)
    {
        if (!_captions || !IsLoaded || !IsVisible) return;
        var dim = Frozen(new SolidColorBrush(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF)));
        var head = SpectrumDesign.Text(what, 8, dim, FontWeights.Bold, _pixelsPerDip);
        var body = SpectrumDesign.Text(name, 13, Brushes.White, FontWeights.SemiBold, _pixelsPerDip);
        double gap = 8, padX = 12, height = 26;
        double width = head.Width + gap + body.Width + 2 * padX;
        var box = new Rect(FaceRect.X + (FaceRect.Width - width) / 2, FaceRect.Y + (FaceRect.Height - height) / 2, width, height);

        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(CaptionHold)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(CaptionHold + CaptionFade)));
        fade.FillBehavior = FillBehavior.HoldEnd;

        using var dc = _caption.RenderOpen();
        dc.PushOpacity(1, fade.CreateClock());
        dc.DrawRoundedRectangle(Frozen(new SolidColorBrush(Color.FromArgb(0xD0, 0x08, 0x08, 0x0A))),
            Pen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), 1), box, 5, 5);
        double mid = box.Y + box.Height / 2;
        dc.DrawText(head, new Point(box.X + padX, mid - head.Height / 2 + 0.5));
        dc.DrawText(body, new Point(box.X + padX + head.Width + gap, mid - body.Height / 2));
        dc.Pop();
    }
}

/// <summary>The current levels: one bar height and peak marker per column, above the line and (stereo up and down) below it.</summary>
internal sealed class SpectrumFrame
{
    public float[] Up { get; private set; } = Array.Empty<float>();
    public float[] Down { get; private set; } = Array.Empty<float>();
    public float[] PeakUp { get; private set; } = Array.Empty<float>();
    public float[] PeakDown { get; private set; } = Array.Empty<float>();

    public void Resize(int columns)
    {
        Up = new float[columns];
        Down = new float[columns];
        PeakUp = new float[columns];
        PeakDown = new float[columns];
    }
}

/// <summary>Where everything goes in the display for one look and pattern.</summary>
internal sealed class SpectrumLayout
{
    private readonly double[] _centers;

    public SpectrumLayout(SpectrumDesign design, string pattern, Rect face, double[] centers, Color accent, SpectrumPalette? palette,
        Color? background, double pixelsPerDip)
    {
        _centers = centers;
        Pattern = pattern;
        Face = face;
        Accent = accent;
        Palette = palette;
        Background = background;
        PixelsPerDip = pixelsPerDip;
        var pad = design.PaddingFor(pattern);
        Area = new Rect(face.X + pad.Left, face.Y + pad.Top, face.Width - pad.Left - pad.Right, face.Height - pad.Top - pad.Bottom);
        // A taller display gets more segments, the same size as at its usual height
        double tall = Math.Max(1, face.Height / SpectrumDeck.UsualFaceHeight);
        int segments = (int)Math.Round(design.Segments * tall);
        Columns = design.Columns;
        Pitch = Area.Width / Columns;
        Bar = Math.Max(1, Pitch * design.BarFill);
        Split = pattern == "UpDown";
        if (Split)
        {
            double mid = Area.Top + Area.Height / 2;
            UpBase = mid - 1;
            DownBase = mid + 1;
            Up = Down = UpBase - Area.Top;
            Segments = (int)Math.Round(design.Segments / 2 * tall);
        }
        else if (design.Reflection > 0)
        {
            Reflect = design.Reflection;
            UpBase = Area.Top + (Area.Height - 2) / (1 + Reflect);
            DownBase = UpBase + 2;
            Up = UpBase - Area.Top;
            Down = Up * Reflect;
            Segments = segments;
        }
        else
        {
            UpBase = DownBase = Area.Bottom;
            Up = Area.Height;
            Segments = segments;
        }
    }

    public string Pattern { get; }
    public Rect Face { get; }
    /// <summary>Where the bars go.</summary>
    public Rect Area { get; }
    public int Columns { get; }
    public double Pitch { get; }
    public double Bar { get; }
    /// <summary>Stereo up and down: left channel above the middle line, right channel below.</summary>
    public bool Split { get; }
    /// <summary>Depth of a mirror image under the bars, as a share of their height (0 for none).</summary>
    public double Reflect { get; }
    public double UpBase { get; }
    public double DownBase { get; }
    /// <summary>Tallest a bar can be above <see cref="UpBase"/>.</summary>
    public double Up { get; }
    /// <summary>Deepest a bar (or reflection) can be below <see cref="DownBase"/>.</summary>
    public double Down { get; }
    /// <summary>Steps in each direction for segmented looks; 0 for smooth bars.</summary>
    public int Segments { get; }
    public double SegmentPitch => Segments > 0 ? Up / Segments : 0;
    public Color Accent { get; }
    /// <summary>Bar colors someone chose for this look, or null for the look's own.</summary>
    public SpectrumPalette? Palette { get; }
    /// <summary>A background color someone chose for this look, or null for the look's own.</summary>
    public Color? Background { get; }
    public double PixelsPerDip { get; }

    public double Left(int i) => Area.X + i * Pitch + (Pitch - Bar) / 2;
    public double CenterX(int i) => Area.X + (i + 0.5) * Pitch;

    /// <summary>Which frequency band column <paramref name="i"/> shows: mirrored patterns put the bass in the middle.</summary>
    public int BandOf(int i)
    {
        if (Pattern is "Mirror" or "Sides")
        {
            int half = Columns / 2;
            return i < half ? half - 1 - i : i - half;
        }
        return i;
    }

    public int Bands => _centers.Length;

    /// <summary>How far up the frequency range column <paramref name="i"/> is, from 0 (bass) to 1 (treble).</summary>
    public double BandFraction(int i) => Bands > 1 ? BandOf(i) / (double)(Bands - 1) : 0;

    public double ColumnHz(int i) => _centers[BandOf(i)];

    /// <summary>How many segments light for a level.</summary>
    public int Lit(float value) => Segments > 0 ? (int)Math.Clamp(Math.Floor(value * Segments + 0.35), 0, Segments) : 0;

    /// <summary>How tall a bar is drawn for a level: whole segments for segmented looks.</summary>
    public double Height(float value) => Segments > 0 ? Lit(value) * SegmentPitch : Math.Clamp(value, 0, 1) * Up;
}

/// <summary>Draws in a steady 30-frames-a-second rhythm that every widget control shares, so they change on the same frames.</summary>
internal static class DrawClock
{
    /// <summary>
    /// How many times a second the radio's units redraw (30, or 20 or 15 to save power). Each redraw makes Windows
    /// redraw the whole see-through radio window, which is most of what the radio costs while it plays. The needles,
    /// bars and lights move by the time that has passed, so they keep their speed at any rate.
    /// </summary>
    public static double Rate { get; set; } = 30;

    /// <summary>The rates the setting offers; anything else is taken as 30.</summary>
    public static int Valid(int fps) => fps is 15 or 20 or 30 ? fps : 30;

    /// <summary>True on the first rendering frame of each 1/30 s.</summary>
    public static bool Tick(EventArgs e, ref long lastSlot)
    {
        var time = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.FromTicks(Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
        long slot = (long)(time.TotalSeconds * Rate);
        if (slot == lastSlot) return false;
        lastSlot = slot;
        return true;
    }
}
