using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static InternetRadio.Controls.VuMeterDeck;

namespace InternetRadio.Controls;

/// <summary>
/// The world map as a unit on the radio's panel, like the VU meters: the map in a dark window right across the unit.
/// While the pointer is over it, a column of bold symbols fades in along its right edge (each named in a tooltip):
/// + and − zoom in and out, the globe shows the whole world, the person and the dots show your stations or every
/// station with a location (the one showing in the accent color), and the key opens the key beside the radio (in the
/// accent color while it's open). On the map itself, scroll to zoom, drag to move, hover over a dot to see what's on
/// and click it to play.
/// </summary>
public sealed class MapDeck : FrameworkElement
{
    public const double DeckWidth = 600;
    public const double DeckHeight = 290;

    // ------------------------------------------------------------------ layout, in the deck's own units

    private static readonly Rect MapWindow = new(0, 0, DeckWidth, DeckHeight);
    private const double Inset = 5;
    private const double KeyColumn = DeckWidth - Inset - 21; // the symbols' center line, inside the map's right edge
    private static Rect KeyRect(double centerY) => new(KeyColumn - 18, centerY - 14, 36, 28);
    private static readonly Rect ZoomInKey = KeyRect(52);
    private static readonly Rect ZoomOutKey = KeyRect(82);
    private static readonly Rect WorldKey = KeyRect(122);
    private static readonly Rect MineKey = KeyRect(164);
    private static readonly Rect AllKey = KeyRect(194);
    private static readonly Rect LegendKey = KeyRect(236);
    /// <summary>How far the shade behind the symbols reaches in from the map's right edge.</summary>
    private const double ShadeWidth = 70;

    private enum Key { None, ZoomIn, ZoomOut, World, Mine, All, Legend }

    private static readonly (Key Key, Rect Rect, string Name)[] Keys =
    {
        (Key.ZoomIn, ZoomInKey, "Zoom in"), (Key.ZoomOut, ZoomOutKey, "Zoom out"), (Key.World, WorldKey, "Show the whole world"),
        (Key.Mine, MineKey, "Show your stations"), (Key.All, AllKey, "Show every station"), (Key.Legend, LegendKey, "Key"),
    };

    // ------------------------------------------------------------------ state

    private readonly VisualCollection _children;
    private readonly DrawingVisual _background = new();
    private readonly DrawingVisual _keys = new InertVisual();
    private readonly DrawingVisual _glass = new InertVisual();
    private readonly DrawingVisual _shade = new InertVisual();
    /// <summary>
    /// A clear area over each symbol that takes the mouse while they show, with the symbol's name as its tooltip (one
    /// element each, so Windows' tooltip timing sees the pointer arrive on it).
    /// </summary>
    private readonly Dictionary<FrameworkElement, Key> _hits = new();
    private readonly DispatcherTimer _fade = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private string _plateKey = VuTheme.All[0].Key;
    private bool _showsAll = true;
    private bool _keyOpen;
    private Key _pressed, _hot;
    /// <summary>How far the symbols have faded in (0 hidden, 1 shown), and where they're heading.</summary>
    private double _shown, _target;

