using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using static InternetRadio.Controls.VuMeterDeck;

namespace InternetRadio.Controls;

/// <summary>
/// The world map as a unit on the radio's panel, like the VU meters: the map in a dark window, and a column of keys
/// beside it. ZOOM + and − zoom in and out, WORLD shows the whole world, MINE and ALL pick your stations or every
/// station with a location. On the map itself, scroll to zoom, drag to move, hover over a dot to see what's on and
/// click it to play.
/// </summary>
public sealed class MapDeck : FrameworkElement
{
    public const double DeckWidth = 600;
    public const double DeckHeight = 290;

    // ------------------------------------------------------------------ layout, in the deck's own units

    private static readonly Rect MapWindow = new(0, 0, 548, DeckHeight);
    private const double Inset = 5;
    private const double KeyColumn = 578; // the keys' center line
    private static readonly Rect ZoomInKey = new(558, 24, 40, 26);
    private static readonly Rect ZoomOutKey = new(558, 58, 40, 26);
    private static readonly Rect WorldKey = new(558, 118, 40, 26);
    private static readonly Rect MineKey = new(558, 190, 40, 26);
    private static readonly Rect AllKey = new(558, 224, 40, 26);
    private static readonly Color Lamp = Hex(0x46EE68);

    private enum Key { None, ZoomIn, ZoomOut, World, Mine, All }

    private static readonly (Key Key, Rect Rect)[] Keys =
    {
        (Key.ZoomIn, ZoomInKey), (Key.ZoomOut, ZoomOutKey), (Key.World, WorldKey), (Key.Mine, MineKey), (Key.All, AllKey),
    };

    // ------------------------------------------------------------------ state

    private readonly VisualCollection _children;
    private readonly DrawingVisual _background = new();
    private readonly DrawingVisual _keys = new();
    private readonly DrawingVisual _glass = new();
    private string _plateKey = VuTheme.All[0].Key;
    private bool _showsAll = true;
    private Key _pressed;
    private double _pixelsPerDip = 1;

    public MapDeck()
    {
        Map = new WorldMap { Ink = Brushes.White, Compact = true };
        Map.SetResourceReference(WorldMap.AccentProperty, "AccentFillColorDefaultBrush");
        _children = new VisualCollection(this) { _background, Map, _glass, _keys };
        Map.Clip = Frozen(new RectangleGeometry(new Rect(0, 0, MapWindow.Width - 2 * Inset, MapWindow.Height - 2 * Inset), 4, 4));
        Loaded += (_, _) =>
        {
            PanelFinish.Changed -= OnFinishChanged;
            PanelFinish.Changed += OnFinishChanged;
            RenderAll();
        };
        Unloaded += (_, _) => PanelFinish.Changed -= OnFinishChanged;
        Cursor = null;
    }

    private void OnFinishChanged(object? sender, EventArgs e) => RenderAll();

    /// <summary>The map in the window.</summary>
    public WorldMap Map { get; }

    /// <summary>MINE or ALL was pressed: true for every station.</summary>
    public event EventHandler<bool>? SourceClicked;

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
        return new Size(DeckWidth, DeckHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Map.Arrange(new Rect(MapWindow.X + Inset, MapWindow.Y + Inset, MapWindow.Width - 2 * Inset, MapWindow.Height - 2 * Inset));
        return new Size(DeckWidth, DeckHeight);
    }

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
    {
        // The keys take the mouse; the rest of the plate lets it through so the radio can be dragged by it
        var p = hitTestParameters.HitPoint;
        return Keys.Any(k => k.Rect.Contains(p)) ? new PointHitTestResult(this, p) : null;
    }

