using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using InternetRadio.Services.Visualizer;

namespace InternetRadio.Controls;

public enum VuPlate { Black, Silver, Violet }

public enum VuFace { Dark, Amber, White, Cream }

/// <summary>A look for the VU meters: the faceplate, the meter faces, and the lamp and display colors.</summary>
public sealed record VuTheme(string Key, string Name, VuPlate Plate, VuFace Face, Color Glow, Color Lcd)
{
    /// <summary>The theme that takes its colors from the album cover.</summary>
    public const string AlbumKey = "Album";

    public static IReadOnlyList<VuTheme> All { get; } = new VuTheme[]
    {
        new("Emerald", "Emerald", VuPlate.Black, VuFace.Dark, Rgb(0x22, 0xE0, 0x6B), Rgb(0x3C, 0xFF, 0x83)),
        new("Amber", "Vintage amber", VuPlate.Black, VuFace.Amber, Rgb(0xFF, 0xB4, 0x3C), Rgb(0xFF, 0xB0, 0x28)),
        new("Ruby", "Ruby", VuPlate.Black, VuFace.Dark, Rgb(0xFF, 0x2D, 0x45), Rgb(0xFF, 0x3B, 0x4E)),
        new("Synthwave", "Synthwave", VuPlate.Violet, VuFace.Dark, Rgb(0x2D, 0x8C, 0xFF), Rgb(0xFF, 0x45, 0xD2)),
        new("SilverEmerald", "Silver emerald", VuPlate.Silver, VuFace.Dark, Rgb(0x22, 0xE0, 0x6B), Rgb(0x3C, 0xFF, 0x83)),
        new("SilverRuby", "Silver ruby", VuPlate.Silver, VuFace.White, Rgb(0xFF, 0x4F, 0x6A), Rgb(0xFF, 0x3B, 0x4E)),
        new("Classic", "Classic", VuPlate.Silver, VuFace.Cream, Rgb(0xFF, 0xC2, 0x3C), Rgb(0xFF, 0xB0, 0x28)),
        new(AlbumKey, "Album colors", VuPlate.Black, VuFace.Dark, Rgb(0xFF, 0x7A, 0x45), Rgb(0xFF, 0x7A, 0x45)),
    };

    public static VuTheme Find(string? key) => All.FirstOrDefault(t => t.Key == key) ?? All[0];

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
}

/// <summary>What plays inside the VU meters, behind their scales and needles.</summary>
public enum MeterBackdrop { None, Visualizer, Spectrum }

/// <summary>
/// A pair of analog VU meters with the mode button between them. It draws only the meter windows and the
/// buttons; the brushed metal around them is a <see cref="BrushedPlate"/> the radio puts behind it. The needles
/// follow what the radio is playing (left and right, or bass and treble) with the slow, slightly springy swing of a
/// real VU meter. Everything that doesn't move is drawn once; each frame only turns the needles and dims the lamps.
/// While the pointer is over the meters a Colors key shows, like the analyzer's: it opens a strip of lamp and face
/// colors, which each look keeps, and an Inside key, which opens a strip for what plays inside them. The meters can
/// stand apart with the spectrum analyzer between them (see <see cref="Between"/>) or one above the other (see
/// <see cref="Stacked"/>), and the visualizer or the analyzer can play inside them (see <see cref="Backdrop"/>).
/// </summary>
public sealed class VuMeterDeck : FrameworkElement
{
    public const double DeckWidth = 600;
    public const double DeckHeight = 152;

    /// <summary>Corner radius of a meter window's frame; the radio's screen and the plate match it.</summary>
    public const double WindowRadius = 8;

    // Layout, in the deck's own units: two meter windows with a column for the buttons between them, or with
    // something else between them (see Between)
    public const double MeterWidth = 270;
    private const double ButtonColumn = DeckWidth - 2 * MeterWidth;
    private Rect[] _windows = { new(0, 0, MeterWidth, DeckHeight), new(MeterWidth + ButtonColumn, 0, MeterWidth, DeckHeight) };
    private double _width = DeckWidth, _height = DeckHeight;
    private double? _between;
    private bool _stacked;
    /// <summary>The metal between the two meters when they're stacked, one above the other.</summary>
    public const double StackGap = 10;
    // How much bigger than the meters the keys and strips are drawn, for meters drawn small; and how far past the
    // meters (in the keys' units) the strips reach, over what shares their piece
    private double _keyZoom = 1;
    private Thickness _stripReach;
    private const double BezelWidth = 6;
    private const double ScaleRadius = 116;
    private const double SweepDegrees = 94;
    // How far above the face's bottom edge the needle stops, hidden under the dome at any reading
    private const double NeedleUnderDome = 4;
    // Centered in the column, with its name engraved underneath
    private static readonly Rect ModeButton = new(283, 57, 34, 24);

    // Ballistics: a damped spring that settles in about 300 ms with a little overshoot, like a real VU meter.
    private const double Omega = 17;
    private const double Damping = 0.8;
    private const double RestPosition = -0.035;
    private const double MaxPosition = 1.07;

    // Calibration: the level (RMS, dB below full scale) that reads 0 VU.
    private const double StereoReference = -14;
    private const double BassReference = -15;
    private const double TrebleReference = -28.5;
    private const double PeakVu = 2.2;

