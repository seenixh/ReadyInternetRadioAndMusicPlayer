using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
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
/// middle, or the two stereo channels side by side or one above the other). Everything that doesn't move is drawn
/// once and kept as a bitmap; for most looks each frame only changes a clip that reveals the lit bars.
/// </summary>
public sealed class SpectrumDeck : FrameworkElement
{
    public const double DeckWidth = 600;
    public const double DeckHeight = 128;
    public const string AlbumKey = "Album";

    public static IReadOnlyList<SpectrumOption> Looks { get; } = new SpectrumOption[]
    {
        new("Led", "Hi-fi LED"),
        new("Rainbow", "Rainbow"),
        new("Arcade", "Arcade"),
        new("Lines", "Fine lines"),
        new("Mountain", "Mountain"),
        new("Acrylic", "Acrylic"),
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
    private static readonly Rect WindowRect = new(0, 0, DeckWidth, DeckHeight);
    private const double BezelWidth = 6;
    private static readonly Rect FaceRect = new(BezelWidth, BezelWidth, DeckWidth - 2 * BezelWidth, DeckHeight - 2 * BezelWidth);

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
    private readonly Geometry _faceClip = Frozen(new RectangleGeometry(FaceRect, 4, 4));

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

        Loaded += (_, _) =>
        {
            RenderAll();
            UpdateRunning();
        };
        Unloaded += (_, _) => UpdateRunning();
        IsVisibleChanged += (_, _) => UpdateRunning();
        RenderAll();
    }

    /// <summary>Someone clicked the right half of the display: they want the next look.</summary>
    public event EventHandler? LookClicked;

    /// <summary>Someone clicked the left half of the display: they want the next pattern.</summary>
    public event EventHandler? PatternClicked;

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
            RenderAll();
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

    /// <summary>The album cover's color, used by the "Album colors" look.</summary>
    public Color AlbumColor
    {
        get => _albumColor;
        set
        {
            if (value == _albumColor) return;
            _albumColor = value;
            if (_lookKey == AlbumKey) RenderAll();
        }
    }

    // ------------------------------------------------------------------ element plumbing

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];
    protected override Size MeasureOverride(Size availableSize) => new(DeckWidth, DeckHeight);
    protected override Size ArrangeOverride(Size finalSize) => new(DeckWidth, DeckHeight);

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RenderAll();
    }

    /// <summary>Clicks on the right half change the look; clicks on the left half change the pattern.</summary>
    private static bool IsLookSide(Point p) => p.X >= DeckWidth / 2;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (WindowRect.Contains(p))
        {
            (IsLookSide(p) ? LookClicked : PatternClicked)?.Invoke(this, EventArgs.Empty);
            e.Handled = true; // a click here changes the display rather than dragging the radio
        }
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        string? tip = !WindowRect.Contains(p) ? null
            : IsLookSide(p) ? $"Click for the next look (now {FindLook(_lookKey).Name})"
            : $"Click for the next pattern (now {FindPattern(_patternKey).Name.ToLowerInvariant()})";
        Cursor = tip != null ? Cursors.Hand : null;
        if (!Equals(ToolTip, tip)) ToolTip = tip;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Cursor = null;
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
        if (!_isActive || gain <= 1e-6 || now - _lastAudio > 0.25)
        {
            Array.Clear(_targetUp);
            Array.Clear(_targetDown);
        }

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

        _layout = new SpectrumLayout(_design, pattern, FaceRect, _bands.Centers, _albumColor, _pixelsPerDip);
        _design.Prepare(_layout);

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
        using (var dc = _front.RenderOpen())
        {
            dc.PushClip(_faceClip);
            _design.DrawGlass(dc, _layout);
            dc.Pop();
        }
        DrawNow(advance: false);
        if (IsLoaded && IsVisible && !_rendering) UpdateRunning();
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

    private static void DrawWindow(DrawingContext dc)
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
        if (!IsLoaded || !IsVisible) return;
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

    public SpectrumLayout(SpectrumDesign design, string pattern, Rect face, double[] centers, Color accent, double pixelsPerDip)
    {
        _centers = centers;
        Pattern = pattern;
        Face = face;
        Accent = accent;
        PixelsPerDip = pixelsPerDip;
        var pad = design.PaddingFor(pattern);
        Area = new Rect(face.X + pad.Left, face.Y + pad.Top, face.Width - pad.Left - pad.Right, face.Height - pad.Top - pad.Bottom);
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
            Segments = design.Segments / 2;
        }
        else if (design.Reflection > 0)
        {
            Reflect = design.Reflection;
            UpBase = Area.Top + (Area.Height - 2) / (1 + Reflect);
            DownBase = UpBase + 2;
            Up = UpBase - Area.Top;
            Down = Up * Reflect;
            Segments = design.Segments;
        }
        else
        {
            UpBase = DownBase = Area.Bottom;
            Up = Area.Height;
            Segments = design.Segments;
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