    // ------------------------------------------------------------------ keys

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var key = KeyAt(e.GetPosition(this));
        if (key == Key.None) return;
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
        if (KeyAt(e.GetPosition(this)) != key) return;
        switch (key)
        {
            case Key.ZoomIn: Map.ZoomBy(1.8); break;
            case Key.ZoomOut: Map.ZoomBy(1 / 1.8); break;
            case Key.World: Map.FitWorld(); break;
            case Key.Mine: SourceClicked?.Invoke(this, false); break;
            case Key.All: SourceClicked?.Invoke(this, true); break;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_pressed == Key.None) return;
        _pressed = Key.None;
        DrawKeys();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = KeyAt(e.GetPosition(this)) != Key.None ? Cursors.Hand : null;
    }

    private static Key KeyAt(Point p)
    {
        foreach (var (key, rect) in Keys)
            if (rect.Contains(p)) return key;
        return Key.None;
    }

    // ------------------------------------------------------------------ drawing

    private PlateColors Plate => PlateFor(VuTheme.Find(_plateKey).Plate);

    private void RenderAll()
    {
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var plate = Plate;
        using (var dc = _background.RenderOpen())
        {
            // The map window: framed like the meter windows
            dc.DrawRoundedRectangle(Vertical(Hex(0x2C2C2F), Hex(0x0C0C0E)), Pen(Color.FromArgb(0xB0, 0, 0, 0), 1), MapWindow, WindowRadius, WindowRadius);
            dc.DrawRoundedRectangle(null, Pen(Color.FromArgb(0x16, 255, 255, 255), 1),
                new Rect(MapWindow.X + 1.5, MapWindow.Y + 1.5, MapWindow.Width - 3, MapWindow.Height - 3), 7, 7);
            dc.DrawRoundedRectangle(Brush(Hex(0x0E151C)), null,
                new Rect(MapWindow.X + Inset, MapWindow.Y + Inset, MapWindow.Width - 2 * Inset, MapWindow.Height - 2 * Inset), 4, 4);

            // Engraved labels over the keys
            var label = Brush(plate.Label);
            DrawCentered(dc, Text("ZOOM", 7.5, label), new Point(KeyColumn, ZoomInKey.Y - 9));
            DrawCentered(dc, Text("WORLD", 7.5, label), new Point(KeyColumn, WorldKey.Y - 9));
            DrawCentered(dc, Text("SHOW", 7.5, label), new Point(KeyColumn, MineKey.Y - 9));
        }
        using (var dc = _glass.RenderOpen())
        {
            // A faint shine across the top of the window, as on the meters' glass
            var shine = new Rect(MapWindow.X + Inset, MapWindow.Y + Inset, MapWindow.Width - 2 * Inset, 34);
            dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Color.FromArgb(0x14, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90)), null, shine, 4, 4);
        }
        DrawKeys();
    }

    private void DrawKeys()
    {
        var plate = Plate;
        var ink = Brush(plate.Light ? Hex(0x2E2E34) : Hex(0xC4C4CC));
        using var dc = _keys.RenderOpen();
        foreach (var (key, rect) in Keys)
        {
            bool down = _pressed == key;
            DrawKey(dc, rect, plate, down);
            var r = rect;
            if (down) r.Offset(0, 1);
            var c = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            switch (key)
            {
                case Key.ZoomIn:
                    dc.DrawRectangle(ink, null, new Rect(c.X - 5, c.Y - 0.8, 10, 1.6));
                    dc.DrawRectangle(ink, null, new Rect(c.X - 0.8, c.Y - 5, 1.6, 10));
                    break;
                case Key.ZoomOut:
                    dc.DrawRectangle(ink, null, new Rect(c.X - 5, c.Y - 0.8, 10, 1.6));
                    break;
                case Key.World:
                    var pen = new Pen(ink, 1.1);
                    pen.Freeze();
                    dc.DrawEllipse(null, pen, c, 7, 7);
                    dc.DrawEllipse(null, pen, c, 3, 7);
                    dc.DrawLine(pen, new Point(c.X - 7, c.Y), new Point(c.X + 7, c.Y));
                    break;
                case Key.Mine:
                case Key.All:
                    bool lit = key == Key.All ? _showsAll : !_showsAll;
                    DrawLamp(dc, new Point(r.X + 9, c.Y), lit);
                    var text = Text(key == Key.All ? "ALL" : "MINE", 7.5, ink);
                    dc.DrawText(text, new Point(r.X + 16 + (r.Width - 18 - text.Width) / 2, c.Y - text.Baseline * 0.65));
                    break;
            }
        }
    }

    private static void DrawKey(DrawingContext dc, Rect r, PlateColors plate, bool pressed)
    {
        if (!pressed)
        {
            dc.DrawRoundedRectangle(Brush(Color.FromArgb(0x40, 0, 0, 0)), null, new Rect(r.X + 0.5, r.Y + 2, r.Width - 1, r.Height), 4, 4);
            DrawButton(dc, r, plate);
            return;
        }
        r.Offset(0, 1);
        dc.DrawRoundedRectangle(Vertical(Mix(plate.ButtonBottom, Colors.Black, 0.12), Mix(plate.ButtonTop, Colors.Black, 0.08)),
            Pen(Color.FromArgb(0x9C, 0, 0, 0), 1), r, 4, 4);
    }

    private static void DrawLamp(DrawingContext dc, Point at, bool lit)
    {
        const double radius = 2.8;
        if (lit)
        {
            dc.DrawEllipse(Frozen(new RadialGradientBrush(WithAlpha(Lamp, 0x80), WithAlpha(Lamp, 0))), null, at, radius * 3, radius * 3);
            dc.DrawEllipse(Frozen(new RadialGradientBrush
            {
                GradientOrigin = new Point(0.4, 0.35),
                GradientStops = { new GradientStop(Mix(Lamp, Colors.White, 0.6), 0), new GradientStop(Lamp, 0.7), new GradientStop(Mix(Lamp, Colors.Black, 0.2), 1) },
            }), null, at, radius, radius);
        }
        else
        {
            dc.DrawEllipse(Frozen(new RadialGradientBrush(Mix(Lamp, Colors.Black, 0.62), Mix(Lamp, Colors.Black, 0.82)) { GradientOrigin = new Point(0.4, 0.35) }),
                Pen(Color.FromArgb(0x80, 0, 0, 0), 0.6), at, radius, radius);
        }
    }

    private FormattedText Text(string text, double size, Brush brush) =>
        SpectrumDesign.Text(text, size, brush, FontWeights.Bold, _pixelsPerDip);

    /// <summary>Draws text with its capitals centered on a point.</summary>
    private static void DrawCentered(DrawingContext dc, FormattedText text, Point center) =>
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Baseline * 0.65));
}