    private readonly VisualCollection _children;
    private readonly DrawingVisual _background = new();
    // What plays inside the meters, behind the scales: the visualizer, one picture across both faces, seen through
    // each; or an analyzer in each face (made when first wanted)
    private readonly VisualizerView _visualizer = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false, Opacity = 0.5 };
    private SpectrumDeck[]? _faceSpectrums;
    private Action<SpectrumDeck>? _spectrumStyle;
    private Func<double>? _gainSource;
    private readonly DrawingVisual _markings = new();
    private readonly DrawingVisual[] _glow = { new(), new() };
    private readonly DrawingVisual[] _shade = { new(), new() };
    private readonly ContainerVisual[] _needleClip = { new(), new() };
    private readonly DrawingVisual[] _needle = { new(), new() };
    private readonly RotateTransform[] _needleAngle = { new(), new() };
    private readonly TranslateTransform[] _needleAt = { new(), new() };
    private readonly DrawingVisual _domes = new();
    private readonly DrawingVisual[] _domeLit = { new(), new() };
    private readonly DrawingVisual _front = new();
    private readonly DrawingVisual[] _peak = { new(), new() };

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly double[] _pos = { RestPosition, RestPosition };
    private readonly double[] _vel = new double[2];
    private readonly double[] _target = { RestPosition, RestPosition };
    private readonly double[] _peakHold = new double[2];
    private double _lamp;
    private double _lastFrame, _lastAudio = -10, _lastDrawn = -1;
    private long _drawSlot = -1;
    private bool _rendering;
    private IDisposable? _lease;
    private double _pixelsPerDip = 1;

    private string _themeKey = VuTheme.All[0].Key;
    private bool _toneMode;
    private bool _domesOn = true;
    private MeterBackdrop _backdrop;
    private double _backdropOpacity = 0.5;
    private bool _isActive;
    private Color _albumColor = Color.FromRgb(0xFF, 0x7A, 0x45);

    // The Colors and Inside keys, shown while the pointer is over the meters; the strip of colors for the lamps, the
    // faces or the domes, with a tab for each; and the strip for what plays inside the meters
    private readonly Grid _keys = new() { Opacity = 0, IsHitTestVisible = false };
    private readonly StackPanel _rightKeys = new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
    };
    private readonly Button _insideButton;
    private readonly Border _insidePanel;
    private readonly Button[] _insideChoices = new Button[3];
    private readonly StackPanel _opacityRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
    private readonly TextBlock _opacityText = new()
    {
        FontFamily = new FontFamily("Segoe UI"), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
        Width = 36, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
    private bool _insideOpen;
    private const string InsideGlyph = "\uE81E", SwitchGlyph = "\uE8AB";
    private static readonly (MeterBackdrop Backdrop, string Name, string Long)[] InsideChoices =
    {
        (MeterBackdrop.None, "Nothing", "nothing"),
        (MeterBackdrop.Visualizer, "Visualizer", "the visualizer"),
        (MeterBackdrop.Spectrum, "Analyzer", "the spectrum analyzer"),
    };
    private readonly Button _modeKey;
    // With the meters apart, the mode switch is a key that shows with the Colors key, or while the pointer is on the
    // analyzer sharing their piece; it fades on its own. The Stack key stands beside it, while the analyzer is on.
    private readonly Grid _modeLayer = new() { Opacity = 0, IsHitTestVisible = false };
    private readonly StackPanel _leftKeys = new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
    };
    private readonly Button _modeHover;
    private readonly Button _stackKey;
    private readonly TextBlock _stackName;
    private readonly System.Windows.Shapes.Path _stackSymbol;
    private bool _canStack;
    // The Stack key's symbol: what the meters become, one above the other or side by side
    private static readonly Geometry StackedSymbol = Frozen(new GeometryGroup
    {
        Children = { new RectangleGeometry(new Rect(0.65, 1, 11.7, 4.6), 1.2, 1.2), new RectangleGeometry(new Rect(0.65, 7.4, 11.7, 4.6), 1.2, 1.2) },
    });
    private static readonly Geometry SideBySideSymbol = Frozen(new GeometryGroup
    {
        Children = { new RectangleGeometry(new Rect(0.65, 3.2, 5.3, 6.6), 1.2, 1.2), new RectangleGeometry(new Rect(7.05, 3.2, 5.3, 6.6), 1.2, 1.2) },
    });
    private bool _pointed, _pieceHovered, _modeShown;
    private readonly Button _colorsButton;
    private readonly Border _colorsPanel;
    private readonly StackPanel _swatches = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _colorsName = new()
    {
        FontFamily = new FontFamily("Segoe UI"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly Button[] _tabs = new Button[3];
    private bool _colorsOpen;
    private VuPart _showing;

    // The colors of each part (by VuPart): what's saved for each look, the saved one for this look, a swatch under the
    // pointer, and what has been painted
    private readonly Dictionary<string, string>[] _kept = { new(), new(), new() };
    private readonly string?[] _spec = new string?[3], _preview = new string?[3], _painted = new string?[3];
    // Colors being picked on the color wheel, for one look, shown on every pair of meters showing that look
    private static readonly (string Look, string Spec)?[] s_wheel = new (string Look, string Spec)?[3];
    private static event Action? WheelChanged;

    public VuMeterDeck()
    {
        _children = new VisualCollection(this);
        _children.Add(_background);
        _children.Add(_visualizer);
        _children.Add(_markings);
        for (int i = 0; i < 2; i++) _children.Add(_glow[i]);
        for (int i = 0; i < 2; i++) _children.Add(_shade[i]);
        for (int i = 0; i < 2; i++)
        {
            _needle[i].Transform = new TransformGroup { Children = { _needleAngle[i], _needleAt[i] } };
            _needleClip[i].Children.Add(_needle[i]);
            _children.Add(_needleClip[i]);
        }
        _children.Add(_domes);
        for (int i = 0; i < 2; i++) _children.Add(_domeLit[i]);
        _children.Add(_front);
        for (int i = 0; i < 2; i++) _children.Add(_peak[i]);

        // The parts that never move are kept as bitmaps, so a moving needle only redraws itself.
        foreach (var still in new ContainerVisual[] { _background, _markings, _domes, _front, _glow[0], _glow[1], _shade[0], _shade[1], _domeLit[0], _domeLit[1] })
            still.CacheMode = new BitmapCache { SnapsToDevicePixels = true };

        // The Colors key sits in the top corner of the right meter, as the analyzer's does in its display, with the
        // Inside key beside it
        _colorsButton = SpectrumDeck.MakeKey("Colors", SpectrumDeck.PaletteGlyph, 10, "Meter colors", () => ShowColors(!_colorsOpen));
        _insideButton = SpectrumDeck.MakeKey("Inside", InsideGlyph, 10, "What plays inside the meters", () => ShowInside(!_insideOpen));
        _insideButton.Margin = new Thickness(0, 0, 4, 0);
        _rightKeys.Children.Add(_insideButton);
        _rightKeys.Children.Add(_colorsButton);
        _colorsPanel = MakeColorsPanel();
        _insidePanel = MakeInsidePanel();
        // The mode key is drawn; this stands in for it for accessibility tools
        _modeKey = DeckAccess.StandIn(ModeButton, "Mode", "T", () => ModeClicked?.Invoke(this, EventArgs.Empty));
        // Apart, it sits in the top corner of the left meter, as the analyzer's Pattern key does in its display
        _modeHover = SpectrumDeck.MakeKey("Mode", SpectrumDeck.Chevron, 8, "Mode", () => ModeClicked?.Invoke(this, EventArgs.Empty));
        _modeHover.Margin = new Thickness(0, 0, 4, 0);
        _modeHover.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAcceleratorKey(_modeHover, "T");
        // Beside it, the Stack key
        _stackKey = MakeStackKey(out _stackName, out _stackSymbol);
        _stackKey.Visibility = Visibility.Collapsed;
        _leftKeys.Margin = new Thickness(BezelWidth + 7, BezelWidth + 6, 0, 0);
        _leftKeys.Children.Add(_modeHover);
        _leftKeys.Children.Add(_stackKey);
        _keys.Children.Add(_modeKey);
        _modeLayer.Children.Add(_leftKeys);
        _keys.Children.Add(_rightKeys);
        _keys.Children.Add(_colorsPanel);
        _keys.Children.Add(_insidePanel);
        _children.Add(_modeLayer);
        _children.Add(_keys);
        PlaceMeters();
        UpdateKeyTips();
        UpdateModeKey();
        FillInside();

        Loaded += (_, _) =>
        {
            PanelFinish.Changed -= OnFinishChanged;
            PanelFinish.Changed += OnFinishChanged;
            // The keys take the radio's text color when it's chosen for them
            RadioText.KeyInkChanged -= OnFinishChanged;
            RadioText.KeyInkChanged += OnFinishChanged;
            WheelChanged -= RepaintIfChanged;
            WheelChanged += RepaintIfChanged;
            RenderAll();
            UpdateRunning();
        };
        Unloaded += (_, _) =>
        {
            PanelFinish.Changed -= OnFinishChanged;
            RadioText.KeyInkChanged -= OnFinishChanged;
            WheelChanged -= RepaintIfChanged;
            UpdateRunning();
        };
        IsVisibleChanged += (_, _) => UpdateRunning();
        RenderAll();
    }

    private void OnFinishChanged(object? sender, EventArgs e) => RenderAll();

    /// <summary>Someone clicked the mode switch (left/right or bass/treble).</summary>
    public event EventHandler? ModeClicked;

    /// <summary>Someone clicked the Stack key: stack the meters beside the analyzer, or put stacked ones side by side.</summary>
    public event EventHandler? StackClicked;

    /// <summary>Someone chose what plays inside the meters on their Inside strip. The meters already show it; the radio keeps it.</summary>
    public event EventHandler<MeterBackdrop>? BackdropChosen;

    /// <summary>Someone made what plays inside the meters fainter or stronger on the Inside strip. The meters already show it.</summary>
    public event EventHandler<double>? BackdropOpacityChosen;

    /// <summary>How much the volume setting has scaled the sound being measured; the meters divide it back out.</summary>
    public Func<double>? GainSource
    {
        get => _gainSource;
        set
        {
            _gainSource = value;
            foreach (var deck in _faceSpectrums ?? Array.Empty<SpectrumDeck>()) deck.GainSource = value;
        }
    }

    /// <summary>
    /// Someone picked a color for a part of the meters, for the look showing now: a preset's key, "Album", "Own" for
    /// the look's own, or "#RRGGBB" (see <see cref="VuColors"/>). The meters already show it; the radio keeps it.
    /// </summary>
    public event EventHandler<(VuPart Part, string Spec)>? ColorChosen;

    /// <summary>Someone wants to pick their own color for a part of the meters, for the look showing now, on the color wheel.</summary>
    public event EventHandler<VuPart>? CustomColorRequested;

    public string ThemeKey
    {
        get => _themeKey;
        set
        {
            value = VuTheme.Find(value).Key;
            if (value == _themeKey) return;
            _themeKey = value;
            for (int k = 0; k < 3; k++)
            {
                _spec[k] = Saved(_kept[k], value);
                _preview[k] = null;
            }
            RenderAll();
            UpdateKeyTips();
            if (_colorsOpen) FillSwatches();
        }
    }

    /// <summary>
    /// The lamp color chosen for each look, by look: a preset's key, "Album" or "#RRGGBB". A look that isn't in it
    /// keeps its own lamps.
    /// </summary>
    public IReadOnlyDictionary<string, string> LampsByLook
    {
        get => _kept[(int)VuPart.Lamps];
        set => SetKept(VuPart.Lamps, value);
    }

    /// <summary>The face color chosen for each look, as for <see cref="LampsByLook"/>.</summary>
    public IReadOnlyDictionary<string, string> FacesByLook
    {
        get => _kept[(int)VuPart.Faces];
        set => SetKept(VuPart.Faces, value);
    }

    /// <summary>The dome color chosen for each look, as for <see cref="LampsByLook"/>. A look that isn't in it lights its domes like its lamps.</summary>
    public IReadOnlyDictionary<string, string> DomesByLook
    {
        get => _kept[(int)VuPart.Domes];
        set => SetKept(VuPart.Domes, value);
    }

    private void SetKept(VuPart part, IReadOnlyDictionary<string, string>? value)
    {
        int k = (int)part;
        _kept[k] = new Dictionary<string, string>(value ?? new Dictionary<string, string>());
        var spec = Saved(_kept[k], _themeKey);
        if (spec == _spec[k]) return;
        _spec[k] = spec;
        RepaintIfChanged();
        UpdateKeyTips();
        if (_colorsOpen) FillSwatches();
    }

    /// <summary>
    /// Shows a color being picked on the color wheel for a part of the meters, on every pair of meters showing
    /// <paramref name="look"/>, before it's chosen. Null puts back the color each one had.
    /// </summary>
    public static void PreviewColor(VuPart part, string? look, string? spec)
    {
        s_wheel[(int)part] = look != null && spec != null ? (look, spec) : null;
        WheelChanged?.Invoke();
    }

    private static string? Saved(Dictionary<string, string> kept, string look) =>
        kept.TryGetValue(look, out var spec) && !string.IsNullOrWhiteSpace(spec) && spec != VuColors.OwnKey ? spec : null;

    /// <summary>
    /// The color a part of the meters shows: a swatch under the pointer, one being picked on the wheel, or the saved
    /// one. The album colors look lights its lamps in the cover's color, so it has none for them.
    /// </summary>
    private string? Shown(VuPart part)
    {
        int k = (int)part;
        if (part == VuPart.Lamps && _themeKey == VuTheme.AlbumKey) return null;
        return _preview[k] ?? (s_wheel[k] is { } w && w.Look == _themeKey ? w.Spec : null) ?? _spec[k];
    }

    /// <summary>Draws the meters again if the colors they should show aren't the ones they show.</summary>
    private void RepaintIfChanged()
    {
        foreach (var part in VuColors.Parts)
        {
            if (Shown(part) == _painted[(int)part]) continue;
            RenderAll();
            return;
        }
    }

    /// <summary>Show bass and treble instead of the left and right channels.</summary>
    public bool ToneMode
    {
        get => _toneMode;
        set
        {
            if (value == _toneMode) return;
            _toneMode = value;
            UpdateModeKey();
            RenderAll();
        }
    }

    /// <summary>
    /// The glowing domes at the bottom of the faces, over the needles' pivots. Without them, the needles rise from the
    /// faces' bottom edges, as on a meter whose pivots sit below its window.
    /// </summary>
    public bool ShowDomes
    {
        get => _domesOn;
        set
        {
            if (value == _domesOn) return;
            _domesOn = value;
            ClipNeedles();
            RenderAll();
            UpdateKeyTips();
            if (_colorsOpen) FillSwatches();
        }
    }

    /// <summary>
    /// Under a dome, the needle stops a little short of the face's bottom edge: cut off along the same edge as the
    /// dome, the edge's soft pixels would let a sliver of the bright needle show below the dark dome. Without one, it
    /// runs down to the edge.
    /// </summary>
    private void ClipNeedles()
    {
        for (int i = 0; i < 2; i++)
        {
            var face = Face(i);
            double under = _domesOn ? NeedleUnderDome : 0;
            _needleClip[i].Clip = Frozen(new RectangleGeometry(new Rect(face.X, face.Y, face.Width, face.Height - under), 4, 4));
        }
    }

    /// <summary>
    /// How far apart the two meters stand, in the deck's own units. Null (as usual) leaves the column with the mode
    /// button between them; a width leaves that much room between them (for the spectrum analyzer, or just the metal
    /// between two windows), and the mode switch becomes a key that shows with the Colors key. The deck is as wide as
    /// the two meters and the room.
    /// </summary>
    public double? Between
    {
        get => _between;
        set
        {
            if (value is { } v) value = Math.Max(0, double.IsFinite(v) ? v : ButtonColumn);
            if (value == _between) return;
            _between = value;
            PlaceMeters();
            InvalidateMeasure();
            RenderAll();
            UpdateModeKey();
        }
    }

    private bool StandApart => _between != null || _stacked;

    /// <summary>
    /// The two meters stand one above the other, with <see cref="StackGap"/> of metal between them, rather than side
    /// by side; the mode switch is then a key, as with <see cref="Between"/>.
    /// </summary>
    public bool Stacked
    {
        get => _stacked;
        set
        {
            if (value == _stacked) return;
            _stacked = value;
            PlaceMeters();
            InvalidateMeasure();
            RenderAll();
            UpdateModeKey();
        }
    }

    /// <summary>
    /// Whether the Stack key shows beside the Mode key (while the spectrum analyzer is on): it stacks the meters beside
    /// the analyzer, on one piece, or puts stacked meters side by side again.
    /// </summary>
    public bool CanStack
    {
        get => _canStack;
        set
        {
            if (value == _canStack) return;
            _canStack = value;
            UpdateModeHover();
        }
    }

    /// <summary>
    /// How much bigger than the meters their keys and strips are drawn: for meters drawn small, so the keys stay the
    /// size of the analyzer's beside them. 1 as usual.
    /// </summary>
    public double KeyZoom
    {
        get => _keyZoom;
        set
        {
            value = Math.Clamp(double.IsFinite(value) ? value : 1, 1, 4);
            if (Math.Abs(value - _keyZoom) < 0.001) return;
            _keyZoom = value;
            var zoom = value == 1 ? Transform.Identity : new ScaleTransform(value, value);
            _keys.RenderTransform = zoom;
            _modeLayer.RenderTransform = zoom;
            UpdateKeyPlaces();
            InvalidateMeasure();
        }
    }

    /// <summary>
    /// How far past the meters' left and right edges their strips (colors, and what plays inside) reach, in the keys'
    /// units: over the analyzer sharing their piece, so a strip runs along the whole piece.
    /// </summary>
    public Thickness StripReach
    {
        get => _stripReach;
        set
        {
            if (value == _stripReach) return;
            _stripReach = value;
            UpdateKeyPlaces();
        }
    }

    /// <summary>
    /// Puts the keys in their corners (the Colors and Inside keys in the second meter's top corner) and the strips along
    /// the top. Stacked, the meters are small: the keys show just their symbols.
    /// </summary>
    private void UpdateKeyPlaces()
    {
        double z = _keyZoom;
        var second = _windows[1];
        _rightKeys.Margin = new Thickness(0, second.Top / z + BezelWidth + 6, (_width - second.Right) / z + BezelWidth + 7, 0);
        foreach (var strip in new[] { _colorsPanel, _insidePanel })
            strip.Margin = new Thickness(BezelWidth + 4 - _stripReach.Left, BezelWidth + 4, BezelWidth + 4 - _stripReach.Right, 0);
        Compact(_modeHover, _stacked, SpectrumDeck.Chevron, 8, SwitchGlyph);
        Compact(_insideButton, _stacked, InsideGlyph, 10, InsideGlyph);
        Compact(_colorsButton, _stacked, SpectrumDeck.PaletteGlyph, 10, SpectrumDeck.PaletteGlyph);
        // The Stack key shows what the meters would become
        _stackName.Visibility = _stacked ? Visibility.Collapsed : Visibility.Visible;
        _stackSymbol.Data = _stacked ? SideBySideSymbol : StackedSymbol;
        _stackSymbol.Margin = _stacked ? new Thickness(-1, 1, 1, 0) : new Thickness(6, 1, 0, 0);
        string stackTip = _stacked ? "Put the meters side by side" : "Stack the meters, one above the other, beside the analyzer";
        _stackKey.ToolTip = stackTip;
        AutomationProperties.SetName(_stackKey, stackTip);
    }

    /// <summary>A key with its name and symbol, or (compact) just a symbol.</summary>
    private static void Compact(Button key, bool compact, string glyph, double glyphSize, string compactGlyph)
    {
        if (key.Content is not StackPanel { Children: [TextBlock name, TextBlock symbol] }) return;
        name.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        symbol.Text = compact ? compactGlyph : glyph;
        symbol.FontSize = (compact ? 10 : glyphSize) * SpectrumDeck.KeyGlyphScale;
        symbol.Margin = compact ? new Thickness(-1, 1, 1, 0) : new Thickness(5, 1, 0, 0);
    }

    /// <summary>The Stack key: a key like the others, with two little meters drawn for its symbol.</summary>
    private Button MakeStackKey(out TextBlock name, out System.Windows.Shapes.Path symbol)
    {
        var key = SpectrumDeck.MakeKey("Stack", "", 10, "Stack the meters", () => StackClicked?.Invoke(this, EventArgs.Empty));
        var label = (StackPanel)key.Content;
        name = (TextBlock)label.Children[0];
        symbol = new System.Windows.Shapes.Path
        {
            // Drawn on 13 by 13, shown as big as the other keys' symbols
            Data = StackedSymbol, Width = 13, Height = 13, Stretch = Stretch.None, StrokeThickness = 1.2,
            LayoutTransform = new ScaleTransform(15 / 13.0, 15 / 13.0),
            Stroke = Frozen(new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF))),
            Fill = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF))),
            Margin = new Thickness(6, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        label.Children.RemoveAt(1);
        label.Children.Add(symbol);
        return key;
    }

    /// <summary>
    /// The pointer is on the piece these meters share with the spectrum analyzer: their Mode key shows, even while the
    /// pointer is on the analyzer.
    /// </summary>
    public bool PieceHovered
    {
        get => _pieceHovered;
        set
        {
            if (value == _pieceHovered) return;
            _pieceHovered = value;
            FadeModeKey();
        }
    }

    private void FadeModeKey()
    {
        bool show = _pointed || _pieceHovered;
        if (show == _modeShown) return;
        _modeShown = show;
        _modeLayer.IsHitTestVisible = show;
        _modeLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, SpectrumDeck.KeyFade));
    }

    /// <summary>Puts the meter windows, and what moves with them, where <see cref="Between"/> says.</summary>
    private void PlaceMeters()
    {
        if (_stacked)
        {
            _width = MeterWidth;
            _height = 2 * DeckHeight + StackGap;
            _windows = new[] { new Rect(0, 0, MeterWidth, DeckHeight), new Rect(0, DeckHeight + StackGap, MeterWidth, DeckHeight) };
        }
        else
        {
            double gap = _between ?? ButtonColumn;
            _width = 2 * MeterWidth + gap;
            _height = DeckHeight;
            _windows = new[] { new Rect(0, 0, MeterWidth, DeckHeight), new Rect(MeterWidth + gap, 0, MeterWidth, DeckHeight) };
        }
        for (int i = 0; i < 2; i++)
        {
            var pivot = Pivot(i);
            _needleAt[i].X = pivot.X;
            _needleAt[i].Y = pivot.Y;
        }
        ClipNeedles();
        // The visualizer shows through the two faces only
        _visualizer.Clip = Frozen(new GeometryGroup
        {
            Children = { new RectangleGeometry(Face(0), 4, 4), new RectangleGeometry(Face(1), 4, 4) },
        });
        _modeKey.Visibility = StandApart ? Visibility.Collapsed : Visibility.Visible;
        UpdateKeyPlaces();
        UpdateModeHover();
    }

    /// <summary>
    /// What plays inside the meters, behind their scales and needles: nothing, the visualizer (while the radio is on),
    /// or a spectrum analyzer in each meter, in the analyzer's look, pattern and colors (see <see cref="StyleSpectrum"/>).
    /// </summary>
    public MeterBackdrop Backdrop
    {
        get => _backdrop;
        set
        {
            if (value == _backdrop) return;
            _backdrop = value;
            if (value == MeterBackdrop.Spectrum) MakeFaceSpectrums();
            UpdateBackdrop();
            FillInside();
        }
    }

    /// <summary>How strongly what plays inside the meters shows over their faces, from 0.1 to 1 (in place of them).</summary>
    public double BackdropOpacity
    {
        get => _backdropOpacity;
        set
        {
            _backdropOpacity = Math.Clamp(double.IsFinite(value) ? value : 0.5, 0.1, 1);
            _visualizer.Opacity = _backdropOpacity;
            foreach (var deck in _faceSpectrums ?? Array.Empty<SpectrumDeck>()) deck.Opacity = _backdropOpacity;
            FillInside();
        }
    }

    /// <summary>
    /// Gives the analyzers inside the meters the analyzer's look, pattern and colors, now and whenever they're made.
    /// </summary>
    public void StyleSpectrum(Action<SpectrumDeck> style)
    {
        _spectrumStyle = style;
        foreach (var deck in _faceSpectrums ?? Array.Empty<SpectrumDeck>()) style(deck);
    }

    private void UpdateBackdrop()
    {
        // The visualizer only runs while the radio plays; the analyzers' bars fall away when it stops
        _visualizer.Visibility = _backdrop == MeterBackdrop.Visualizer && _isActive ? Visibility.Visible : Visibility.Collapsed;
        foreach (var deck in _faceSpectrums ?? Array.Empty<SpectrumDeck>())
            deck.Visibility = _backdrop == MeterBackdrop.Spectrum ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// An analyzer in each meter's window, showing only its display, through the face: no keys, no captions, and the
    /// pointer goes to the meters.
    /// </summary>
    private void MakeFaceSpectrums()
    {
        if (_faceSpectrums != null) return;
        _faceSpectrums = new SpectrumDeck[2];
        int at = _children.IndexOf(_markings);
        for (int i = 0; i < 2; i++)
        {
            var deck = new SpectrumDeck
            {
                IsHitTestVisible = false, Focusable = false, CanStretch = false, Captions = false,
                DisplayWidth = MeterWidth, Stretch = DeckHeight / SpectrumDeck.DeckHeight, Opacity = _backdropOpacity,
                Visibility = Visibility.Collapsed, GainSource = _gainSource, AlbumColor = _albumColor, IsActive = _isActive,
                // The analyzer's own window frame stays hidden behind the meter's
                Clip = Frozen(new RectangleGeometry(new Rect(BezelWidth, BezelWidth, MeterWidth - 2 * BezelWidth, DeckHeight - 2 * BezelWidth), 4, 4)),
            };
            AutomationProperties.SetName(deck, i == 0 ? "Analyzer in the left meter" : "Analyzer in the right meter");
            _spectrumStyle?.Invoke(deck);
            _faceSpectrums[i] = deck;
            _children.Insert(at + i, deck);
        }
        InvalidateMeasure();
    }

    /// <summary>The radio is on: the lamps light and the needles follow the sound.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (value == _isActive) return;
            _isActive = value;
            UpdateRunning();
            foreach (var deck in _faceSpectrums ?? Array.Empty<SpectrumDeck>()) deck.IsActive = value;
            UpdateBackdrop();
        }
    }

    /// <summary>The album cover's color, used by the "Album colors" theme.</summary>
    public Color AlbumColor
    {
        get => _albumColor;
        set
        {
            if (value == _albumColor) return;
            _albumColor = value;
            foreach (var deck in _faceSpectrums ?? Array.Empty<SpectrumDeck>()) deck.AlbumColor = value;
            if (_themeKey == VuTheme.AlbumKey || VuColors.Parts.Any(p => Shown(p) == VuColors.AlbumKey)) RenderAll();
            if (_colorsOpen) FillSwatches();
        }
    }

    /// <summary>
    /// A look with the colors chosen for it, by part (see <see cref="VuPart"/>): the theme, its lamp and display colors
    /// changed to the lamps'; the colors of its faces; and its domes' color, the lamps' unless one is chosen. The album
    /// colors look lights its lamps in the cover's color.
    /// </summary>
    private static (VuTheme Theme, FaceColors Face, Color Dome) Look(string themeKey, IReadOnlyList<string?> specs, Color album)
    {
        var theme = VuTheme.Find(themeKey);
        Color? lamp = theme.Key == VuTheme.AlbumKey ? Vivid(album) : VuColors.Lamps.Resolve(specs[(int)VuPart.Lamps], album);
        if (lamp is { } c) theme = theme with { Glow = c, Lcd = Mix(c, Colors.White, 0.25) };
        var face = VuColors.Faces.Resolve(specs[(int)VuPart.Faces], album) is { } f ? FaceFrom(f) : FaceFor(theme);
        var dome = VuColors.Domes.Resolve(specs[(int)VuPart.Domes], album) ?? theme.Glow;
        return (theme, face, dome);
    }

    // ------------------------------------------------------------------ element plumbing

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];

    protected override AutomationPeer OnCreateAutomationPeer() => new DeckAccess.GroupPeer(this, "VU meters");

    /// <summary>What accessibility tools read for the mode key: what the meters show, and what pressing it shows.</summary>
    private void UpdateModeKey()
    {
        foreach (var key in new[] { _modeKey, _modeHover })
        {
            AutomationProperties.SetItemStatus(key, _toneMode ? "Showing bass and treble" : "Showing the left and right channels");
            AutomationProperties.SetHelpText(key, _toneMode ? "Show the left and right channels" : "Show bass and treble");
        }
        _modeHover.ToolTip = _toneMode ? "Show the left and right channels (T)" : "Show bass and treble (T)";
    }

    /// <summary>
    /// The Mode key shows with the meters apart, and the Stack key while the analyzer is on, unless a strip is over them.
    /// </summary>
    private void UpdateModeHover()
    {
        bool clear = !_colorsOpen && !_insideOpen;
        _modeHover.Visibility = StandApart && clear ? Visibility.Visible : Visibility.Collapsed;
        _stackKey.Visibility = _canStack && clear ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The keys' layers, in their own units: as big as the meters, made smaller by <see cref="KeyZoom"/>.</summary>
    private Size KeysSize => new(_width / _keyZoom, _height / _keyZoom);

    protected override Size MeasureOverride(Size availableSize)
    {
        _visualizer.Measure(new Size(_width, _height));
        foreach (var deck in _faceSpectrums ?? Array.Empty<SpectrumDeck>()) deck.Measure(new Size(MeterWidth, DeckHeight));
        _modeLayer.Measure(KeysSize);
        _keys.Measure(KeysSize);
        return new(_width, _height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _visualizer.Arrange(new Rect(0, 0, _width, _height));
        if (_faceSpectrums != null)
        {
            for (int i = 0; i < 2; i++) _faceSpectrums[i].Arrange(_windows[i]);
        }
        _modeLayer.Arrange(new Rect(KeysSize));
        _keys.Arrange(new Rect(KeysSize));
        return new(_width, _height);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RenderAll();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!StandApart && Inflated(ModeButton, 6).Contains(p))
        {
            ModeClicked?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        // The Colors key and the strip over the buttons have tips of their own
        bool onKeys = _rightKeys.IsMouseOver || _leftKeys.IsMouseOver || (_colorsOpen && _colorsPanel.IsMouseOver)
            || (_insideOpen && _insidePanel.IsMouseOver);
        string? tip = onKeys ? null
            : !StandApart && Inflated(ModeButton, 6).Contains(p) ? (_toneMode ? "Show the left and right channels" : "Show bass and treble")
            : null;
        Cursor = tip != null ? Cursors.Hand : null;
        if (!Equals(ToolTip, tip)) ToolTip = tip;
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        ShowKeys(true);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Cursor = null;
        ShowKeys(false);
    }

    // ------------------------------------------------------------------ lamp and face colors

    /// <summary>The Colors key fades in while the pointer is over the meters, and out when it leaves.</summary>
    private void ShowKeys(bool show)
    {
        _pointed = show;
        FadeModeKey();
        _keys.IsHitTestVisible = show;
        _keys.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, SpectrumDeck.KeyFade));
        if (!show)
        {
            ShowColors(false);
            ShowInside(false);
        }
    }

    private static string Plural(VuPart part) => part switch { VuPart.Lamps => "lamps", VuPart.Faces => "faces", _ => "domes" };
    private static string Singular(VuPart part) => part switch { VuPart.Lamps => "lamp", VuPart.Faces => "face", _ => "dome" };

    /// <summary>
    /// The parts the look showing can change: the album colors look lights its lamps in the cover's color, and the
    /// domes have a color only while they're shown.
    /// </summary>
    private IEnumerable<VuPart> Choosable => VuColors.Parts.Where(p =>
        !(p == VuPart.Lamps && _themeKey == VuTheme.AlbumKey) && !(p == VuPart.Domes && !_domesOn));

    private void UpdateKeyTips()
    {
        var parts = Choosable.ToList();
        var now = string.Join(", ", parts.Select(p => $"{Plural(p)}: {VuColors.For(p).NameOf(_spec[(int)p]).ToLowerInvariant()}"));
        var names = parts.Select(p => p == VuPart.Faces ? "the meter faces" : $"the {Plural(p)}").ToList();
        string which = names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";
        _colorsButton.ToolTip = $"Colors for {which} ({now})";
    }

    /// <summary>
    /// The strip of colors along the top of the meters, over the scales, so the faces and the domes stay in view while
    /// it shows them in a color. It has a tab each for the lamps, the faces and the domes: the look's own, the album
    /// cover's, the presets, and one to pick on a color wheel. Pointing at a swatch shows it on the meters; clicking one
    /// chooses it. It works like the analyzer's.
    /// </summary>
    private Border MakeColorsPanel()
    {
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 1) };
        foreach (var part in VuColors.Parts)
        {
            var tab = MakeTab(part);
            _tabs[(int)part] = tab;
            tabs.Children.Add(tab);
        }
        _tabs[^1].Margin = new Thickness(0);
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 104, Margin = new Thickness(0, 0, 8, 0) };
        label.Children.Add(tabs);
        label.Children.Add(_colorsName);

        var close = new Button
        {
            Template = SpectrumDeck.KeyTemplate, Focusable = false, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0), ToolTip = "Close",
            Content = new TextBlock
            {
                Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9,
                Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(-2, 2, 0, 1),
            },
        };
        AutomationProperties.SetName(close, "Close meter colors");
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
            Padding = new Thickness(10, 5, 6, 5), VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(BezelWidth + 4, BezelWidth + 4, BezelWidth + 4, 0),
        };
        AutomationProperties.SetName(panel, "Meter color strip");
        // A click between the swatches stays here, rather than dragging the radio
        panel.MouseLeftButtonDown += (_, e) => e.Handled = true;
        // Off the swatches, the meters go back to the colors in use
        panel.MouseLeave += (_, _) => ClearPreview();
        return panel;
    }

    private Button MakeTab(VuPart part)
    {
        var tab = new Button
        {
            Template = SpectrumDeck.TabTemplate, Focusable = false, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 8, 0),
            Content = new TextBlock { Text = Plural(part).ToUpperInvariant(), FontFamily = new FontFamily("Segoe UI"), FontSize = 8, FontWeight = FontWeights.Bold },
        };
        AutomationProperties.SetName(tab, $"{Singular(part)} colors".Substring(0, 1).ToUpperInvariant() + $"{Singular(part)} colors".Substring(1));
        tab.Click += (_, _) =>
        {
            ClearPreview();
            _showing = part;
            FillSwatches();
        };
        tab.MouseEnter += (_, _) => SpectrumDeck.TabInk(tab);
        tab.MouseLeave += (_, _) => SpectrumDeck.TabInk(tab);
        return tab;
    }

    /// <summary>Opens or closes the strip of colors. Closing it puts back the colors in use.</summary>
    private void ShowColors(bool open)
    {
        if (open == _colorsOpen) return;
        if (open) ShowInside(false);
        _colorsOpen = open;
        if (open) FillSwatches();
        _colorsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        // The keys make room, so all of the right meter's scale shows above the strip
        _rightKeys.Visibility = open || _insideOpen ? Visibility.Hidden : Visibility.Visible;
        UpdateModeHover();
        if (!open) ClearPreview();
    }

    // ------------------------------------------------------------------ what plays inside the meters

    /// <summary>
    /// The strip for what plays inside the meters, along their top like the strip of colors: nothing, the visualizer
    /// or the spectrum analyzer, and how strongly it shows (the wheel over it steps too).
    /// </summary>
    private Border MakeInsidePanel()
    {
        var heading = new TextBlock
        {
            Text = "INSIDE THE METERS", FontFamily = new FontFamily("Segoe UI"), FontSize = 8, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 14, 0),
        };

        var choices = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (backdrop, name, full) in InsideChoices)
        {
            var choice = new Button
            {
                Template = SpectrumDeck.TabTemplate, Focusable = false, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 12, 0),
                Content = new TextBlock { Text = name, FontFamily = new FontFamily("Segoe UI"), FontSize = 11, FontWeight = FontWeights.SemiBold },
                ToolTip = backdrop == MeterBackdrop.None ? "Nothing inside the meters" : $"Play {full} inside the meters",
            };
            AutomationProperties.SetName(choice, backdrop == MeterBackdrop.None ? "Nothing inside the meters" : $"{name} inside the meters");
            var chosen = backdrop;
            choice.Click += (_, _) => ChooseBackdrop(chosen);
            choice.MouseEnter += (_, _) => SpectrumDeck.TabInk(choice);
            choice.MouseLeave += (_, _) => SpectrumDeck.TabInk(choice);
            _insideChoices[(int)backdrop] = choice;
            choices.Children.Add(choice);
        }

        var divider = new Border
        {
            Width = 1, Height = 16, Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 14, 0),
        };
        _opacityRow.Children.Add(new TextBlock
        {
            Text = "OPACITY", FontFamily = new FontFamily("Segoe UI"), FontSize = 8, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 8, 0),
        });
        _opacityRow.Children.Add(StepKey("\uE738", "Fainter", -0.1));
        _opacityRow.Children.Add(_opacityText);
        _opacityRow.Children.Add(StepKey("\uE710", "Stronger", 0.1));
        _opacityRow.ToolTip = "How strongly it shows over the faces. The wheel over it changes it too.";
        _opacityRow.MouseWheel += (_, e) =>
        {
            StepOpacity(e.Delta > 0 ? 0.05 : -0.05);
            e.Handled = true;
        };
        AutomationProperties.SetName(_opacityText, "Opacity inside the meters");

        var close = new Button
        {
            Template = SpectrumDeck.KeyTemplate, Focusable = false, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0), ToolTip = "Close",
            Content = new TextBlock
            {
                Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9,
                Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(-2, 2, 0, 1),
            },
        };
        AutomationProperties.SetName(close, "Close the inside strip");
        close.Click += (_, _) => ShowInside(false);

        var middle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        middle.Children.Add(choices);
        middle.Children.Add(divider);
        middle.Children.Add(_opacityRow);

        var row = new DockPanel { MinHeight = 26 };
        DockPanel.SetDock(heading, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(heading);
        row.Children.Add(close);
        row.Children.Add(middle);

        var panel = new Border
        {
            Child = row, Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x0E, 0x0E, 0x11)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x4C, 0xFF, 0xFF, 0xFF)),
            Padding = new Thickness(10, 5, 6, 5), VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(BezelWidth + 4, BezelWidth + 4, BezelWidth + 4, 0),
        };
        AutomationProperties.SetName(panel, "Inside the meters strip");
        // A click on the strip stays here, rather than dragging the radio
        panel.MouseLeftButtonDown += (_, e) => e.Handled = true;
        return panel;
    }

    private Button StepKey(string glyph, string name, double step)
    {
        var key = new Button
        {
            Template = SpectrumDeck.KeyTemplate, Focusable = false, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = name,
            Content = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9,
                Foreground = new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(-1, 2, 1, 1),
            },
        };
        AutomationProperties.SetName(key, name);
        key.Click += (_, _) => StepOpacity(step);
        return key;
    }

    /// <summary>Opens or closes the strip for what plays inside the meters.</summary>
    private void ShowInside(bool open)
    {
        if (open == _insideOpen) return;
        if (open) ShowColors(false);
        _insideOpen = open;
        if (open) FillInside();
        _insidePanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _rightKeys.Visibility = open || _colorsOpen ? Visibility.Hidden : Visibility.Visible;
        UpdateModeHover();
    }

    private void ChooseBackdrop(MeterBackdrop backdrop)
    {
        Backdrop = backdrop;
        BackdropChosen?.Invoke(this, backdrop);
    }

    /// <summary>Makes what plays inside fainter or stronger, in steps of 5%, from 10% to 100%.</summary>
    private void StepOpacity(double step)
    {
        if (_backdrop == MeterBackdrop.None) return;
        double value = Math.Clamp(Math.Round((_backdropOpacity + step) * 20) / 20, 0.1, 1);
        if (Math.Abs(value - _backdropOpacity) < 0.001) return;
        BackdropOpacity = value;
        BackdropOpacityChosen?.Invoke(this, value);
    }

    /// <summary>Shows on the strip and the Inside key what plays inside the meters, and how strongly.</summary>
    private void FillInside()
    {
        if (_insideChoices[0] == null) return;
        foreach (var (backdrop, _, _) in InsideChoices)
        {
            var choice = _insideChoices[(int)backdrop];
            choice.Tag = backdrop == _backdrop ? "On" : null;
            SpectrumDeck.TabInk(choice);
        }
        int percent = (int)Math.Round(_backdropOpacity * 100);
        _opacityText.Text = $"{percent}%";
        bool on = _backdrop != MeterBackdrop.None;
        _opacityRow.IsEnabled = on;
        _opacityRow.Opacity = on ? 1 : 0.4;
        string what = InsideChoices.First(c => c.Backdrop == _backdrop).Long;
        _insideButton.ToolTip = on ? $"What plays inside the meters (now {what}, at {percent}%)" : "What plays inside the meters (now nothing)";
        AutomationProperties.SetItemStatus(_insideButton, on ? $"{what}, {percent}%" : "nothing");
        AutomationProperties.SetItemStatus(_opacityText, $"{percent}%");
    }

    private void FillSwatches()
    {
        // The album colors look lights its lamps in the cover's color, and hidden domes have no color to choose
        if (!Choosable.Contains(_showing)) _showing = VuPart.Faces;
        foreach (var part in VuColors.Parts)
        {
            var tab = _tabs[(int)part];
            tab.Visibility = Choosable.Contains(part) ? Visibility.Visible : Visibility.Collapsed;
            tab.Tag = part == _showing ? "On" : null;
            SpectrumDeck.TabInk(tab);
        }
        _swatches.Children.Clear();
        // Each swatch is a little lit meter, with the other parts as they are now
        var showing = _showing;
        var choices = VuColors.For(showing);
        string own = showing switch
        {
            VuPart.Lamps => "This look's own lamps",
            VuPart.Faces => "This look's own meter faces",
            _ => "The domes lit like the lamps",
        };
        string album = showing == VuPart.Faces
            ? "A deep shade of the album cover's color, changing with each song"
            : "The album cover's color, changing with each song";
        AddSwatch(showing, VuColors.OwnKey, choices.OwnName, own, MeterSwatch(showing, VuColors.OwnKey));
        AddSwatch(showing, VuColors.AlbumKey, "Album", album, MeterSwatch(showing, VuColors.AlbumKey));
        foreach (var (key, name, _) in choices.Presets) AddSwatch(showing, key, name, $"{name} {Plural(showing)}", MeterSwatch(showing, key));
        AddSwatch(showing, null, "Custom…", $"Pick your own {Singular(showing)} color on a color wheel", SpectrumDeck.WheelSwatch());
        _colorsName.Text = ChosenName;
    }

    /// <summary>The name of the color in use, on the tab showing.</summary>
    private string ChosenName => VuColors.For(_showing).NameOf(_spec[(int)_showing]);

    /// <summary>
    /// A swatch for the strip, for a part of the meters; a null <paramref name="spec"/> is the one that opens the color
    /// wheel.
    /// </summary>
    private void AddSwatch(VuPart part, string? spec, string name, string tip, ImageSource picture)
    {
        int k = (int)part;
        string? current = _spec[k];
        bool chosen = spec == null ? VuColors.IsCustom(current) : spec == VuColors.OwnKey ? current == null : spec == current;
        var swatch = new Button
        {
            Template = SpectrumDeck.SwatchTemplate, Focusable = false, Cursor = Cursors.Hand, Width = 30, Height = 25, ToolTip = tip,
            Margin = new Thickness(0, 0, 4, 0), Tag = chosen ? "On" : null,
            Content = new Image { Source = picture, Stretch = Stretch.Fill },
        };
        AutomationProperties.SetName(swatch, spec == null ? $"Custom {Singular(part)} color"
            : spec == VuColors.OwnKey ? (part == VuPart.Domes ? "Domes like the lamps" : $"The look's own {Plural(part)}")
            : $"{name} {Plural(part)}");
        swatch.MouseEnter += (_, _) =>
        {
            _colorsName.Text = name;
            if (spec != null) Preview(part, spec);
        };
        swatch.Click += (_, _) =>
        {
            if (spec == null)
            {
                ShowColors(false);
                CustomColorRequested?.Invoke(this, part);
                return;
            }
            // Shown at once; the radio saves it, and passes it to its other meters
            var saved = spec == VuColors.OwnKey ? null : spec;
            _spec[k] = saved;
            if (saved == null) _kept[k].Remove(_themeKey);
            else _kept[k][_themeKey] = saved;
            ShowColors(false);
            RepaintIfChanged();
            UpdateKeyTips();
            ColorChosen?.Invoke(this, (part, spec));
        };
        _swatches.Children.Add(swatch);
    }

    /// <summary>Shows a swatch's color on the meters while the pointer is on it.</summary>
    private void Preview(VuPart part, string spec)
    {
        _preview[(int)part] = spec == VuColors.OwnKey ? "" : spec;
        RepaintIfChanged();
    }

    /// <summary>Puts back the colors in use, once the pointer is off the swatches.</summary>
    private void ClearPreview()
    {
        Array.Clear(_preview);
        _colorsName.Text = ChosenName;
        RepaintIfChanged();
    }

    /// <summary>A little lit meter for a swatch: one part in the given color, the others as they are now.</summary>
    private ImageSource MeterSwatch(VuPart part, string spec)
    {
        var specs = (string?[])_spec.Clone();
        specs[(int)part] = spec;
        var (theme, face, dome) = Look(_themeKey, specs, _albumColor);
        var picture = new DrawingGroup();
        using (var dc = picture.Open()) DrawMiniMeter(dc, new Rect(0, 0, 26, 20), face, theme.Glow, dome, 12, _domesOn, bigDome: part == VuPart.Domes);
        picture.Freeze();
        return Frozen(new DrawingImage(picture));
    }

    /// <summary>
    /// A pair of lit meters in a look, with the given colors by part (see <see cref="VuPart"/>), as a picture for the
    /// color wheel's sample. <paramref name="album"/> stands in for the album cover's color; <paramref name="domes"/>
    /// says whether the meters have their domes.
    /// </summary>
    internal static ImageSource SampleMeters(string themeKey, IReadOnlyList<string?> specs, Color album, double width, double height, bool domes = true)
    {
        var (theme, face, dome) = Look(themeKey, specs, album);
        var picture = new DrawingGroup();
        using (var dc = picture.Open())
        {
            dc.DrawRectangle(Brush(Hex(0x1D1D20)), null, new Rect(0, 0, width, height));
            double gap = 6, w = (width - gap) / 2;
            for (int i = 0; i < 2; i++)
            {
                var window = new Rect(i * (w + gap), 0, w, height);
                dc.DrawRoundedRectangle(Vertical(Hex(0x2C2C2F), Hex(0x0C0C0E)), Pen(Color.FromArgb(0xB0, 0, 0, 0), 1), window, 6, 6);
                var f = new Rect(window.X + 4, window.Y + 4, window.Width - 8, window.Height - 8);
                dc.PushClip(Frozen(new RectangleGeometry(f, 3, 3)));
                DrawMiniMeter(dc, f, face, theme.Glow, dome, i == 0 ? -6 : 16, domes);
                dc.Pop();
            }
        }
        picture.Freeze();
        return Frozen(new DrawingImage(picture));
    }

    /// <summary>
    /// A small meter filling <paramref name="r"/>: the face lit from below by its lamp, the scale with its red end, the
    /// needle at <paramref name="needle"/> degrees, and (with <paramref name="domes"/>) the dome over the needle's
    /// pivot, larger when it's the point.
    /// </summary>
    private static void DrawMiniMeter(DrawingContext dc, Rect r, FaceColors face, Color glow, Color dome, double needle, bool domes = true, bool bigDome = false)
    {
        dc.PushClip(Frozen(new RectangleGeometry(r)));
        dc.DrawRectangle(face.Background, null, r);
        double cx = r.X + r.Width / 2;
        dc.DrawEllipse(Frozen(new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(WithAlpha(glow, (byte)(255 * face.GlowAlpha)), 0),
                new GradientStop(WithAlpha(glow, (byte)(255 * face.GlowAlpha * 0.4)), 0.5),
                new GradientStop(WithAlpha(glow, 0), 1),
            },
        }), null, new Point(cx, r.Bottom), r.Width * 0.62, r.Height * 0.9);

        double radius = Math.Min(r.Height * 0.8, r.Width * 0.62);
        var pivot = new Point(cx, r.Bottom + r.Height * 0.1);
        double line = Math.Max(0.8, radius / 55);
        dc.DrawGeometry(null, Pen(face.Scale, line), Arc(pivot, radius, -42, 20));
        dc.DrawGeometry(null, Pen(face.Red, line * 2.6), Arc(pivot, radius + line * 1.3, 20, 42));
        if (radius > 30)
        {
            foreach (double a in new[] { -42.0, -30, -19, -10, -2, 6, 13, 20, 31, 42 })
                dc.DrawLine(Pen(a > 20 ? face.Red : face.Scale, line), OnArc(pivot, radius, a), OnArc(pivot, radius + radius * 0.09, a));
        }
        if (face.NeedleShadow > 0)
            dc.DrawLine(Pen(Color.FromArgb((byte)(255 * face.NeedleShadow), 0, 0, 0), line * 1.1), pivot + new Vector(line, line * 0.5),
                OnArc(pivot, radius * 1.04, needle) + new Vector(line, line * 0.5));
        dc.DrawLine(Pen(face.Needle, line * 1.1), pivot, OnArc(pivot, radius * 1.04, needle));
        if (!domes)
        {
            dc.Pop();
            return;
        }
        double domeX = radius * (bigDome ? 0.42 : 0.27), domeY = radius * (bigDome ? 0.32 : 0.2);
        dc.DrawEllipse(Frozen(new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.2), Center = new Point(0.5, 0.35), RadiusX = 0.62, RadiusY = 0.75,
            GradientStops =
            {
                new GradientStop(Mix(dome, Colors.White, 0.78), 0), new GradientStop(dome, 0.55),
                new GradientStop(Mix(dome, Colors.Black, 0.35), 1),
            },
        }), Pen(Mix(dome, Colors.Black, 0.45), line * 0.7), new Point(cx, r.Bottom + r.Height * 0.03), domeX, domeY);
        dc.Pop();
    }

    // ------------------------------------------------------------------ running

    private void UpdateRunning()
    {
        bool shown = IsLoaded && IsVisible;
        bool listen = shown && _isActive;
        if (listen && _lease == null)
        {
            _lease = AudioTap.Shared.Acquire();
            AudioTap.Shared.ReadLevels(); // throw away anything stale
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
            _lastFrame = _clock.Elapsed.TotalSeconds;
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
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastFrame, 0, 0.05);
        _lastFrame = now;

        if (_lease != null && AudioTap.Shared.ReadLevels() is { } levels)
        {
            _lastAudio = now;
            SetTargets(levels);
        }
        if (!_isActive || now - _lastAudio > 0.2) _target[0] = _target[1] = RestPosition;

        // Move the needles in small steps so the spring stays stable at any frame rate.
        int steps = Math.Max(1, (int)Math.Ceiling(dt / 0.004));
        double h = dt / steps;
        for (int s = 0; s < steps; s++)
        {
            for (int i = 0; i < 2; i++)
            {
                double acc = Omega * Omega * (_target[i] - _pos[i]) - 2 * Damping * Omega * _vel[i];
                _vel[i] += acc * h;
                _pos[i] += _vel[i] * h;
                // the end stops
                if (_pos[i] < RestPosition - 0.01 && _vel[i] < 0)
                {
                    _pos[i] = RestPosition - 0.01;
                    _vel[i] *= -0.25;
                }
                else if (_pos[i] > MaxPosition && _vel[i] > 0)
                {
                    _pos[i] = MaxPosition;
                    _vel[i] *= -0.25;
                }
            }
        }
        _lamp += ((_isActive ? 1 : 0) - _lamp) * Math.Min(1, dt * 4.5);

        // Every change makes Windows redraw the whole see-through radio window, so only draw 30 times a second
        // (the needles are slow, so that's smooth), on the same frames as the spectrum analyzer.
        if (DrawClock.Tick(e, ref _drawSlot))
        {
            Apply(now - Math.Max(_lastDrawn, now - 0.1), now);
            _lastDrawn = now;
        }

        bool settled = !_isActive && _lamp < 0.004 &&
                       Math.Abs(_pos[0] - RestPosition) < 0.002 && Math.Abs(_pos[1] - RestPosition) < 0.002 &&
                       Math.Abs(_vel[0]) < 0.002 && Math.Abs(_vel[1]) < 0.002 &&
                       _peak[0].Opacity <= 0 && _peak[1].Opacity <= 0;
        if (settled)
        {
            _lamp = 0;
            _pos[0] = _pos[1] = RestPosition;
            _vel[0] = _vel[1] = 0;
            Apply(0, now);
            StopRendering();
        }
    }

    private void SetTargets(AudioLevels levels)
    {
        double gain = GainSource?.Invoke() ?? 1;
        if (gain <= 1e-6)
        {
            _target[0] = _target[1] = RestPosition;
            return;
        }
        for (int i = 0; i < 2; i++)
        {
            double rms, reference;
            if (_toneMode) (rms, reference) = i == 0 ? (levels.Bass, BassReference) : (levels.Treble, TrebleReference);
            else (rms, reference) = (i == 0 ? levels.Left : levels.Right, StereoReference);
            double vu = 20 * Math.Log10(Math.Max(rms / gain, 1e-7)) - reference;
            _target[i] = Math.Clamp(PositionFor(vu), RestPosition, MaxPosition + 0.05);
            if (vu > PeakVu) _peakHold[i] = 0.25;
        }
    }

    private void Apply(double dt, double now)
    {
        for (int i = 0; i < 2; i++)
        {
            Update(_needleAngle[i], AngleFor(_pos[i]));
            double level = Math.Clamp(_pos[i], 0, 1);
            Update(_glow[i], _lamp * (0.68 + 0.32 * level));
            Update(_shade[i], (1 - _lamp) * 0.55);
            Update(_domeLit[i], _lamp);
            if (_peakHold[i] > 0)
            {
                _peakHold[i] -= dt;
                Update(_peak[i], 1);
            }
            else if (_peak[i].Opacity > 0) Update(_peak[i], Math.Max(0, _peak[i].Opacity - dt * 5));
        }
    }

    /// <summary>Changes only what visibly moved, so a still meter costs nothing to draw.</summary>
    private static void Update(RotateTransform rotate, double angle)
    {
        if (Math.Abs(rotate.Angle - angle) > 0.04) rotate.Angle = angle;
    }

    private static void Update(ContainerVisual visual, double opacity)
    {
        if (Math.Abs(visual.Opacity - opacity) > 0.004 || (opacity is 0 or 1 && visual.Opacity != opacity)) visual.Opacity = opacity;
    }

    // ------------------------------------------------------------------ geometry

    /// <summary>VU meters move in proportion to voltage, so the decibel marks bunch up at the low end.</summary>
    public static double PositionFor(double vu)
    {
        double v = Math.Pow(10, vu / 20);
        return (v - 0.1) / (Math.Pow(10, 3 / 20.0) - 0.1);
    }

    private static double AngleFor(double position) => (position - 0.5) * SweepDegrees;

    private Rect Face(int i)
    {
        var w = _windows[i];
        return new Rect(w.X + BezelWidth, w.Y + BezelWidth, w.Width - 2 * BezelWidth, w.Height - 2 * BezelWidth);
    }

    private Point Pivot(int i)
    {
        var f = Face(i);
        return new Point(f.X + f.Width / 2, f.Bottom + 6);
    }

    private Point PeakLed(int i)
    {
        var f = Face(i);
        return new Point(f.Right - 15, f.Bottom - 15);
    }

    private static Point OnArc(Point pivot, double radius, double degrees)
    {
        double a = degrees * Math.PI / 180;
        return new Point(pivot.X + radius * Math.Sin(a), pivot.Y - radius * Math.Cos(a));
    }

    private static Geometry Arc(Point pivot, double radius, double fromDegrees, double toDegrees)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(OnArc(pivot, radius, fromDegrees), false, false);
            ctx.ArcTo(OnArc(pivot, radius, toDegrees), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    private static Rect Inflated(Rect r, double by) => new(r.X - by, r.Y - by, r.Width + 2 * by, r.Height + 2 * by);
    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    // ------------------------------------------------------------------ drawing

    internal sealed record PlateColors(Color Top, Color Middle, Color Bottom, Color Label, bool Light);

    /// <summary>The keys on every unit: always dark, with light markings, whatever the panel is made of.</summary>
    internal static readonly Color KeyTop = Hex(0x3B3B40), KeyBottom = Hex(0x1E1E22), OwnKeyInk = Hex(0xC4C4CC);
    /// <summary>The symbols and labels on the keys: their own light gray, or the radio's text color when chosen.</summary>
    internal static Color KeyInk => RadioText.KeyInk ?? OwnKeyInk;

    private sealed record FaceColors(Brush Background, Color Scale, Color Red, Color Dim, Color Needle, double GlowAlpha, double NeedleShadow);

    /// <summary>The panel's colors: the chosen <see cref="PanelFinish"/>, or else the VU meter look's own metal.</summary>
    internal static PlateColors PlateFor(VuPlate plate) => PanelFinish.Current?.Plate ?? ThemePlate(plate);

    internal static PlateColors ThemePlate(VuPlate plate) => plate switch
    {
        VuPlate.Silver => new(Hex(0xF2F2F2), Hex(0xD9D9D9), Hex(0xC0C0C0), Hex(0x4A4A50), true),
        VuPlate.Violet => new(Hex(0x2D1A40), Hex(0x1D1029), Hex(0x120A1B), Hex(0xA98AC6), false),
        _ => new(Hex(0x2E2E31), Hex(0x1D1D20), Hex(0x131315), Hex(0x8E8E95), false),
    };

    private static FaceColors FaceFor(VuTheme t) => t.Face switch
    {
        VuFace.Amber => new(
            Frozen(new RadialGradientBrush
            {
                Center = new Point(0.5, 1.0), GradientOrigin = new Point(0.5, 1.0), RadiusX = 0.75, RadiusY = 1.25,
                GradientStops =
                {
                    new GradientStop(Hex(0xFFF6CF), 0), new GradientStop(Hex(0xFFCB62), 0.35),
                    new GradientStop(Hex(0xEF8F2C), 0.72), new GradientStop(Hex(0xA9521B), 1),
                },
            }),
            Hex(0x2A1404), Hex(0xB3170B), Hex(0x5C300E), Hex(0x1D1006), 0.4, 0.3),
        VuFace.White => new(Vertical(Hex(0xFBFBF9), Hex(0xE1E1DD)), Hex(0x1B1B1D), Hex(0xD3202E), Hex(0x5C5C60), Hex(0x141414), 0.42, 0.25),
        VuFace.Cream => new(Vertical(Hex(0xFBF2D8), Hex(0xE6D6AE)), Hex(0x22180B), Hex(0xBE2716), Hex(0x6D5A3A), Hex(0x17110A), 0.42, 0.25),
        _ => new(Vertical(Mix(Hex(0x27282B), t.Glow, 0.05), Mix(Hex(0x0B0C0E), t.Glow, 0.04)),
            Hex(0xEDEDED), Hex(0xFF4D4D), Hex(0x9C9C9C), Hex(0xF4F4F4), 0.55, 0),
    };

    /// <summary>
    /// Faces in a chosen color, shading a little toward the bottom. A light face takes dark markings and a needle with
    /// a shadow, like the white faces; a dark one takes light markings, like the dark faces.
    /// </summary>
    private static FaceColors FaceFrom(Color c)
    {
        double luminance = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        if (luminance > 0.5)
            return new(Vertical(Mix(c, Colors.White, 0.3), Mix(c, Colors.Black, 0.1)),
                Mix(c, Hex(0x141416), 0.92), Hex(0xD3202E), Mix(c, Hex(0x2A2A2E), 0.7), Hex(0x141414), 0.42, 0.25);
        return new(Vertical(Mix(c, Colors.White, 0.09), Mix(c, Colors.Black, 0.6)),
            Hex(0xEDEDED), Hex(0xFF4D4D), Hex(0x9C9C9C), Hex(0xF4F4F4), 0.55, 0);
    }

    private void RenderAll()
    {
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var part in VuColors.Parts) _painted[(int)part] = Shown(part);
        var (theme, face, dome) = Look(_themeKey, _painted, _albumColor);
        var plate = PlateFor(theme.Plate);

        using (var dc = _background.RenderOpen()) DrawBackground(dc, plate, face);
        using (var dc = _markings.RenderOpen())
        {
            for (int i = 0; i < 2; i++) DrawMarkings(dc, i, face);
        }
        for (int i = 0; i < 2; i++)
        {
            using (var dc = _glow[i].RenderOpen()) DrawGlow(dc, i, theme.Glow, face.GlowAlpha);
            using (var dc = _shade[i].RenderOpen()) dc.DrawRoundedRectangle(Brushes.Black, null, Face(i), 4, 4);
            using (var dc = _needle[i].RenderOpen()) DrawNeedle(dc, face);
            using (var dc = _domeLit[i].RenderOpen())
            {
                if (_domesOn) DrawDome(dc, i, dome, lit: true);
            }
            using (var dc = _peak[i].RenderOpen()) DrawLight(dc, PeakLed(i), Hex(0xFF3B30), 3.2);
        }
        using (var dc = _domes.RenderOpen())
        {
            if (_domesOn)
            {
                for (int i = 0; i < 2; i++) DrawDome(dc, i, dome, lit: false);
            }
        }
        using (var dc = _front.RenderOpen()) DrawFront(dc, theme);
        Apply(0, _clock.Elapsed.TotalSeconds);
    }

    private void DrawBackground(DrawingContext dc, PlateColors plate, FaceColors face)
    {
        // The metal between the meters counts as the meters too, so the Colors key stays while the pointer crosses it.
        // Apart, what's between them (the analyzer) has the pointer to itself.
        // Stacked, the metal between them counts too.
        if (StandApart && !_stacked)
        {
            foreach (var w in _windows) dc.DrawRectangle(Brushes.Transparent, null, w);
        }
        else dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, _width, _height));
        for (int i = 0; i < 2; i++) DrawMeter(dc, i, face);
        if (StandApart) return;

        // The mode button, with its name engraved underneath
        DrawButton(dc, ModeButton);
        var label = Brush(plate.Label);
        DrawCentered(dc, Text("MODE", 7.5, label, FontWeights.Bold), new Point(Center(ModeButton).X, ModeButton.Bottom + 9));
        DrawCentered(dc, Text(_toneMode ? "B / T" : "L / R", 7.5, Brush(KeyInk), FontWeights.Bold), Center(ModeButton));
    }

    /// <summary>A meter's window and its face; the scale is drawn over them (see <see cref="DrawMarkings"/>), above the visualizer.</summary>
    private void DrawMeter(DrawingContext dc, int i, FaceColors face)
    {
        var w = _windows[i];
        dc.DrawRoundedRectangle(Vertical(Hex(0x2C2C2F), Hex(0x0C0C0E)), Pen(Color.FromArgb(0xB0, 0, 0, 0), 1), w, 8, 8);
        dc.DrawRoundedRectangle(null, Pen(Color.FromArgb(0x16, 255, 255, 255), 1), Inflated(w, -1.5), 7, 7);
        dc.DrawRoundedRectangle(face.Background, null, Face(i), 4, 4);
    }

    /// <summary>A meter's scale, its marks and numbers, and its names.</summary>
    private void DrawMarkings(DrawingContext dc, int i, FaceColors face)
    {
        var f = Face(i);
        var p = Pivot(i);
        double zero = PositionFor(0);
        dc.DrawGeometry(null, Pen(face.Scale, 1.2), Arc(p, ScaleRadius, AngleFor(0), AngleFor(zero)));
        dc.DrawGeometry(null, Pen(face.Red, 4.5), Arc(p, ScaleRadius + 2.4, AngleFor(zero), AngleFor(1)));

        foreach (var (vu, major) in Ticks)
        {
            double a = AngleFor(PositionFor(vu));
            var color = vu > 0 ? face.Red : face.Scale;
            dc.DrawLine(Pen(color, major ? 1.4 : 1), OnArc(p, ScaleRadius, a), OnArc(p, ScaleRadius + (major ? 9 : 5), a));
        }
        foreach (var vu in new[] { -20, -10, -7, -5, -3, -2, -1, 0, 1, 2, 3 })
        {
            var color = vu > 0 ? face.Red : face.Scale;
            var text = Text(Math.Abs(vu).ToString(CultureInfo.InvariantCulture), 10, Brush(color), FontWeights.SemiBold);
            DrawCentered(dc, text, OnArc(p, ScaleRadius + 18, AngleFor(PositionFor(vu))));
        }
        DrawCentered(dc, Text("−", 12, Brush(face.Scale), FontWeights.SemiBold), OnArc(p, ScaleRadius + 18, AngleFor(-0.085)));
        DrawCentered(dc, Text("+", 12, Brush(face.Red), FontWeights.SemiBold), OnArc(p, ScaleRadius + 18, AngleFor(1.075)));
        DrawCentered(dc, Text("VU", 18, Brush(face.Scale), FontWeights.Bold), new Point(p.X, f.Bottom - 52));

        string channel = _toneMode ? (i == 0 ? "BASS" : "TREBLE") : (i == 0 ? "LEFT" : "RIGHT");
        DrawLeft(dc, Text(channel, 8, Brush(face.Dim), FontWeights.Bold), new Point(f.X + 12, f.Bottom - 15));
        var peak = Text("PEAK", 7.5, Brush(face.Dim), FontWeights.Bold);
        DrawLeft(dc, peak, new Point(PeakLed(i).X - 8 - peak.Width, f.Bottom - 15));
    }

    private static readonly (double Vu, bool Major)[] Ticks =
    {
        (-20, true), (-10, true), (-9, false), (-8, false), (-7, true), (-6, false), (-5, true), (-4, false),
        (-3, true), (-2, true), (-1, true), (0, true), (0.5, false), (1, true), (1.5, false), (2, true), (2.5, false), (3, true),
    };

    private void DrawGlow(DrawingContext dc, int i, Color glow, double alpha)
    {
        var f = Face(i);
        var brush = Frozen(new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(WithAlpha(glow, (byte)(255 * alpha)), 0),
                new GradientStop(WithAlpha(glow, (byte)(255 * alpha * 0.4)), 0.5),
                new GradientStop(WithAlpha(glow, 0), 1),
            },
        });
        dc.PushClip(Frozen(new RectangleGeometry(f, 4, 4)));
        dc.DrawEllipse(brush, null, new Point(f.X + f.Width / 2, f.Bottom + 4), 125, 100);
        dc.Pop();
    }

    private static void DrawNeedle(DrawingContext dc, FaceColors face)
    {
        // Drawn pointing straight up from the pivot; the needle's transform turns it and moves it into place.
        var shape = new StreamGeometry();
        using (var ctx = shape.Open())
        {
            ctx.BeginFigure(new Point(-1.3, 4), true, true);
            ctx.LineTo(new Point(1.3, 4), true, false);
            ctx.LineTo(new Point(0.45, -124), true, false);
            ctx.LineTo(new Point(-0.45, -124), true, false);
        }
        shape.Freeze();
        if (face.NeedleShadow > 0)
        {
            dc.PushTransform(new TranslateTransform(1.6, 0.8));
            dc.DrawGeometry(Brush(Color.FromArgb((byte)(255 * face.NeedleShadow), 0, 0, 0)), null, shape);
            dc.Pop();
        }
        dc.DrawGeometry(Brush(face.Needle), null, shape);
    }

    private void DrawDome(DrawingContext dc, int i, Color glow, bool lit)
    {
        // The lamp housing over the needle's pivot, in the lamps' color or one chosen for it.
        var f = Face(i);
        var c = new Point(f.X + f.Width / 2, f.Bottom + 5);
        dc.PushClip(Frozen(new RectangleGeometry(f, 4, 4)));
        if (lit)
        {
            dc.DrawEllipse(Frozen(new RadialGradientBrush
            {
                GradientStops = { new GradientStop(WithAlpha(glow, 0x90), 0), new GradientStop(WithAlpha(glow, 0), 1) },
            }), null, c, 62, 46);
            dc.DrawEllipse(Frozen(new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.2), Center = new Point(0.5, 0.35), RadiusX = 0.62, RadiusY = 0.75,
                GradientStops =
                {
                    new GradientStop(Mix(glow, Colors.White, 0.78), 0), new GradientStop(glow, 0.55),
                    new GradientStop(Mix(glow, Colors.Black, 0.35), 1),
                },
            }), Pen(Mix(glow, Colors.Black, 0.45), 1), c, 31, 23);
        }
        else
        {
            dc.DrawEllipse(Vertical(Mix(glow, Hex(0x2A2A2A), 0.72), Mix(glow, Hex(0x101010), 0.85)),
                Pen(Color.FromArgb(0x99, 0, 0, 0), 1), c, 31, 23);
        }
        dc.DrawEllipse(Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops = { new GradientStop(Color.FromArgb(0x70, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) },
        }), null, new Point(c.X, c.Y - 14), 17, 6);
        dc.Pop();
    }

    private void DrawFront(DrawingContext dc, VuTheme theme)
    {
        for (int i = 0; i < 2; i++)
        {
            var f = Face(i);
            dc.PushClip(Frozen(new RectangleGeometry(f, 4, 4)));
            // inner shadow along the edges, and a reflection across the glass
            dc.DrawRoundedRectangle(null, Pen(Color.FromArgb(0x90, 0, 0, 0), 3), f, 4, 4);
            dc.DrawRectangle(Vertical(Color.FromArgb(0x66, 0, 0, 0), Color.FromArgb(0, 0, 0, 0)), null, new Rect(f.X, f.Y, f.Width, 16));
            var glass = new StreamGeometry();
            using (var ctx = glass.Open())
            {
                ctx.BeginFigure(new Point(f.X, f.Y), true, true);
                ctx.LineTo(new Point(f.X + f.Width * 0.58, f.Y), true, false);
                ctx.LineTo(new Point(f.X + f.Width * 0.30, f.Bottom), true, false);
                ctx.LineTo(new Point(f.X, f.Bottom), true, false);
            }
            glass.Freeze();
            dc.DrawGeometry(Frozen(new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
                GradientStops = { new GradientStop(Color.FromArgb(0x1C, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) },
            }), null, glass);
            dc.Pop();
            DrawLens(dc, PeakLed(i), Hex(0xFF3B30));
        }
    }

    private static void DrawLens(DrawingContext dc, Point at, Color color, double radius = 3.4)
    {
        dc.DrawEllipse(Brush(Mix(color, Colors.Black, 0.74)), Pen(Color.FromArgb(0x90, 0, 0, 0), 0.8), at, radius, radius);
    }

    private static void DrawLight(DrawingContext dc, Point at, Color color, double radius)
    {
        dc.DrawEllipse(Frozen(new RadialGradientBrush
        {
            GradientStops = { new GradientStop(WithAlpha(color, 0x80), 0), new GradientStop(WithAlpha(color, 0), 1) },
        }), null, at, radius * 3.2, radius * 3.2);
        dc.DrawEllipse(Frozen(new RadialGradientBrush
        {
            GradientOrigin = new Point(0.4, 0.35),
            GradientStops = { new GradientStop(Mix(color, Colors.White, 0.6), 0), new GradientStop(color, 0.7), new GradientStop(Mix(color, Colors.Black, 0.2), 1) },
        }), null, at, radius, radius);
    }

    /// <summary>A key standing up off the panel.</summary>
    internal static void DrawButton(DrawingContext dc, Rect r)
    {
        dc.DrawRoundedRectangle(Vertical(KeyTop, KeyBottom), Pen(Color.FromArgb(0x8C, 0, 0, 0), 1), r, 4, 4);
        dc.DrawLine(Pen(Color.FromArgb(0x26, 255, 255, 255), 1), new Point(r.X + 3, r.Y + 1.5), new Point(r.Right - 3, r.Y + 1.5));
    }

    /// <summary>A key held down: a pixel lower, with no shadow, its face darkened and the light reversed.</summary>
    internal static void DrawButtonDown(DrawingContext dc, Rect r)
    {
        r.Offset(0, 1);
        dc.DrawRoundedRectangle(Vertical(Mix(KeyBottom, Colors.Black, 0.12), Mix(KeyTop, Colors.Black, 0.08)),
            Pen(Color.FromArgb(0x9C, 0, 0, 0), 1), r, 4, 4);
    }

    internal static void DrawScrew(DrawingContext dc, Point c, bool light, double angle)
    {
        dc.DrawEllipse(Frozen(new RadialGradientBrush
        {
            GradientOrigin = new Point(0.35, 0.3),
            GradientStops = light
                ? new GradientStopCollection { new GradientStop(Hex(0xFFFFFF), 0), new GradientStop(Hex(0xA8A8A8), 1) }
                : new GradientStopCollection { new GradientStop(Hex(0x77777C), 0), new GradientStop(Hex(0x26262A), 1) },
        }), Pen(Color.FromArgb(0x99, 0, 0, 0), 0.8), c, 4.2, 4.2);
        double a = angle * Math.PI / 180;
        var d = new Vector(Math.Cos(a) * 3, Math.Sin(a) * 3);
        dc.DrawLine(Pen(Color.FromArgb(0xB0, 0, 0, 0), 1.1), c - d, c + d);
    }

    // ------------------------------------------------------------------ helpers

    private FormattedText Text(string text, double size, Brush brush, FontWeight weight, string family = "Segoe UI") =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(family), FontStyles.Normal, weight, FontStretches.Normal), size, brush, null,
            TextFormattingMode.Ideal, _pixelsPerDip);

    /// <summary>Draws text with its capitals centered on a point.</summary>
    private static void DrawCentered(DrawingContext dc, FormattedText text, Point center) =>
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Baseline * 0.65));

    /// <summary>Draws text starting at a point, with its capitals centered vertically on it.</summary>
    private static void DrawLeft(DrawingContext dc, FormattedText text, Point at) =>
        dc.DrawText(text, new Point(at.X, at.Y - text.Baseline * 0.65));

    internal static Color Hex(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    internal static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    internal static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    /// <summary>The same hue at full brightness, so lamps lit in a dark album's color still glow.</summary>
    internal static Color Vivid(Color c)
    {
        int max = Math.Max(c.R, Math.Max(c.G, c.B));
        if (max < 8) return Color.FromRgb(0xFF, 0x7A, 0x45);
        double k = 255.0 / max;
        return Color.FromRgb((byte)Math.Min(255, c.R * k), (byte)Math.Min(255, c.G * k), (byte)Math.Min(255, c.B * k));
    }

    internal static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    internal static SolidColorBrush Brush(Color c) => Frozen(new SolidColorBrush(c));
    internal static Pen Pen(Color c, double thickness) => Frozen(new Pen(Brush(c), thickness));

    internal static LinearGradientBrush Vertical(Color top, Color bottom) => Frozen(new LinearGradientBrush(top, bottom, 90));
}