    public MapDeck()
    {
        Map = new WorldMap { Ink = Brushes.White, Compact = true };
        Map.SetResourceReference(WorldMap.AccentProperty, "AccentFillColorDefaultBrush");
        _children = new VisualCollection(this) { _background, Map, _glass, _shade, _keys };
        foreach (var (key, _, name) in Keys)
        {
            var hit = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = name, IsHitTestVisible = false };
            System.Windows.Automation.AutomationProperties.SetName(hit, name);
            _hits.Add(hit, key);
            _children.Add(hit);
        }
        Map.Clip = Frozen(new RectangleGeometry(new Rect(0, 0, MapWindow.Width - 2 * Inset, MapWindow.Height - 2 * Inset), 4, 4));
        _keys.Opacity = _shade.Opacity = 0;
        _fade.Tick += (_, _) => FadeStep();
        // The accent the lit symbols take comes from the map
        DependencyPropertyDescriptor.FromProperty(WorldMap.AccentProperty, typeof(WorldMap))
            .AddValueChanged(Map, (_, _) => { if (IsLoaded) DrawKeys(); });
        Loaded += (_, _) =>
        {
            PanelFinish.Changed -= OnFinishChanged;
            PanelFinish.Changed += OnFinishChanged;
            // The keys take the radio's text color when it's chosen for them
            RadioText.KeyInkChanged -= OnFinishChanged;
            RadioText.KeyInkChanged += OnFinishChanged;
            RenderAll();
        };
        Unloaded += (_, _) =>
        {
            PanelFinish.Changed -= OnFinishChanged;
            RadioText.KeyInkChanged -= OnFinishChanged;
        };
        Cursor = null;
    }

    private void OnFinishChanged(object? sender, EventArgs e) => RenderAll();

    /// <summary>The map in the window.</summary>
    public WorldMap Map { get; }

    /// <summary>MINE or ALL was pressed: true for every station.</summary>
    public event EventHandler<bool>? SourceClicked;

    /// <summary>KEY was pressed.</summary>
    public event EventHandler? KeyClicked;

    /// <summary>The key is open (the host shows it, beside the radio): KEY's lamp is lit.</summary>
    public bool KeyOpen
    {
        get => _keyOpen;
        set
        {
            if (_keyOpen == value) return;
            _keyOpen = value;
            if (IsLoaded) DrawKeys();
            KeyOpenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary><see cref="KeyOpen"/> changed.</summary>
    public event EventHandler? KeyOpenChanged;

    /// <summary>The metal (one of <see cref="VuTheme.All"/>), so the keys and labels match the radio.</summary>
    public string PlateKey
    {
        get => _plateKey;
        set
        {
            if (_plateKey == value) return;
            _plateKey = value;
            if (IsLoaded) RenderAll();
        }
    }

    /// <summary>Lights ALL (every station) or MINE (your stations).</summary>
    public bool ShowsAll
    {
        get => _showsAll;
        set
        {
            if (_showsAll == value) return;
            _showsAll = value;
            if (IsLoaded) DrawKeys();
        }
    }

    // ------------------------------------------------------------------ layout

    protected override Size MeasureOverride(Size availableSize)
    {
        Map.Measure(new Size(MapWindow.Width - 2 * Inset, MapWindow.Height - 2 * Inset));
        foreach (var (hit, key) in _hits) hit.Measure(RectOf(key).Size);
        return new Size(DeckWidth, DeckHeight);
    }

    private static Rect RectOf(Key key) => Keys.First(k => k.Key == key).Rect;

    protected override Size ArrangeOverride(Size finalSize)
    {
        Map.Arrange(new Rect(MapWindow.X + Inset, MapWindow.Y + Inset, MapWindow.Width - 2 * Inset, MapWindow.Height - 2 * Inset));
        foreach (var (hit, key) in _hits) hit.Arrange(RectOf(key));
        return new Size(DeckWidth, DeckHeight);
    }

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];

    // The symbols' clear areas take the mouse while they show; the rest of the plate lets it through so the radio can
    // be dragged by it.
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

    // ------------------------------------------------------------------ the symbols fade in while the pointer is over the map

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        FadeTo(1);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHot(Key.None);
        if (_pressed == Key.None) FadeTo(0);
    }

    private void FadeTo(double target)
    {
        _target = target;
        // Shown, they take the mouse at once; hidden, they let it through to the map again
        foreach (var hit in _hits.Keys) hit.IsHitTestVisible = target > 0;
        if (target > 0) DrawKeys();
        if (_shown != target) _fade.Start();
    }

    private void FadeStep()
    {
        // In quickly, out a little slower
        double step = _target > _shown ? 0.16 : 0.08;
        _shown = _target > _shown ? Math.Min(_target, _shown + step) : Math.Max(_target, _shown - step);
        _keys.Opacity = _shade.Opacity = _shown;
        if (_shown != _target) return;
        _fade.Stop();
        if (_shown == 0) DrawKeys();
    }

    private void SetHot(Key key)
    {
        if (_hot == key) return;
        _hot = key;
        DrawKeys();
    }

    // ------------------------------------------------------------------ keys

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var key = KeyAt(e.GetPosition(this));
        if (key == Key.None || _target == 0) return;
        e.Handled = true;
        _pressed = key;
        CaptureMouse();
        DrawKeys();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_pressed == Key.None) return;
        var key = _pressed;
        _pressed = Key.None;
        if (IsMouseCaptured) ReleaseMouseCapture();
        DrawKeys();
        e.Handled = true;
        if (!IsMouseOver) FadeTo(0);
        if (KeyAt(e.GetPosition(this)) != key) return;
        switch (key)
        {
            case Key.ZoomIn: Map.ZoomBy(1.8); break;
            case Key.ZoomOut: Map.ZoomBy(1 / 1.8); break;
            case Key.World: Map.FitWorld(); break;
            case Key.Mine: SourceClicked?.Invoke(this, false); break;
            case Key.All: SourceClicked?.Invoke(this, true); break;
            case Key.Legend: KeyClicked?.Invoke(this, EventArgs.Empty); break;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_pressed == Key.None) return;
        _pressed = Key.None;
        DrawKeys();
        if (!IsMouseOver) FadeTo(0);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // Over a symbol's area it lights; over the map itself it's the map's to say (its dots, or dragging)
        SetHot(e.OriginalSource is FrameworkElement fe && _hits.TryGetValue(fe, out var key) ? key : Key.None);
    }

    private static Key KeyAt(Point p)
    {
        foreach (var (key, rect, _) in Keys)
            if (rect.Contains(p)) return key;
        return Key.None;
    }

    // ------------------------------------------------------------------ drawing

    private void RenderAll()
    {
        using (var dc = _background.RenderOpen())
        {
            // The map window: framed like the meter windows
            dc.DrawRoundedRectangle(Vertical(Hex(0x2C2C2F), Hex(0x0C0C0E)), Pen(Color.FromArgb(0xB0, 0, 0, 0), 1), MapWindow, WindowRadius, WindowRadius);
            dc.DrawRoundedRectangle(null, Pen(Color.FromArgb(0x16, 255, 255, 255), 1),
                new Rect(MapWindow.X + 1.5, MapWindow.Y + 1.5, MapWindow.Width - 3, MapWindow.Height - 3), 7, 7);
            dc.DrawRoundedRectangle(Brush(Hex(0x0E151C)), null,
                new Rect(MapWindow.X + Inset, MapWindow.Y + Inset, MapWindow.Width - 2 * Inset, MapWindow.Height - 2 * Inset), 4, 4);
        }
        using (var dc = _shade.RenderOpen())
        {
            // A soft shade along the map's right edge, so the symbols read over the dots
            double right = MapWindow.Right - Inset;
            var shade = new Rect(right - ShadeWidth, MapWindow.Y + Inset, ShadeWidth, MapWindow.Height - 2 * Inset);
            dc.PushClip(Frozen(new RectangleGeometry(new Rect(MapWindow.X + Inset, MapWindow.Y + Inset, MapWindow.Width - 2 * Inset, MapWindow.Height - 2 * Inset), 4, 4)));
            dc.DrawRectangle(Frozen(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0x8C, 0, 0, 0), 0)), null, shade);
            dc.Pop();
        }
        using (var dc = _glass.RenderOpen())
        {
            // A faint shine across the top of the window, as on the meters' glass
            var shine = new Rect(MapWindow.X + Inset, MapWindow.Y + Inset, MapWindow.Width - 2 * Inset, 34);
            dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Color.FromArgb(0x14, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90)), null, shine, 4, 4);
        }
        DrawKeys();
    }

    /// <summary>
    /// The symbols: bold, light on a dark halo so they read over the map, with no keys round them. The one under the
    /// pointer is brighter, a pressed one sinks a little, and what's on (your stations or every station, and the key
    /// while it's open) is in the accent color.
    /// </summary>
    private void DrawKeys()
    {
        using var dc = _keys.RenderOpen();
        if (_target == 0 && _shown == 0) return; // hidden: nothing to draw
        var accent = Map.Accent ?? Brush(Hex(0x4FC3F7));
        foreach (var (key, rect, _) in Keys)
        {
            bool down = _pressed == key;
            var c = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2 + (down ? 1 : 0));
            bool lit = key switch
            {
                Key.Mine => !_showsAll,
                Key.All => _showsAll,
                Key.Legend => _keyOpen,
                _ => false,
            };
            bool dim = key is Key.Mine or Key.All && !lit;
            Brush ink = lit ? accent : Brush(Color.FromArgb((byte)(down || _hot == key ? 0xFF : dim ? 0x8C : 0xE0), 255, 255, 255));
            if (lit && _hot == key) ink = Brighter(accent);
            DrawSymbol(dc, key, c, ink);
        }
    }

    private static Brush Brighter(Brush accent) =>
        accent is SolidColorBrush s ? Brush(Mix(s.Color, Colors.White, 0.3)) : accent;

    private const double Stroke = 2.4; // bold

    private static void DrawSymbol(DrawingContext dc, Key key, Point c, Brush ink)
    {
        var strokes = new GeometryGroup();
        var fills = new GeometryGroup();
        switch (key)
        {
            case Key.ZoomIn:
                strokes.Children.Add(new LineGeometry(new Point(c.X - 6.5, c.Y), new Point(c.X + 6.5, c.Y)));
                strokes.Children.Add(new LineGeometry(new Point(c.X, c.Y - 6.5), new Point(c.X, c.Y + 6.5)));
                break;
            case Key.ZoomOut:
                strokes.Children.Add(new LineGeometry(new Point(c.X - 6.5, c.Y), new Point(c.X + 6.5, c.Y)));
                break;
            case Key.World:
                strokes.Children.Add(new EllipseGeometry(c, 8, 8));
                strokes.Children.Add(new EllipseGeometry(c, 3.4, 8));
                strokes.Children.Add(new LineGeometry(new Point(c.X - 8, c.Y), new Point(c.X + 8, c.Y)));
                break;
            case Key.Mine:
                // A person: your own stations
                strokes.Children.Add(new EllipseGeometry(new Point(c.X, c.Y - 3.8), 3.1, 3.1));
                var shoulders = new StreamGeometry();
                using (var g = shoulders.Open())
                {
                    g.BeginFigure(new Point(c.X - 6.8, c.Y + 7.4), false, false);
                    g.BezierTo(new Point(c.X - 6, c.Y + 1.6), new Point(c.X + 6, c.Y + 1.6), new Point(c.X + 6.8, c.Y + 7.4), true, true);
                }
                strokes.Children.Add(shoulders);
                break;
            case Key.All:
                // A scatter of dots, like the map's: every station
                foreach (var (dx, dy) in new[] { (-5.6, -4.6), (1.4, -6.4), (6.2, -1.6), (-1.6, 0.4), (-6.4, 4.6), (3.4, 5.4) })
                    fills.Children.Add(new EllipseGeometry(new Point(c.X + dx, c.Y + dy), 2, 2));
                break;
            case Key.Legend:
                // A little key: three dots, each with its line
                for (int row = -1; row <= 1; row++)
                {
                    double y = c.Y + row * 5.4;
                    fills.Children.Add(new EllipseGeometry(new Point(c.X - 6, y), 1.8, 1.8));
                    strokes.Children.Add(new LineGeometry(new Point(c.X - 2, y), new Point(c.X + 7.5, y)));
                }
                break;
        }
        var halo = new Pen(Brush(Color.FromArgb(0x9A, 0, 0, 0)), Stroke + 3.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        halo.Freeze();
        var pen = new Pen(ink, Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (pen.CanFreeze) pen.Freeze();
        if (strokes.Children.Count > 0) dc.DrawGeometry(null, halo, strokes);
        if (fills.Children.Count > 0) dc.DrawGeometry(null, halo, fills);
        if (strokes.Children.Count > 0) dc.DrawGeometry(null, pen, strokes);
        if (fills.Children.Count > 0) dc.DrawGeometry(ink, null, fills);
    }

    /// <summary>A drawing that's only for show: the mouse goes through it to the map under it.</summary>
    private sealed class InertVisual : DrawingVisual
    {
        protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
        protected override GeometryHitTestResult? HitTestCore(GeometryHitTestParameters hitTestParameters) => null;
    }
}