/// <summary>
/// The brushed-metal plate the VU meters sit in. The modern radio is built on one large plate, so the meters and the
/// radio read as a single unit. It takes the chosen <see cref="PanelFinish"/> (a metal or a wood), or else the
/// meters' theme (silver, black or violet).
/// </summary>
public sealed class BrushedPlate : FrameworkElement
{
    private string _themeKey = VuTheme.All[0].Key;

    public BrushedPlate()
    {
        // Drawn once and kept as a bitmap: the plate never changes while the radio plays.
        CacheMode = new BitmapCache { SnapsToDevicePixels = true };
        SnapsToDevicePixels = true;
        Loaded += (_, _) =>
        {
            PanelFinish.Changed -= OnFinishChanged;
            PanelFinish.Changed += OnFinishChanged;
            InvalidateVisual();
        };
        Unloaded += (_, _) => PanelFinish.Changed -= OnFinishChanged;
    }

    private void OnFinishChanged(object? sender, EventArgs e) => InvalidateVisual();

    public string ThemeKey
    {
        get => _themeKey;
        set
        {
            value = VuTheme.Find(value).Key;
            if (value == _themeKey) return;
            _themeKey = value;
            InvalidateVisual();
        }
    }

    /// <summary>True when the plate is light, so whatever sits on it needs dark text.</summary>
    public bool IsLight => VuMeterDeck.PlateFor(VuTheme.Find(_themeKey).Plate).Light;

    private double _cornerRadius = VuMeterDeck.WindowRadius;

    public double CornerRadius
    {
        get => _cornerRadius;
        set { if (_cornerRadius != value) { _cornerRadius = value; InvalidateVisual(); } }
    }

    /// <summary>Put a screw in each corner.</summary>
    public bool Screws { get; set; }

    private double _below;

    /// <summary>
    /// How far the plate goes on below its bottom edge, out of sight, with square bottom corners: the top of a taller
    /// plate, as the vintage radio's title bar is the top of the piece it lies on, shaded as that piece is.
    /// </summary>
    public double Below
    {
        get => _below;
        set { if (_below != value) { _below = value; InvalidateVisual(); } }
    }

    private bool _grooves;
    private Rect[] _units = Array.Empty<Rect>();

    /// <summary>Stamp a groove across the plate between each unit and the next, as if they were stacked.</summary>
    public bool Grooves
    {
        get => _grooves;
        set
        {
            if (_grooves == value) return;
            _grooves = value;
            InvalidateVisual();
        }
    }

    /// <summary>How far a piece's feet reach below it: the gap between one piece and the next, so they stand on it.</summary>
    public const double FootDrop = 9;

    /// <summary>The metal above and below a unit on a piece of its own.</summary>
    public const double PieceRim = 20;

    private bool _feet;

    /// <summary>
    /// The units stand on feet, as the vintage radio's pieces do: the plate is drawn as one piece for each unit (the
    /// title bar shares the top one), with a gap between them, and each piece has two feet that stand on the piece
    /// below (the lowest stands on the desk). The units' margins leave the gaps; see the modern radio.
    /// </summary>
    public bool Feet
    {
        get => _feet;
        set
        {
            if (_feet == value) return;
            _feet = value;
            InvalidateVisual();
        }
    }

    /// <summary>Where the units sit on the plate, in the plate's own coordinates, so the grooves can go between them.</summary>
    public IReadOnlyList<Rect> Units
    {
        get => _units;
        set
        {
            var units = value.OrderBy(u => u.Y).ToArray();
            static bool Near(Rect a, Rect b) => Math.Abs(a.X - b.X) < 0.5 && Math.Abs(a.Y - b.Y) < 0.5
                && Math.Abs(a.Width - b.Width) < 0.5 && Math.Abs(a.Height - b.Height) < 0.5;
            if (units.Length == _units.Length && units.Zip(_units).All(p => Near(p.First, p.Second))) return;
            _units = units;
            if (_grooves || _feet) InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    protected override void OnRender(DrawingContext dc)
    {
        var size = RenderSize;
        if (size.Width < 1 || size.Height < 1) return;
        var theme = VuTheme.Find(_themeKey);
        var all = new Rect(size);
        if (_feet && _units.Length > 0)
        {
            // The feet first, so the piece they hang from hides their tops. The pieces' shadow is the modern radio's
            // effect on the plate, like the vintage radio's pieces'.
            var pieces = Pieces(size);
            foreach (var piece in pieces) DrawFeet(dc, piece);
            foreach (var piece in pieces) Draw(dc, piece, theme, CornerRadius, Screws);
            return;
        }
        if (_below > 0)
        {
            // Drawn taller than it is and cut to its own size, so what goes on below it stays out of sight
            dc.PushClip(new RectangleGeometry(all));
            Draw(dc, new Rect(0, 0, size.Width, size.Height + _below), theme, CornerRadius, false);
            dc.Pop();
        }
        else Draw(dc, all, theme, CornerRadius, Screws);
        if (_grooves && _units.Length > 1) DrawGrooves(dc, all, VuMeterDeck.PlateFor(theme.Plate));
    }

    /// <summary>
    /// One piece for each unit, with the metal around it: a unit closer to the next than two rims and a foot shares
    /// the next one's piece (the title bar, on the top piece). The lowest piece leaves room below it for its feet.
    /// </summary>
    private List<Rect> Pieces(Size size)
    {
        var pieces = new List<Rect>();
        double top = 0;
        for (int i = 0; i < _units.Length; i++)
        {
            bool last = i == _units.Length - 1;
            if (!last && _units[i + 1].Top - _units[i].Bottom < 2 * PieceRim + FootDrop - 0.5) continue;
            double bottom = last ? size.Height - FootDrop : _units[i].Bottom + PieceRim;
            if (bottom - top >= 1) pieces.Add(new Rect(0, top, size.Width, bottom - top));
            if (!last) top = _units[i + 1].Top - PieceRim;
        }
        return pieces;
    }

    /// <summary>
    /// Two feet under a piece, like the vintage radio's: dark blocks rounded at the bottom, set in from each side,
    /// showing <see cref="FootDrop"/> below the piece. Under wood they're the vintage cabinet's dark brown, under metal
    /// or carbon fiber near black.
    /// </summary>
    private static void DrawFeet(DrawingContext dc, Rect piece)
    {
        const double width = 56, inset = 70, hidden = 8;
        Brush fill = PanelFinish.Current is { Kind: FinishKind.Wood }
            ? VuMeterDeck.Brush(Color.FromRgb(0x1E, 0x10, 0x09))
            : VuMeterDeck.Vertical(Color.FromRgb(0x1E, 0x1E, 0x22), Color.FromRgb(0x08, 0x08, 0x0A));
        foreach (double left in new[] { piece.Left + inset, piece.Right - inset - width })
            dc.DrawRoundedRectangle(fill, null, new Rect(left, piece.Bottom - hidden, width, hidden + FootDrop), 6, 6);
    }

    /// <summary>
    /// A groove stamped right across the plate, edge to edge, in the middle of the metal between each unit and the
    /// next: a dark floor, the upper wall in shadow and the lower one catching the light. It cuts through the plate's
    /// bevelled edges, so the units read as stacked.
    /// </summary>
    private void DrawGrooves(DrawingContext dc, Rect all, VuMeterDeck.PlateColors plate)
    {
        var floor = VuMeterDeck.Brush(Color.FromArgb(plate.Light ? (byte)0x26 : (byte)0x48, 0, 0, 0));
        var shade = VuMeterDeck.Pen(Color.FromArgb(plate.Light ? (byte)0x70 : (byte)0xA0, 0, 0, 0), 1);
        var light = VuMeterDeck.Pen(Color.FromArgb(plate.Light ? (byte)0xF0 : (byte)0x30, 255, 255, 255), 1);
        for (int i = 0; i + 1 < _units.Length; i++)
        {
            double y = Math.Round((_units[i].Bottom + _units[i + 1].Top) / 2);
            dc.DrawRectangle(floor, null, new Rect(all.Left, y - 2, all.Width, 4));
            dc.DrawLine(shade, new Point(all.Left, y - 1.5), new Point(all.Right, y - 1.5));
            dc.DrawLine(light, new Point(all.Left, y + 2.5), new Point(all.Right, y + 2.5));
        }
    }

    internal static void Draw(DrawingContext dc, Rect r, VuTheme theme, double radius, bool screws)
    {
        var plate = VuMeterDeck.PlateFor(theme.Plate);
        var finish = PanelFinish.Current;
        var shape = VuMeterDeck.Frozen(new RectangleGeometry(r, radius, radius));
        if (finish is { Kind: FinishKind.Wood or FinishKind.Carbon })
        {
            if (finish.Kind == FinishKind.Wood) DrawWood(dc, r, radius, shape, finish);
            else DrawCarbon(dc, r, radius, shape, finish);
            if (screws) DrawScrews(dc, r, plate);
            return;
        }
        else
        {
            dc.DrawGeometry(VuMeterDeck.Frozen(new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops = { new GradientStop(plate.Top, 0), new GradientStop(plate.Middle, 0.5), new GradientStop(plate.Bottom, 1) },
            }), null, shape);
        }

        dc.PushClip(shape);
        // Brushing: a fine random line on every row of pixels
        var rng = new Random(11);
        for (double y = r.Top + 0.5; y < r.Bottom; y += 1)
        {
            byte a = (byte)rng.Next(0, plate.Light ? 18 : 10);
            var c = rng.Next(2) == 0 ? Color.FromArgb(a, 255, 255, 255) : Color.FromArgb(a, 0, 0, 0);
            dc.DrawLine(VuMeterDeck.Pen(c, 1), new Point(r.Left, y), new Point(r.Right, y));
        }
        // A soft sheen across the metal
        dc.DrawGeometry(VuMeterDeck.Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.35),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(plate.Light ? (byte)0x30 : (byte)0x12, 255, 255, 255), 0.42),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.75),
            },
        }), null, shape);
        if (finish == null && theme.Plate == VuPlate.Violet)
        {
            // Synthwave: a neon haze rising from the bottom edge
            dc.DrawRectangle(VuMeterDeck.Frozen(new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops = { new GradientStop(VuMeterDeck.WithAlpha(theme.Lcd, 0), 0), new GradientStop(VuMeterDeck.WithAlpha(theme.Lcd, 0x2C), 1) },
            }), null, new Rect(r.Left, r.Bottom - 70, r.Width, 70));
        }
        dc.Pop();

        // Bevel: light along the top edge, dark along the bottom
        dc.DrawGeometry(null, VuMeterDeck.Pen(Color.FromArgb(plate.Light ? (byte)0xFF : (byte)0x26, 255, 255, 255), 1),
            VuMeterDeck.Frozen(new RectangleGeometry(new Rect(r.X + 0.5, r.Y + 0.5, r.Width - 1, r.Height - 1), radius - 0.5, radius - 0.5)));
        dc.DrawLine(VuMeterDeck.Pen(Color.FromArgb(0x60, 0, 0, 0), 1),
            new Point(r.Left + radius, r.Bottom - 0.5), new Point(r.Right - radius, r.Bottom - 0.5));

        if (screws) DrawScrews(dc, r, plate);
    }

    private static void DrawScrews(DrawingContext dc, Rect r, VuMeterDeck.PlateColors plate)
    {
        var screwRng = new Random(5);
        foreach (var p in new[] { new Point(r.Left + 10, r.Top + 10), new Point(r.Right - 10, r.Top + 10),
                                  new Point(r.Left + 10, r.Bottom - 10), new Point(r.Right - 10, r.Bottom - 10) })
            VuMeterDeck.DrawScrew(dc, p, plate.Light, screwRng.NextDouble() * 180);
    }

    /// <summary>
    /// A wooden panel, polished like the vintage radio's cabinet: the wood shading softly from corner to corner, a
    /// faint grain running almost level across it, a varnish shine along the top and a rim catching the light above
    /// and in shadow below. The grain is the same size and slant on every panel, whatever its size, as on the cabinet.
    /// </summary>
    private static void DrawWood(DrawingContext dc, Rect r, double radius, Geometry shape, PanelFinish wood)
    {
        Color light = wood.Top, main = wood.Middle, dark = wood.Bottom;
        dc.DrawGeometry(VuMeterDeck.Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(light, 0),
                new GradientStop(main, 0.38),
                new GradientStop(wood.Highlight ?? PanelFinish.Mix(main, light, 0.5), 0.62),
                new GradientStop(dark, 1),
            },
        }), null, shape);

        dc.PushClip(shape);
        // The grain: soft dark streaks and paler ones, in the wood's own dark on light woods. The cabinet's grain is
        // set relative to its 594 x 324 face, which stretches it nearly level; these steps are that grain in pixels.
        var streak = wood.Light ? PanelFinish.Mix(dark, Colors.Black, 0.5) : Colors.Black;
        dc.PushOpacity(0.16);
        dc.DrawRectangle(Grain(r, new Vector(2.72, 24.98),
            (streak, 0), (VuMeterDeck.WithAlpha(streak, 0), 0.35), (VuMeterDeck.WithAlpha(streak, 0x40), 0.6), (VuMeterDeck.WithAlpha(streak, 0), 1)), null, r);
        dc.Pop();
        var pale = Color.FromRgb(0xFF, 0xE0, 0xB0);
        dc.PushOpacity(0.10);
        dc.DrawRectangle(Grain(r, new Vector(-3.56, 62.04),
            (pale, 0), (VuMeterDeck.WithAlpha(pale, 0), 0.5), (Color.FromArgb(0, 0, 0, 0), 1)), null, r);
        dc.Pop();

        // Varnish: a shine across the top of the board, curving away at its lower corners like the cabinet's
        double shine = Math.Min(130, r.Height * 0.4);
        dc.DrawGeometry(VuMeterDeck.Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(wood.Light ? (byte)0x50 : (byte)0x3C, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
            },
        }), null, Shine(new Rect(r.X, r.Y, r.Width, shine), radius, 120 * shine / 130));
        dc.Pop();

        // The rim: lit along the top, in shadow along the bottom, as thick as the cabinet's
        var rim = VuMeterDeck.Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(wood.RimTop ?? PanelFinish.Mix(light, Colors.White, 0.2), 0),
                new GradientStop(wood.RimBottom ?? PanelFinish.Mix(dark, Colors.Black, 0.25), 1),
            },
        });
        dc.DrawGeometry(null, VuMeterDeck.Frozen(new Pen(rim, 3)),
            VuMeterDeck.Frozen(new RectangleGeometry(new Rect(r.X + 1.5, r.Y + 1.5, r.Width - 3, r.Height - 3), radius - 1.5, radius - 1.5)));
    }

    /// <summary>The width of one tow of the carbon fiber's weave, in the panel's own units: the same on every panel.</summary>
    private const double Tow = 4;

    /// <summary>
    /// Carbon fiber under a high-gloss clear coat, polished like the vintage radio's cabinet. The fiber is a 2 x 2
    /// twill weave of black tows: each passes over two tows and under two, a step further along on each row, so the
    /// weave runs in diagonal stripes. Each tow is shaded across its width like a bundle of fibers, with a narrow sheen
    /// down its middle, and darkens where it dips under the next; the tows running across catch more light than those
    /// running down. The sheen fades softly from corner to corner. The coat over it deepens toward the bottom and has
    /// the cabinet's varnish shine along the top and its rim, catching the light above and in shadow below.
    /// </summary>
    private static void DrawCarbon(DrawingContext dc, Rect r, double radius, Geometry shape, PanelFinish carbon)
    {
        Color side = carbon.Bottom, litAcross = carbon.Top, litDown = carbon.Middle;
        dc.DrawGeometry(VuMeterDeck.Brush(side), null, shape);
        dc.PushClip(shape);

        // Every tow is two cells long. A run starts where the cell before it (to the left, or above) runs the other way.
        var across = new StreamGeometry { FillRule = FillRule.Nonzero };
        var down = new StreamGeometry { FillRule = FillRule.Nonzero };
        var dips = new StreamGeometry { FillRule = FillRule.Nonzero };
        var deepDips = new StreamGeometry { FillRule = FillRule.Nonzero };
        int columns = (int)Math.Ceiling(r.Width / Tow) + 1, rows = (int)Math.Ceiling(r.Height / Tow) + 1;
        using (var a = across.Open())
        using (var d = down.Open())
        using (var u = dips.Open())
        using (var v = deepDips.Open())
        {
            for (int y = -1; y < rows; y++)
            {
                for (int x = -1; x < columns; x++)
                {
                    double left = r.X + x * Tow, top = r.Y + y * Tow;
                    if (Across(x, y))
                    {
                        if (Across(x - 1, y)) continue;
                        Box(a, new Rect(left, top, 2 * Tow, Tow));
                        // Where it dips under the next tow: dark right at the end, fading in a little way
                        Box(u, new Rect(left, top, 1.8, Tow));
                        Box(u, new Rect(left + 2 * Tow - 1.8, top, 1.8, Tow));
                        Box(v, new Rect(left, top, 0.8, Tow));
                        Box(v, new Rect(left + 2 * Tow - 0.8, top, 0.8, Tow));
                    }
                    else
                    {
                        if (!Across(x, y - 1)) continue;
                        Box(d, new Rect(left, top, Tow, 2 * Tow));
                        Box(u, new Rect(left, top, Tow, 1.8));
                        Box(u, new Rect(left, top + 2 * Tow - 1.8, Tow, 1.8));
                        Box(v, new Rect(left, top, Tow, 0.8));
                        Box(v, new Rect(left, top + 2 * Tow - 0.8, Tow, 0.8));
                    }
                }
            }
        }
        across.Freeze();
        down.Freeze();
        dips.Freeze();
        deepDips.Freeze();

        // The weave, then its sheen: strongest at the top left, fading softly toward the bottom right
        Weave(PanelFinish.Mix(side, litAcross, 0.30), PanelFinish.Mix(side, litDown, 0.18));
        dc.PushOpacityMask(VuMeterDeck.Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0xB0, 0, 0, 0), 0),
                new GradientStop(Color.FromArgb(0x50, 0, 0, 0), 0.5),
                new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 1),
            },
        }));
        Weave(PanelFinish.Mix(side, litAcross, 0.62), PanelFinish.Mix(side, litDown, 0.42));
        dc.Pop();

        // The clear coat: deeper toward the bottom, with the cabinet's varnish shine across the top, curving away at
        // its lower corners
        dc.DrawRectangle(VuMeterDeck.Vertical(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0x38, 0, 0, 0)), null, r);
        double shine = Math.Min(130, r.Height * 0.4);
        dc.DrawGeometry(VuMeterDeck.Vertical(Color.FromArgb(0x3C, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)), null,
            Shine(new Rect(r.X, r.Y, r.Width, shine), radius, 120 * shine / 130));
        dc.Pop();

        // The rim: catching the light softly along the top, in shadow along the bottom, as thick as the cabinet's
        var rim = VuMeterDeck.Vertical(PanelFinish.Mix(side, litDown, 0.85), PanelFinish.Mix(side, Colors.Black, 0.3));
        dc.DrawGeometry(null, VuMeterDeck.Frozen(new Pen(rim, 3)),
            VuMeterDeck.Frozen(new RectangleGeometry(new Rect(r.X + 1.5, r.Y + 1.5, r.Width - 3, r.Height - 3), radius - 1.5, radius - 1.5)));

        // The tows, each shaded across its width (the shading repeats every tow), darkening where they dip under
        void Weave(Color acrossShine, Color downShine)
        {
            dc.DrawGeometry(TowShading(new Point(0, r.Y), new Point(0, r.Y + Tow), acrossShine, side), null, across);
            dc.DrawGeometry(TowShading(new Point(r.X, 0), new Point(r.X + Tow, 0), downShine, side), null, down);
            dc.DrawGeometry(VuMeterDeck.Brush(Color.FromArgb(0x48, 0, 0, 0)), null, dips);
            dc.DrawGeometry(VuMeterDeck.Brush(Color.FromArgb(0x70, 0, 0, 0)), null, deepDips);
        }

        // 2 x 2 twill: on each row a tow runs across for two cells, then down for two, a cell further along each row
        static bool Across(int x, int y) => ((x + y) & 3) < 2;

        static void Box(StreamGeometryContext g, Rect b)
        {
            g.BeginFigure(b.TopLeft, isFilled: true, isClosed: true);
            g.PolyLineTo(new[] { b.TopRight, b.BottomRight, b.BottomLeft }, isStroked: false, isSmoothJoin: false);
        }

        // Dark at the tow's sides, rounding up to a narrow sheen down its middle
        static Brush TowShading(Point from, Point to, Color shine, Color side) => VuMeterDeck.Frozen(new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            SpreadMethod = GradientSpreadMethod.Repeat,
            StartPoint = from, EndPoint = to,
            GradientStops =
            {
                new GradientStop(side, 0),
                new GradientStop(PanelFinish.Mix(side, shine, 0.55), 0.24),
                new GradientStop(shine, 0.44),
                new GradientStop(shine, 0.56),
                new GradientStop(PanelFinish.Mix(side, shine, 0.55), 0.76),
                new GradientStop(side, 1),
            },
        });
    }

    /// <summary>
    /// The varnish's shine: rounded like the board at the top and curving away at the bottom, as the cabinet's is.
    /// Where the corners on a side need more than the side, they share it, as a Border's corners do.
    /// </summary>
    private static Geometry Shine(Rect r, double top, double bottom)
    {
        double share = Math.Min(1, r.Height / (top + bottom));
        double topY = top * share, bottomY = bottom * share;
        top = Math.Min(top, r.Width / 2);
        bottom = Math.Min(bottom, r.Width / 2);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(r.Left + top, r.Top), true, true);
            c.LineTo(new Point(r.Right - top, r.Top), false, false);
            c.ArcTo(new Point(r.Right, r.Top + topY), new Size(top, topY), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(r.Right, r.Bottom - bottomY), false, false);
            c.ArcTo(new Point(r.Right - bottom, r.Bottom), new Size(bottom, bottomY), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(r.Left + bottom, r.Bottom), false, false);
            c.ArcTo(new Point(r.Left, r.Bottom - bottomY), new Size(bottom, bottomY), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(r.Left, r.Top + topY), false, false);
            c.ArcTo(new Point(r.Left + top, r.Top), new Size(top, topY), 0, false, SweepDirection.Clockwise, false, false);
        }
        g.Freeze();
        return g;
    }

    /// <summary>Bands of grain repeating across the board, one band every <paramref name="step"/> pixels.</summary>
    private static Brush Grain(Rect r, Vector step, params (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            SpreadMethod = GradientSpreadMethod.Reflect,
            StartPoint = r.TopLeft,
            EndPoint = r.TopLeft + step,
        };
        foreach (var (color, offset) in stops) brush.GradientStops.Add(new GradientStop(color, offset));
        return VuMeterDeck.Frozen(brush);
    }
}
