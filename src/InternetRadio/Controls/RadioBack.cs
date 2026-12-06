using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InternetRadio.Controls;

/// <summary>A unit on the modern radio, for drawing its back.</summary>
public enum BackUnit { Radio, Map, Meters, Spectrum, Equalizer }

/// <summary>
/// The back of the modern radio, for the battery easter egg. It's the same plate in the same finish, with the back
/// cover of each unit that's on the radio, mirrored left to right as when you turn a radio around. The radio's own
/// back has vents, a rating label, an AC socket and a battery compartment: click its cover twice to open it, then
/// click each of the six old D cells to put in a new one. When all six are new the cover closes by itself and
/// <see cref="Finished"/> fires. Taking out the first old cell cuts the power (<see cref="PowerCut"/>).
/// </summary>
public sealed class RadioBack : FrameworkElement
{
    private const int Cells = 6;
    private const double DoorWidth = 372, DoorHeight = 176;
    private const double OpenTime = 0.45, SwapTime = 0.75, WiggleTime = 0.25;

    // The static back (plate, covers, vents, labels) is drawn once and kept as a bitmap; the battery compartment is
    // drawn on its own layer, every frame while something moves.
    private readonly DrawingVisual _shell = new();
    private readonly DrawingVisual _live = new();
    private readonly DrawingVisual _lights = new(); // the LED strip's lights, when the backlight is on
    private Backlight? _light;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private (BackUnit Unit, Rect Bounds)[] _parts = Array.Empty<(BackUnit, Rect)>();
    private string _themeKey = VuTheme.All[0].Key;
    private bool _grooves;

    private enum Door { Closed, Unlatched, Opening, Open, Closing }

    private Door _door;
    private double _doorAt;          // when the cover started to open or close
    private double _wiggleAt = -1;   // when the cover was unlatched
    private readonly bool[] _fresh = new bool[Cells];
    private readonly double[] _swapAt = new double[Cells]; // when each cell started to be swapped; -1 when it isn't
    private double _doneAt = -1;     // when the last new cell went in
    private double _closedAt = -1;   // when the cover finished closing after that
    private int _hover = -1;
    private bool _hoverDoor;
    private bool _running;
    private bool _powerCut;

    public RadioBack()
    {
        _shell.CacheMode = new BitmapCache { SnapsToDevicePixels = true };
        AddVisualChild(_shell);
        AddVisualChild(_lights);
        AddVisualChild(_live);
        Array.Fill(_swapAt, -1);
        SnapsToDevicePixels = true;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) StopClock();
            else DrawLights();
        };
    }

    /// <summary>The radio's backlight: the strip's LEDs show what it shows, and go dark when it does.</summary>
    public Backlight? Light
    {
        get => _light;
        set
        {
            if (_light != null) _light.LightChanged -= OnLightChanged;
            _light = value;
            if (_light != null) _light.LightChanged += OnLightChanged;
        }
    }

    private void OnLightChanged(object? sender, EventArgs e)
    {
        if (IsVisible) DrawLights();
    }

    /// <summary>The first old cell came out: the radio has no power until the cover is back on.</summary>
    public event EventHandler? PowerCut;

    /// <summary>All six cells are new and the cover is back on.</summary>
    public event EventHandler? Finished;

    /// <summary>An old cell has come out, so the radio lost its power.</summary>
    public bool IsPowerCut => _powerCut;

    protected override int VisualChildrenCount => 3;

    protected override Visual GetVisualChild(int index) => index switch { 0 => _shell, 1 => _lights, _ => _live };

    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    /// <summary>
    /// Sets up the back for the units on the radio now, given where they sit on the front plate, and puts the cover
    /// on with six old cells inside.
    /// </summary>
    public void Show(IEnumerable<(BackUnit Unit, Rect Bounds)> parts, Size size, string themeKey, bool grooves)
    {
        Width = size.Width;
        Height = size.Height;
        // Turned around, what was on the left is on the right
        _parts = parts.Select(p => (p.Unit, new Rect(size.Width - p.Bounds.Right, p.Bounds.Y, p.Bounds.Width, p.Bounds.Height)))
            .OrderBy(p => p.Item2.Y).ToArray();
        _themeKey = themeKey;
        _grooves = grooves;
        Reset();
        DrawShell(size);
        DrawLights();
    }

    /// <summary>Back to the start: the cover on, six old cells, power on.</summary>
    public void Reset()
    {
        _door = Door.Closed;
        _wiggleAt = _doneAt = _closedAt = -1;
        _hover = -1;
        _hoverDoor = false;
        _powerCut = false;
        Array.Clear(_fresh);
        Array.Fill(_swapAt, -1);
        Cursor = null;
        StopClock();
        DrawLive();
    }

    // ------------------------------------------------------------------ input

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        int hover = -1;
        bool door = false;
        if (_door is Door.Closed or Door.Unlatched) door = DoorRect.Contains(p);
        else if (_door == Door.Open && _doneAt < 0)
        {
            for (int i = 0; i < Cells; i++)
                if (!_fresh[i] && _swapAt[i] < 0 && CellRect(i).Contains(p)) hover = i;
        }
        if (hover == _hover && door == _hoverDoor) return;
        _hover = hover;
        _hoverDoor = door;
        Cursor = hover >= 0 || door ? Cursors.Hand : null;
        DrawLive();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover < 0 && !_hoverDoor) return;
        _hover = -1;
        _hoverDoor = false;
        Cursor = null;
        DrawLive();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_door is Door.Closed or Door.Unlatched && DoorRect.Contains(p))
        {
            // The first press pushes the latches and the cover springs loose; the second swings it open
            e.Handled = true;
            if (_door == Door.Closed)
            {
                _door = Door.Unlatched;
                _wiggleAt = Now;
            }
            else
            {
                _door = Door.Opening;
                _doorAt = Now;
                _hoverDoor = false;
                Cursor = null;
            }
            StartClock();
            return;
        }
        if (_door == Door.Open && _doneAt < 0)
        {
            for (int i = 0; i < Cells; i++)
            {
                if (_fresh[i] || _swapAt[i] >= 0 || !CellRect(i).Contains(p)) continue;
                e.Handled = true;
                _swapAt[i] = Now;
                _hover = -1;
                Cursor = null;
                if (!_powerCut)
                {
                    _powerCut = true;
                    PowerCut?.Invoke(this, EventArgs.Empty);
                }
                StartClock();
                return;
            }
        }
        base.OnMouseLeftButtonDown(e);
    }

    // ------------------------------------------------------------------ animation

    private double Now => _clock.Elapsed.TotalSeconds;

    private void StartClock()
    {
        if (_running) return;
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopClock()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double now = Now;
        bool busy = false;
        if (_wiggleAt >= 0)
        {
            if (now - _wiggleAt < WiggleTime) busy = true;
            else _wiggleAt = -1;
        }
        if (_door == Door.Opening)
        {
            if (now - _doorAt >= OpenTime) _door = Door.Open;
            else busy = true;
        }
        else if (_door == Door.Closing)
        {
            if (now - _doorAt >= OpenTime)
            {
                _door = Door.Closed;
                _closedAt = now;
            }
            else busy = true;
        }
        for (int i = 0; i < Cells; i++)
        {
            if (_swapAt[i] < 0) continue;
            double t = (now - _swapAt[i]) / SwapTime;
            if (t >= 0.4) _fresh[i] = true;
            if (t >= 1) _swapAt[i] = -1;
            else busy = true;
        }

        // Once all six are new: a moment to admire them, the cover goes back on, then the radio turns around
        bool finished = false;
        if (_doneAt < 0 && _door == Door.Open && Array.TrueForAll(_fresh, f => f) && Array.TrueForAll(_swapAt, s => s < 0))
            _doneAt = now;
        if (_doneAt >= 0)
        {
            busy = true;
            if (_door == Door.Open && now - _doneAt >= 0.6)
            {
                _door = Door.Closing;
                _doorAt = now;
            }
            else if (_door == Door.Closed && _closedAt >= 0 && now - _closedAt >= 0.35) finished = true;
        }

        DrawLive();
        if (finished)
        {
            _doneAt = _closedAt = -1;
            StopClock();
            Finished?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (!busy) StopClock();
    }

    private static double Ease(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }

    private static double EaseOutBack(double t)
    {
        t = Math.Clamp(t, 0, 1);
        const double c1 = 1.70158, c3 = c1 + 1;
        return 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2);
    }

    // ------------------------------------------------------------------ layout of the battery compartment

    private Rect RadioBounds
    {
        get
        {
            foreach (var (unit, bounds) in _parts)
                if (unit == BackUnit.Radio) return bounds;
            return Rect.Empty;
        }
    }

    private Rect DoorRect
    {
        get
        {
            var r = RadioBounds;
            if (r.IsEmpty) return Rect.Empty;
            return new Rect(Math.Round(r.X + (r.Width - DoorWidth) / 2), Math.Round(r.Y + (r.Height - DoorHeight) / 2),
                DoorWidth, DoorHeight);
        }
    }

    /// <summary>Two rows of three D cells, lying head to tail as in a real compartment.</summary>
    private Rect CellRect(int i)
    {
        var c = DoorRect;
        if (c.IsEmpty) return Rect.Empty;
        c.Inflate(-8, -8);
        double slot = (c.Width - 16) / 3, length = slot - 16, d = 50, gap = 20;
        int row = i / 3, col = i % 3;
        double top = c.Y + (c.Height - (2 * d + gap)) / 2;
        return new Rect(c.X + 8 + col * slot + (slot - length) / 2, top + row * (d + gap), length, d);
    }

    /// <summary>Which way each cell lies: the plus end to the right, or to the left.</summary>
    private static bool PlusRight(int i) => (i / 3 + i % 3) % 2 == 0;

    // ------------------------------------------------------------------ the battery compartment (live layer)

    private void DrawLive()
    {
        using var dc = _live.RenderOpen();
        var door = DoorRect;
        if (door.IsEmpty) return;
        double now = Now;
        double open = _door switch
        {
            Door.Opening => Ease((now - _doorAt) / OpenTime),
            Door.Open => 1,
            Door.Closing => 1 - Ease((now - _doorAt) / OpenTime),
            _ => 0,
        };
        if (open > 0) DrawCompartment(dc, door, now);
        if (open < 0.5)
        {
            // The cover tips toward you on its hinge along the bottom, so it looks shorter as it opens
            double shift = 0;
            if (_door == Door.Unlatched) shift = 2.5;
            if (_wiggleAt >= 0)
            {
                double k = Math.Clamp((now - _wiggleAt) / WiggleTime, 0, 1);
                shift += Math.Sin(k * Math.PI * 3) * 1.6 * (1 - k);
            }
            double squash = 1 - open / 0.5;
            if (_door == Door.Unlatched || _wiggleAt >= 0)
            {
                // The gap along the top where the cover has sprung loose
                dc.DrawRectangle(Brush(0xE0, 0, 0, 0), null, new Rect(door.X + 4, door.Y - 1, door.Width - 8, 2 + Math.Max(0, shift)));
            }
            dc.PushTransform(new ScaleTransform(1, squash, door.X, door.Bottom));
            DrawCover(dc, new Rect(door.X, door.Y + shift, door.Width, door.Height), _hoverDoor && open == 0);
            if (open > 0) dc.DrawRoundedRectangle(Brush((byte)(open / 0.5 * 160), 0, 0, 0), null, door, 6, 6);
            dc.Pop();
        }
        else
        {
            // Open: the cover hangs down from its hinge, inside out
            double k = (open - 0.5) / 0.5;
            DrawFlap(dc, door, 30 * k);
        }
    }

    /// <summary>The cover, shut: molded latches at the top, ridges to push, and the warnings molded in.</summary>
    private void DrawCover(DrawingContext dc, Rect r, bool hover)
    {
        var face = new Rect(r.X, r.Y, r.Width, r.Height);
        dc.DrawRoundedRectangle(Brush(0x70, 0, 0, 0), null, new Rect(face.X, face.Y + 1.5, face.Width, face.Height), 6, 6);
        dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x303034), Rgb(0x1C1C1F), 90)), null, face, 6, 6);
        dc.DrawRoundedRectangle(Grain, null, face, 6, 6);
        if (hover) dc.DrawRoundedRectangle(Brush(0x12, 255, 255, 255), null, face, 6, 6);
        dc.DrawRoundedRectangle(null, Pen(0x30, 255, 255, 255, 1), new Rect(face.X + 0.5, face.Y + 0.5, face.Width - 1, face.Height - 1), 5.5, 5.5);
        dc.DrawLine(Pen(0x90, 0, 0, 0, 1), new Point(face.X + 6, face.Bottom - 0.5), new Point(face.Right - 6, face.Bottom - 0.5));

        // The two latches along the top edge, with ridges to push beneath them
        foreach (double fx in new[] { 0.28, 0.72 })
        {
            double cx = Math.Round(face.X + face.Width * fx);
            var tab = new Rect(cx - 15, face.Y - 7, 30, 13);
            dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x3A3A3E), Rgb(0x222225), 90)), Pen(0xA0, 0, 0, 0, 0.8), tab, 2, 2);
            dc.DrawLine(Pen(0x38, 255, 255, 255, 1), new Point(tab.X + 2, tab.Y + 0.5), new Point(tab.Right - 2, tab.Y + 0.5));
            for (int i = 0; i < 3; i++)
            {
                double y = face.Y + 14 + i * 5;
                dc.DrawLine(Pen(0xB0, 0, 0, 0, 1), new Point(cx - 11, y), new Point(cx + 11, y));
                dc.DrawLine(Pen(0x22, 255, 255, 255, 1), new Point(cx - 11, y + 1), new Point(cx + 11, y + 1));
            }
            Emboss(dc, "PUSH ▼", 8.5, new Point(cx, face.Y + 34), Molded, center: true, bold: true);
        }

        Emboss(dc, "6 × 1.5V   D (LR20)", 10, new Point(face.X + face.Width / 2, face.Y + 60), Molded, center: true, bold: true);
        Emboss(dc, "CAUTION", 15, new Point(face.X + face.Width / 2, face.Y + 92), Molded, center: true, bold: true);
        string[] lines =
        {
            "Insert the batteries the right way round (+ and −).",
            "Do not mix old and new batteries.",
            "Take the batteries out if the radio won't be used for a long time.",
        };
        for (int i = 0; i < lines.Length; i++)
            Emboss(dc, lines[i], 8.5, new Point(face.X + face.Width / 2, face.Y + 117 + i * 15), Molded, center: true);
    }

    /// <summary>The open cover hanging from its hinge: its inside, and the latches at its far edge.</summary>
    private static void DrawFlap(DrawingContext dc, Rect door, double height)
    {
        if (height < 0.5) return;
        var flap = new Rect(door.X, door.Bottom, door.Width, height);
        dc.DrawRectangle(Brush(0x80, 0, 0, 0), null, new Rect(flap.X + 2, flap.Y + 2, flap.Width - 4, height + 3));
        dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x141416), Rgb(0x26262A), 90)), Pen(0xA0, 0, 0, 0, 0.8), flap, 3, 3);
        dc.DrawRoundedRectangle(Grain, null, flap, 3, 3);
        if (height > 10)
        {
            foreach (double fx in new[] { 0.28, 0.72 })
            {
                double cx = Math.Round(door.X + door.Width * fx);
                dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x2E2E32), Rgb(0x18181A), 90)), Pen(0xA0, 0, 0, 0, 0.8),
                    new Rect(cx - 15, flap.Bottom - 4, 30, 8), 2, 2);
            }
        }
    }

    /// <summary>The compartment with its cells: springs on the minus ends, plates on the plus ends.</summary>
    private void DrawCompartment(DrawingContext dc, Rect door, double now)
    {
        var well = new Rect(door.X, door.Y, door.Width, door.Height);
        dc.DrawRoundedRectangle(Brush(0xFF, 8, 8, 9), Pen(0xC0, 0, 0, 0, 1), well, 6, 6);
        dc.DrawRoundedRectangle(Grain, null, well, 6, 6);
        // A molded rib between the two rows
        double rib = (CellRect(0).Bottom + CellRect(3).Top) / 2;
        dc.DrawRectangle(Brush(0xFF, 0x1A, 0x1A, 0x1C), null, new Rect(well.X + 8, rib - 2, well.Width - 16, 4));
        dc.DrawLine(Pen(0x18, 255, 255, 255, 1), new Point(well.X + 8, rib - 2), new Point(well.Right - 8, rib - 2));
        Emboss(dc, "REPLACE ALL BATTERIES AT THE SAME TIME", 7.5, new Point(well.X + well.Width / 2, well.Bottom - 7), MoldedDeep, center: true, bold: true);

        for (int i = 0; i < Cells; i++)
        {
            var c = CellRect(i);
            bool plusRight = PlusRight(i);
            // Contacts: a spring for the minus end, a plate for the plus end, and the marks molded beside them
            double minusX = plusRight ? c.X - 6 : c.Right + 1, plusX = plusRight ? c.Right + 2 : c.X - 5;
            DrawSpring(dc, new Rect(minusX, c.Y + c.Height * 0.2, 5, c.Height * 0.6));
            dc.DrawRectangle(Frozen(new LinearGradientBrush(Rgb(0xE6E6EA), Rgb(0x8A8A90), 0)), null, new Rect(plusX, c.Y + c.Height * 0.25, 3, c.Height * 0.5));
            // The top row's marks are above it, the bottom row's below
            double markY = i < 3 ? c.Y - 7 : c.Bottom + 7;
            Emboss(dc, plusRight ? "−" : "+", 9, new Point(c.X + 8, markY), MoldedDeep, center: true, bold: true);
            Emboss(dc, plusRight ? "+" : "−", 9, new Point(c.Right - 8, markY), MoldedDeep, center: true, bold: true);

            if (_swapAt[i] >= 0)
            {
                // Out comes the old one, toward you; in goes the new one
                double t = (now - _swapAt[i]) / SwapTime;
                if (t < 0.4)
                {
                    double k = Ease(t / 0.4);
                    DrawCellMoving(dc, c, plusRight, fresh: false, i, lift: 16 * k, grow: 0.1 * k, opacity: 1 - k);
                }
                else
                {
                    double k = (t - 0.4) / 0.6;
                    double b = EaseOutBack(k);
                    DrawCellMoving(dc, c, plusRight, fresh: true, i, lift: 16 * (1 - b), grow: 0.1 * (1 - b), opacity: Math.Min(1, k * 2.2));
                }
            }
            else
            {
                DrawCell(dc, c, plusRight, _fresh[i], i);
            }
            if (i == _hover)
            {
                var glow = Rect.Inflate(c, 3, 3);
                dc.DrawRoundedRectangle(Brush(0x16, 255, 255, 255), Pen(0xC8, 255, 255, 255, 1.4), glow, 6, 6);
            }
        }

        // The compartment's top edge throws a shadow onto the cells
        dc.DrawRectangle(Frozen(new LinearGradientBrush(Color.FromArgb(0xB0, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90)), null,
            new Rect(well.X + 1, well.Y + 1, well.Width - 2, 12));
    }

    private static void DrawSpring(DrawingContext dc, Rect r)
    {
        var pen = Pen(0xFF, 0xC8, 0xC8, 0xCC, 1.2);
        int turns = 6;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(r.X, r.Y), false, false);
            for (int k = 1; k <= turns; k++)
                ctx.LineTo(new Point(k % 2 == 1 ? r.Right : r.X, r.Y + r.Height * k / turns), true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    private void DrawCellMoving(DrawingContext dc, Rect c, bool plusRight, bool fresh, int seed, double lift, double grow, double opacity)
    {
        dc.PushOpacity(Math.Clamp(opacity, 0, 1));
        dc.PushTransform(new TranslateTransform(0, -lift));
        dc.PushTransform(new ScaleTransform(1 + grow, 1 + grow, c.X + c.Width / 2, c.Y + c.Height / 2));
        DrawCell(dc, c, plusRight, fresh, seed);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    /// <summary>
    /// One D cell on its side: steel caps on both ends and a nub on the plus end, a colored wrapper with a band at the
    /// plus end, and a shine along the top. Old ones are faded and dull, with a dent, scuffs and white crust at the
    /// plus end; new ones are glossy.
    /// </summary>
    private void DrawCell(DrawingContext dc, Rect c, bool plusRight, bool fresh, int seed)
    {
        const double nub = 5, cap = 3.5;
        double nubH = Math.Round(c.Height * 0.34);
        double bodyLeft = plusRight ? c.X + cap : c.X + nub + cap;
        double bodyRight = plusRight ? c.Right - nub - cap : c.Right - cap;
        var body = new Rect(bodyLeft, c.Y, bodyRight - bodyLeft, c.Height);
        var minusCap = plusRight ? new Rect(c.X, c.Y + 1.5, cap + 1, c.Height - 3) : new Rect(c.Right - cap - 1, c.Y + 1.5, cap + 1, c.Height - 3);
        var plusCap = plusRight ? new Rect(body.Right - 1, c.Y + 1.5, cap + 1, c.Height - 3) : new Rect(c.X + nub, c.Y + 1.5, cap + 1, c.Height - 3);
        var nubRect = plusRight
            ? new Rect(c.Right - nub, c.Y + (c.Height - nubH) / 2, nub, nubH)
            : new Rect(c.X, c.Y + (c.Height - nubH) / 2, nub, nubH);

        // Its shadow on the floor of the compartment
        dc.DrawRoundedRectangle(Brush(0x90, 0, 0, 0), null, new Rect(c.X + 2, c.Y + 3, c.Width - 2, c.Height), 5, 5);

        var steel = fresh ? Cylinder(0xF2F2F4, 0xB8B8BE, 0x6A6A72) : Cylinder(0xB4B0A6, 0x86827A, 0x4A4640);
        dc.DrawRoundedRectangle(steel, Pen(0x90, 0, 0, 0, 0.6), nubRect, 1.5, 1.5);
        dc.DrawRoundedRectangle(steel, Pen(0x90, 0, 0, 0, 0.6), minusCap, 2.5, 2.5);
        dc.DrawRoundedRectangle(steel, Pen(0x90, 0, 0, 0, 0.6), plusCap, 2.5, 2.5);

        // The wrapper, and the band at the plus end
        var wrapper = fresh ? Cylinder(0x3D6FE8, 0x1640B0, 0x071640) : Cylinder(0x6A707C, 0x434852, 0x1C1F25);
        var band = fresh ? Cylinder(0xFFDE6A, 0xE8A800, 0x5C4200) : Cylinder(0xB5A684, 0x8A7B58, 0x3E3524);
        dc.DrawRoundedRectangle(wrapper, Pen(0xA0, 0, 0, 0, 0.7), body, 3, 3);
        double bandWidth = Math.Round(body.Width * 0.36);
        var bandRect = plusRight ? new Rect(body.Right - bandWidth, body.Y, bandWidth, body.Height) : new Rect(body.X, body.Y, bandWidth, body.Height);
        dc.PushClip(Frozen(new RectangleGeometry(body, 3, 3)));
        dc.DrawRectangle(band, null, bandRect);
        double seam = plusRight ? bandRect.X : bandRect.Right;
        dc.DrawLine(Pen(fresh ? (byte)0xC0 : (byte)0x50, 255, 255, 255, 1), new Point(seam, body.Y), new Point(seam, body.Bottom));

        // Writing on the wrapper
        var ink = fresh ? Brush(0xFF, 255, 255, 255) : Brush(0xB0, 0xB8, 0xBC, 0xC4);
        var labelArea = plusRight ? new Rect(body.X, body.Y, body.Width - bandWidth, body.Height) : new Rect(body.X + bandWidth, body.Y, body.Width - bandWidth, body.Height);
        var brand = Text("ALKALINE", 9, ink, FontWeights.Bold);
        var size = Text("D · 1.5V", 7.5, ink, FontWeights.SemiBold);
        dc.DrawText(brand, new Point(labelArea.X + (labelArea.Width - brand.Width) / 2, labelArea.Y + labelArea.Height / 2 - brand.Height + 2));
        dc.DrawText(size, new Point(labelArea.X + (labelArea.Width - size.Width) / 2, labelArea.Y + labelArea.Height / 2 + 2));
        var plus = Text("+", 12, fresh ? Brush(0xFF, 0x3A, 0x2A, 0x00) : Brush(0xC0, 0x2E, 0x26, 0x18), FontWeights.Bold);
        dc.DrawText(plus, new Point(bandRect.X + (bandRect.Width - plus.Width) / 2, bandRect.Y + (bandRect.Height - plus.Height) / 2));

        // Shine along the top of the cylinder
        dc.DrawRectangle(Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(fresh ? (byte)0x90 : (byte)0x1C, 255, 255, 255), 0.25),
                new GradientStop(Color.FromArgb(fresh ? (byte)0x70 : (byte)0x14, 255, 255, 255), 0.75),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
            },
        }), null, new Rect(body.X, body.Y + body.Height * 0.16, body.Width, body.Height * 0.1));

        if (!fresh)
        {
            // Years in a drawer: a dent, scuffs and grime
            var rng = new Random(31 + seed * 7);
            double dx = body.X + body.Width * (0.25 + rng.NextDouble() * 0.4);
            dc.DrawEllipse(Brush(0x50, 0, 0, 0), null, new Point(dx, body.Y + body.Height * 0.62), 9, 5);
            dc.DrawEllipse(Brush(0x18, 255, 255, 255), null, new Point(dx - 1, body.Y + body.Height * 0.58), 6, 2.5);
            for (int k = 0; k < 3; k++)
            {
                double sx = body.X + rng.NextDouble() * body.Width * 0.8, sy = body.Y + body.Height * (0.3 + rng.NextDouble() * 0.5);
                dc.DrawLine(Pen(0x38, 255, 255, 255, 0.7), new Point(sx, sy), new Point(sx + 10 + rng.NextDouble() * 14, sy + rng.NextDouble() * 3 - 1.5));
            }
            dc.DrawRectangle(Frozen(new LinearGradientBrush(Color.FromArgb(0, 0x40, 0x30, 0x10), Color.FromArgb(0x40, 0x30, 0x24, 0x10), 90)), null, body);
        }
        dc.Pop();

        if (!fresh)
        {
            // Crust where the old cell has leaked a little at its plus end
            var rng = new Random(57 + seed * 11);
            double ex = plusRight ? c.Right - nub - 2 : c.X + nub + 2;
            for (int k = 0; k < 6; k++)
            {
                var at = new Point(ex + (rng.NextDouble() - 0.5) * 9, c.Y + c.Height * (0.2 + rng.NextDouble() * 0.6));
                double rr = 1.2 + rng.NextDouble() * 2.4;
                dc.DrawEllipse(Brush(0xD0, 0xE8, 0xEE, 0xDC), null, at, rr, rr * 0.8);
                dc.DrawEllipse(Brush(0x60, 0x9C, 0xC8, 0x9A), null, new Point(at.X + 0.6, at.Y + 0.5), rr * 0.6, rr * 0.5);
            }
        }
    }

    private static Brush Cylinder(int light, int mid, int dark) => Frozen(new LinearGradientBrush
    {
        StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
        GradientStops =
        {
            new GradientStop(Rgb(mid), 0),
            new GradientStop(Rgb(light), 0.22),
            new GradientStop(Rgb(mid), 0.55),
            new GradientStop(Rgb(dark), 1),
        },
    });

    // ------------------------------------------------------------------ the static back

    private void DrawShell(Size size)
    {
        using var dc = _shell.RenderOpen();
        if (size.Width < 1 || size.Height < 1) return;
        var all = new Rect(size);
        var theme = VuTheme.Find(_themeKey);
        BrushedPlate.Draw(dc, all, theme, VuMeterDeck.WindowRadius, screws: false);
        foreach (var (unit, bounds) in _parts) DrawBackCover(dc, unit, bounds);
        if (_grooves && _parts.Length > 1) DrawGrooves(dc, all, VuMeterDeck.PlateFor(theme.Plate));
        DrawStrip(dc, size);
    }

    // ------------------------------------------------------------------ the LED strip

    // A white strip around the edge of the back, between the edge and the units' covers, in DIPs at full size
    private const double StripInset = 7.5, StripWidth = 9, StripCorner = 7, LedPitch = 13, LedSize = 5.4, StripGap = 11;
    private readonly List<Point> _leds = new();

    /// <summary>
    /// A self-adhesive LED strip run around the edge of the back: LED chips, a resistor after every few, copper pads
    /// where it can be cut, and a connector at the bottom where its two ends meet, with its wires going in through a
    /// grommet.
    /// </summary>
    private void DrawStrip(DrawingContext dc, Size size)
    {
        _leds.Clear();
        _patches = Array.Empty<LightPatch>();
        double w = size.Width, h = size.Height, i = StripInset, r = StripCorner, mid = Math.Round(w / 2);
        if (w < 80 || h < 80) return;

        // Its path: from the connector along the bottom to the right, round the radio, and back to the connector
        var runs = new (Point From, Point To)[]
        {
            (new Point(mid + StripGap, h - i), new Point(w - i - r, h - i)),
            (new Point(w - i, h - i - r), new Point(w - i, i + r)),
            (new Point(w - i - r, i), new Point(i + r, i)),
            (new Point(i, i + r), new Point(i, h - i - r)),
            (new Point(i + r, h - i), new Point(mid - StripGap, h - i)),
        };
        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            ctx.BeginFigure(runs[0].From, false, false);
            for (int k = 0; k < runs.Length; k++)
            {
                ctx.LineTo(runs[k].To, true, true);
                if (k + 1 < runs.Length)
                    ctx.ArcTo(runs[k + 1].From, new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, true);
            }
        }
        path.Freeze();

        // Its shadow, its edge and its white face
        dc.PushTransform(new TranslateTransform(0, 1.2));
        dc.DrawGeometry(null, Pen(0x70, 0, 0, 0, StripWidth + 0.8), path);
        dc.Pop();
        dc.DrawGeometry(null, Pen(0xFF, 0xC4, 0xC4, 0xC9, StripWidth), path);
        dc.DrawGeometry(null, Pen(0xFF, 0xF6, 0xF6, 0xF7, StripWidth - 1.2), path);

        // The connector where the two ends meet, and its wires going in through a grommet in the cover above it
        double lowest = _parts.Length > 0 ? _parts.Max(p => p.Bounds.Bottom) : h - 20;
        var grommet = new Point(mid, Math.Min(lowest - 1, h - i - 14));
        dc.DrawEllipse(Frozen(new RadialGradientBrush(Rgb(0x2A2A2E), Rgb(0x0C0C0D))), Pen(0x90, 0, 0, 0, 0.8), grommet, 5, 5);
        dc.DrawEllipse(Brush(0xFF, 0x02, 0x02, 0x02), null, grommet, 2.6, 2.6);
        foreach (var (dx, color) in new[] { (-1.6, 0xD8312E), (1.6, 0x1A1A1C) })
        {
            var wire = Pen(0xFF, (byte)(color >> 16), (byte)(color >> 8), (byte)color, 1.6);
            dc.DrawLine(wire, new Point(mid + dx, grommet.Y + 1), new Point(mid + dx, h - i - 4));
            dc.DrawLine(Pen(0x50, 255, 255, 255, 0.5), new Point(mid + dx - 0.4, grommet.Y + 2), new Point(mid + dx - 0.4, h - i - 4));
        }
        var connector = new Rect(mid - StripGap - 1.5, h - i - 5.5, 2 * StripGap + 3, 11);
        dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x34343A), Rgb(0x141416), 90)), Pen(0xC0, 0, 0, 0, 0.7), connector, 2, 2);
        dc.DrawLine(Pen(0x40, 255, 255, 255, 1), new Point(connector.X + 2, connector.Y + 0.6), new Point(connector.Right - 2, connector.Y + 0.6));
        foreach (double cx in new[] { connector.X + 3, connector.Right - 5 })
            dc.DrawRectangle(Frozen(new LinearGradientBrush(Rgb(0xF0D49A), Rgb(0x9C7432), 90)), null, new Rect(cx, connector.Y + 3, 2, 5));

        // Along each straight run: LED chips, a resistor after the second of every group, and copper pads to cut at
        int slot = 0;
        foreach (var (from, to) in runs)
        {
            var along = to - from;
            double length = along.Length;
            if (length < LedPitch) continue;
            along.Normalize();
            var across = new Vector(-along.Y, along.X);
            int count = (int)(length / LedPitch);
            double start = (length - count * LedPitch) / 2 + LedPitch / 2;

            // Copper traces along both edges
            foreach (double side in new[] { -3.0, 3.0 })
                dc.DrawLine(Pen(0x55, 0xC8, 0x9A, 0x50, 0.6), from + across * side, to + across * side);

            for (int k = 0; k < count; k++, slot++)
            {
                var c = from + along * (start + k * LedPitch);
                if (slot % 6 == 5)
                {
                    DrawCutPads(dc, c, along, across);
                    continue;
                }
                DrawChip(dc, c);
                _leds.Add(c);
                if (slot % 6 == 1 && k + 1 < count)
                    DrawResistor(dc, c + along * (LedPitch / 2), along);
            }
        }
    }

    /// <summary>An RGB LED chip, unlit: a white housing round a pale yellow lens.</summary>
    private static void DrawChip(DrawingContext dc, Point c)
    {
        double s = LedSize;
        var housing = new Rect(c.X - s / 2, c.Y - s / 2, s, s);
        dc.DrawRoundedRectangle(Brush(0x60, 0, 0, 0), null, new Rect(housing.X + 0.4, housing.Y + 0.8, s, s), 0.8, 0.8);
        dc.DrawRoundedRectangle(Brush(0xFF, 0xFF, 0xFF, 0xFF), Pen(0xFF, 0xB4, 0xB4, 0xBA, 0.5), housing, 0.8, 0.8);
        dc.DrawEllipse(Frozen(new RadialGradientBrush(Rgb(0xFFF6D6), Rgb(0xE2C27A))), Pen(0x60, 0x9A, 0x80, 0x40, 0.4), c, 1.9, 1.9);
        dc.DrawRectangle(Brush(0xA0, 0x70, 0x70, 0x78), null, new Rect(housing.X + 0.5, housing.Y + 0.5, 0.9, 0.9));
    }

    private static void DrawResistor(DrawingContext dc, Point c, Vector along)
    {
        bool flat = Math.Abs(along.X) > 0.5;
        double l = 3.4, t = 1.7;
        var body = flat ? new Rect(c.X - l / 2, c.Y - t / 2, l, t) : new Rect(c.X - t / 2, c.Y - l / 2, t, l);
        dc.DrawRectangle(Brush(0xFF, 0x1E, 0x1E, 0x22), null, body);
        var cap = Brush(0xFF, 0xC8, 0xC8, 0xCC);
        if (flat)
        {
            dc.DrawRectangle(cap, null, new Rect(body.X, body.Y, 0.6, t));
            dc.DrawRectangle(cap, null, new Rect(body.Right - 0.6, body.Y, 0.6, t));
        }
        else
        {
            dc.DrawRectangle(cap, null, new Rect(body.X, body.Y, t, 0.6));
            dc.DrawRectangle(cap, null, new Rect(body.X, body.Bottom - 0.6, t, 0.6));
        }
    }

    /// <summary>Where the strip can be cut: two pairs of copper pads either side of a dashed line.</summary>
    private static void DrawCutPads(DrawingContext dc, Point c, Vector along, Vector across)
    {
        var copper = Frozen(new LinearGradientBrush(Rgb(0xF2C88A), Rgb(0xB07A36), 90));
        foreach (double a in new[] { -1.7, 1.7 })
        {
            foreach (double b in new[] { -2.2, 2.2 })
            {
                var p = c + along * a + across * b;
                dc.DrawRectangle(copper, null, new Rect(p.X - 1.1, p.Y - 1.1, 2.2, 2.2));
            }
        }
        var dash = new Pen(Brush(0xC0, 0x8A, 0x8A, 0x92), 0.45) { DashStyle = new DashStyle(new[] { 2.0, 2.0 }, 0) };
        dash.Freeze();
        dc.DrawLine(dash, c - across * 4.2, c + across * 4.2);
    }

    // The strip's light, kept in small bitmaps along the four edges: each LED's lens and the glow it spills on the
    // strip and the plate. Worked out once per pixel (which LEDs light it, and how much), so a frame is only a fill
    // of those pixels, and the bitmaps change in place without anything being drawn again.

    private const double Reach = 9.5;                                  // how far an LED's glow spills, in DIPs
    private const double Band = StripInset + Reach;                    // how far in from the edge the light can reach
    private const double LensRadius = 2.4, HotRadius = 1.2;

    private sealed class LightPatch
    {
        public required WriteableBitmap Bitmap;
        public required Rect Place;
        public required int[] Pixel;                // which pixels any light reaches
        public required short[] Near, Next;         // the nearest LED to each, and the next nearest (or -1)
        public required float[] NearGlow, NextGlow, Lens, Hot;
        public required int[] Buffer;
    }

    private LightPatch[] _patches = Array.Empty<LightPatch>();
    private int _density;                                              // bitmap pixels per DIP
    private bool _lightsShown;
    private float[] _ledRed = Array.Empty<float>(), _ledGreen = Array.Empty<float>(), _ledBlue = Array.Empty<float>(), _ledBright = Array.Empty<float>();

    /// <summary>
    /// Lights the strip's LEDs with whatever the backlight shows at each one's place. Dark when the backlight is off,
    /// or the batteries are out.
    /// </summary>
    private void DrawLights()
    {
        if (_light == null || _leds.Count == 0 || Width is not > 0 || _light.LightAt(0, 0) == null)
        {
            HideLights();
            return;
        }
        double scale = Math.Clamp(App.Instance.Settings.Current.WidgetScale, 0.5, 2.0) * VisualTreeHelper.GetDpi(this).DpiScaleX;
        int density = scale > 1.3 ? 2 : 1;
        if (_patches.Length == 0 || density != _density)
        {
            HideLights(); // they show the old bitmaps
            _density = density;
            BuildPatches();
        }

        // What each LED shows
        int n = _leds.Count;
        if (_ledRed.Length != n)
        {
            _ledRed = new float[n];
            _ledGreen = new float[n];
            _ledBlue = new float[n];
            _ledBright = new float[n];
        }
        double cx = Width / 2, cy = Height / 2;
        for (int i = 0; i < n; i++)
        {
            var light = _light.LightAt((_leds[i].X - cx) * scale, (_leds[i].Y - cy) * scale);
            if (light == null)
            {
                HideLights();
                return;
            }
            var (color, bright) = light.Value;
            _ledRed[i] = color.R / 255f;
            _ledGreen[i] = color.G / 255f;
            _ledBlue[i] = color.B / 255f;
            _ledBright[i] = bright < 0.03 ? 0 : (float)Math.Min(1, bright);
        }

        foreach (var patch in _patches) FillPatch(patch);
        if (_lightsShown) return;
        using var dc = _lights.RenderOpen();
        foreach (var patch in _patches) dc.DrawImage(patch.Bitmap, patch.Place);
        _lightsShown = true;
    }

    private void HideLights()
    {
        if (!_lightsShown) return;
        using (_lights.RenderOpen()) { }
        _lightsShown = false;
    }

    /// <summary>Lights one edge's pixels: the glow of the two nearest LEDs, under the nearest one's lens.</summary>
    private void FillPatch(LightPatch patch)
    {
        var pixel = patch.Pixel;
        var buffer = patch.Buffer;
        for (int j = 0; j < pixel.Length; j++)
        {
            int a = patch.Near[j], b = patch.Next[j];
            float wa = _ledBright[a] * patch.NearGlow[j], wb = b < 0 ? 0 : _ledBright[b] * patch.NextGlow[j];
            float alpha = wa + wb;
            float red = _ledRed[a] * wa, green = _ledGreen[a] * wa, blue = _ledBlue[a] * wa;
            if (b >= 0)
            {
                red += _ledRed[b] * wb;
                green += _ledGreen[b] * wb;
                blue += _ledBlue[b] * wb;
            }
            if (alpha > 1)
            {
                float over = 1 / alpha;
                red *= over;
                green *= over;
                blue *= over;
                alpha = 1;
            }

            // The lens, pale with the LED's color, and its white-hot middle, over the glow
            float lens = patch.Lens[j] * Math.Min(1, _ledBright[a] * 1.3f);
            if (lens > 0)
            {
                float toWhite = 0.35f + 0.5f * patch.Hot[j];
                float lr = _ledRed[a] + (1 - _ledRed[a]) * toWhite, lg = _ledGreen[a] + (1 - _ledGreen[a]) * toWhite, lb = _ledBlue[a] + (1 - _ledBlue[a]) * toWhite;
                red = lr * lens + red * (1 - lens);
                green = lg * lens + green * (1 - lens);
                blue = lb * lens + blue * (1 - lens);
                alpha = lens + alpha * (1 - lens);
            }
            buffer[pixel[j]] = ((int)(alpha * 255) << 24) | ((int)(red * 255) << 16) | ((int)(green * 255) << 8) | (int)(blue * 255);
        }
        var bitmap = patch.Bitmap;
        bitmap.WritePixels(new Int32Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight), buffer, bitmap.PixelWidth * 4, 0);
    }

    /// <summary>Works out, for each pixel near the edge, which LEDs light it and how much.</summary>
    private void BuildPatches()
    {
        double w = Width, h = Height, band = Math.Ceiling(Band + 1);
        var places = new[]
        {
            new Rect(0, 0, w, band), new Rect(0, h - band, w, band),
            new Rect(0, band, band, h - 2 * band), new Rect(w - band, band, band, h - 2 * band),
        };
        var patches = new List<LightPatch>();
        foreach (var place in places)
        {
            int pw = (int)Math.Round(place.Width * _density), ph = (int)Math.Round(place.Height * _density);
            if (pw < 1 || ph < 1) continue;
            var pixel = new List<int>();
            var near = new List<short>();
            var next = new List<short>();
            var nearGlow = new List<float>();
            var nextGlow = new List<float>();
            var lens = new List<float>();
            var hot = new List<float>();
            for (int py = 0; py < ph; py++)
            {
                for (int px = 0; px < pw; px++)
                {
                    double x = place.X + (px + 0.5) / _density, y = place.Y + (py + 0.5) / _density;
                    int first = -1, second = -1;
                    double d1 = double.MaxValue, d2 = double.MaxValue;
                    for (int i = 0; i < _leds.Count; i++)
                    {
                        double dx = _leds[i].X - x, dy = _leds[i].Y - y;
                        if (Math.Abs(dx) > Reach || Math.Abs(dy) > Reach) continue;
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        if (d < d1)
                        {
                            second = first;
                            d2 = d1;
                            first = i;
                            d1 = d;
                        }
                        else if (d < d2)
                        {
                            second = i;
                            d2 = d;
                        }
                    }
                    if (first < 0 || d1 >= Reach) continue;
                    pixel.Add(py * pw + px);
                    near.Add((short)first);
                    nearGlow.Add(Glow(d1));
                    bool both = second >= 0 && d2 < Reach;
                    next.Add(both ? (short)second : (short)-1);
                    nextGlow.Add(both ? Glow(d2) : 0);
                    lens.Add((float)Math.Clamp((LensRadius - d1) * _density + 0.5, 0, 1));
                    hot.Add((float)Math.Clamp((HotRadius - d1) * _density + 0.5, 0, 1));
                }
            }
            var bitmap = new WriteableBitmap(pw, ph, 96.0 * _density, 96.0 * _density, PixelFormats.Pbgra32, null);
            patches.Add(new LightPatch
            {
                Bitmap = bitmap, Place = place, Pixel = pixel.ToArray(), Near = near.ToArray(), Next = next.ToArray(),
                NearGlow = nearGlow.ToArray(), NextGlow = nextGlow.ToArray(), Lens = lens.ToArray(), Hot = hot.ToArray(),
                Buffer = new int[pw * ph],
            });
        }
        _patches = patches.ToArray();
        RenderOptions.SetBitmapScalingMode(_lights, BitmapScalingMode.Linear);

        // A soft spill of light, strongest at the LED and gone by the edge of its reach
        static float Glow(double d) => (float)(0.85 * Math.Pow(Math.Max(0, 1 - d / Reach), 1.1));
    }

    /// <summary>The same grooves as on the front, between the same units.</summary>
    private void DrawGrooves(DrawingContext dc, Rect all, VuMeterDeck.PlateColors plate)
    {
        var floor = VuMeterDeck.Brush(Color.FromArgb(plate.Light ? (byte)0x26 : (byte)0x48, 0, 0, 0));
        var shade = VuMeterDeck.Pen(Color.FromArgb(plate.Light ? (byte)0x70 : (byte)0xA0, 0, 0, 0), 1);
        var light = VuMeterDeck.Pen(Color.FromArgb(plate.Light ? (byte)0xF0 : (byte)0x30, 255, 255, 255), 1);
        for (int i = 0; i + 1 < _parts.Length; i++)
        {
            double y = Math.Round((_parts[i].Bounds.Bottom + _parts[i + 1].Bounds.Top) / 2);
            dc.DrawRectangle(floor, null, new Rect(all.Left, y - 2, all.Width, 4));
            dc.DrawLine(shade, new Point(all.Left, y - 1.5), new Point(all.Right, y - 1.5));
            dc.DrawLine(light, new Point(all.Left, y + 2.5), new Point(all.Right, y + 2.5));
        }
    }

    /// <summary>A unit's back cover: textured black plastic, screwed on at the corners, with what that unit has on its back.</summary>
    private void DrawBackCover(DrawingContext dc, BackUnit unit, Rect b)
    {
        var r = Rect.Inflate(b, 5, 5);
        dc.DrawRoundedRectangle(Brush(0x60, 0, 0, 0), null, new Rect(r.X, r.Y + 1.5, r.Width, r.Height), 9, 9);
        dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x27272A), Rgb(0x151517), 90)), null, r, 9, 9);
        dc.DrawRoundedRectangle(Grain, null, r, 9, 9);
        dc.DrawRoundedRectangle(null, Pen(0x22, 255, 255, 255, 1), new Rect(r.X + 0.5, r.Y + 0.5, r.Width - 1, r.Height - 1), 8.5, 8.5);
        dc.DrawLine(Pen(0xA0, 0, 0, 0, 1), new Point(r.X + 9, r.Bottom - 0.5), new Point(r.Right - 9, r.Bottom - 0.5));
        var rng = new Random(13 + (int)unit);
        foreach (var p in new[] { new Point(r.X + 11, r.Y + 11), new Point(r.Right - 11, r.Y + 11), new Point(r.X + 11, r.Bottom - 11), new Point(r.Right - 11, r.Bottom - 11) })
        {
            dc.DrawEllipse(Brush(0xFF, 0x0C, 0x0C, 0x0D), null, p, 5.5, 5.5);
            VuMeterDeck.DrawScrew(dc, p, false, rng.NextDouble() * 180);
        }

        switch (unit)
        {
            case BackUnit.Radio: DrawRadioBack(dc, b); break;
            case BackUnit.Map: DrawMapBack(dc, b); break;
            case BackUnit.Meters: DrawMetersBack(dc, b); break;
            case BackUnit.Spectrum: DrawSpectrumBack(dc, b); break;
            case BackUnit.Equalizer: DrawEqualizerBack(dc, b); break;
        }
    }

    /// <summary>The radio's back: vents, the rating label and the AC socket around the battery compartment.</summary>
    private void DrawRadioBack(DrawingContext dc, Rect b)
    {
        var door = DoorRect;
        // The recess the battery cover sits in
        dc.DrawRoundedRectangle(Brush(0xFF, 0x0B, 0x0B, 0x0C), null, Rect.Inflate(door, 3, 3), 8, 8);

        // To the left: vents (a row of upright slots), and the speaker terminals below them
        double left = b.X + 22, right = door.Left - 22;
        int columns = Math.Max(1, (int)((right - left) / 9));
        double ventWidth = columns * 9 - 4, x0 = left + ((right - left) - ventWidth) / 2;
        for (int i = 0; i < columns; i++)
        {
            var slot = new Rect(x0 + i * 9, b.Y + 28, 5, 62);
            dc.DrawRoundedRectangle(Brush(0xFF, 4, 4, 5), null, slot, 2.5, 2.5);
            dc.DrawLine(Pen(0x24, 255, 255, 255, 1), new Point(slot.X + 1.5, slot.Bottom + 0.5), new Point(slot.Right - 1.5, slot.Bottom + 0.5));
        }
        Emboss(dc, "DO NOT COVER", 8, new Point((left + right) / 2, b.Y + 104), Molded, center: true, bold: true);
        DrawSpeakerTerminals(dc, new Rect(Math.Round(b.X + 20), Math.Round(b.Y + 124), Math.Round(door.Left - 18 - (b.X + 20)), 94));

        // To the right: the rating label, and the AC socket below it
        double rx = door.Right + 18, rw = b.Right - 18 - rx;
        var label = new Rect(Math.Round(rx), Math.Round(b.Y + 26), Math.Round(rw), 92);
        DrawSticker(dc, label, new[] { "INTERNET RADIO", "MODEL IR-640", "6 × 1.5V  D (LR20)", "AC 120V ~ 60Hz  8W", "SN 2026-1206-0042" });
        var socket = new Rect(Math.Round(label.X + (label.Width - 44) / 2), Math.Round(b.Bottom - 70), 44, 26);
        dc.DrawRoundedRectangle(Brush(0xFF, 6, 6, 7), Pen(0x30, 255, 255, 255, 1), socket, 5, 5);
        var plug = new Rect(socket.X + 7, socket.Y + 6, 30, 14);
        dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x2A2A2D), Rgb(0x18181A), 90)), Pen(0x80, 0, 0, 0, 0.8), plug, 7, 7);
        dc.DrawEllipse(Frozen(new RadialGradientBrush(Rgb(0xE4E4E8), Rgb(0x7A7A80))), null, new Point(plug.X + 8, plug.Y + 7), 2.2, 2.2);
        dc.DrawEllipse(Frozen(new RadialGradientBrush(Rgb(0xE4E4E8), Rgb(0x7A7A80))), null, new Point(plug.Right - 8, plug.Y + 7), 2.2, 2.2);
        Emboss(dc, "AC IN ~", 8, new Point(socket.X + socket.Width / 2, socket.Bottom + 10), Molded, center: true, bold: true);
    }

    /// <summary>Spring-clip speaker terminals, a red one for + and a black one for − on each channel.</summary>
    private void DrawSpeakerTerminals(DrawingContext dc, Rect r)
    {
        dc.DrawRoundedRectangle(Brush(0xFF, 0x0E, 0x0E, 0x10), Pen(0x20, 255, 255, 255, 1), r, 6, 6);
        Emboss(dc, "SPEAKERS", 8, new Point(r.X + r.Width / 2, r.Y + 10), Molded, center: true, bold: true);
        const double clipWidth = 12, clipHeight = 26, between = 3;
        double pairWidth = clipWidth * 2 + between, space = (r.Width - 2 * pairWidth) / 3, top = r.Y + 22;
        // Turned around, the right channel is on the left
        foreach (var (k, channel) in new[] { (0, "R"), (1, "L") })
        {
            double x = Math.Round(r.X + space + k * (pairWidth + space));
            // The molded block the pair is set in
            var block = new Rect(x - 3, top - 3, pairWidth + 6, clipHeight + 6);
            dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x2C2C30), Rgb(0x151517), 90)), Pen(0xA0, 0, 0, 0, 0.8), block, 3, 3);
            DrawClip(dc, new Rect(x, top, clipWidth, clipHeight), red: true);
            DrawClip(dc, new Rect(x + clipWidth + between, top, clipWidth, clipHeight), red: false);
            Emboss(dc, "+", 8, new Point(x + clipWidth / 2, block.Bottom + 7), Molded, center: true, bold: true);
            Emboss(dc, "−", 8, new Point(x + clipWidth + between + clipWidth / 2, block.Bottom + 7), Molded, center: true, bold: true);
            Emboss(dc, channel, 9, new Point(x + pairWidth / 2, block.Bottom + 20), Molded, center: true, bold: true);
        }
        Emboss(dc, "4–8 Ω", 7.5, new Point(r.X + r.Width / 2, r.Bottom - 10), Molded, center: true, bold: true);
    }

    /// <summary>One spring clip: a lever with grip ridges to press, and the hole the bare wire goes into.</summary>
    private static void DrawClip(DrawingContext dc, Rect c, bool red)
    {
        var lever = Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
            GradientStops = red
                ? new GradientStopCollection { new GradientStop(Rgb(0xA81E1A), 0), new GradientStop(Rgb(0xF0544C), 0.35), new GradientStop(Rgb(0x7A1310), 1) }
                : new GradientStopCollection { new GradientStop(Rgb(0x26262A), 0), new GradientStop(Rgb(0x505056), 0.35), new GradientStop(Rgb(0x111113), 1) },
        });
        dc.DrawRoundedRectangle(lever, Pen(0xC0, 0, 0, 0, 0.8), c, 2, 2);
        dc.DrawLine(Pen(red ? (byte)0x70 : (byte)0x48, 255, 255, 255, 1), new Point(c.X + 2, c.Y + 0.5), new Point(c.Right - 2, c.Y + 0.5));
        for (int i = 0; i < 3; i++)
        {
            double y = c.Y + 4 + i * 3;
            dc.DrawLine(Pen(0x80, 0, 0, 0, 1), new Point(c.X + 3, y), new Point(c.Right - 3, y));
            dc.DrawLine(Pen(0x28, 255, 255, 255, 1), new Point(c.X + 3, y + 1), new Point(c.Right - 3, y + 1));
        }
        var hole = new Rect(c.X + (c.Width - 6) / 2, c.Bottom - 10, 6, 6);
        dc.DrawRoundedRectangle(Brush(0xFF, 5, 5, 6), Pen(0x60, 0, 0, 0, 0.6), hole, 1.2, 1.2);
        // The brass contact deep inside the hole
        dc.DrawRectangle(Frozen(new LinearGradientBrush(Rgb(0xE6C878), Rgb(0x8A6A2A), 90)), null, new Rect(hole.X + 1.5, hole.Y + 3.5, 3, 1.5));
    }

    /// <summary>The map's back: just its label.</summary>
    private void DrawMapBack(DrawingContext dc, Rect b)
    {
        var label = new Rect(Math.Round(b.X + 28), Math.Round(b.Y + (b.Height - 58) / 2), Math.Round(b.Width * 0.24 - 46), 58);
        DrawSticker(dc, label, new[] { "WORLD MAP", "MODULE WM-2", "5V ⎓ 0.4A" });
    }

    /// <summary>The meters' back: the two meter movements (turned around, the right one is on the left) and their trimmers.</summary>
    private void DrawMetersBack(DrawingContext dc, Rect b)
    {
        double h = Math.Min(b.Height * 0.66, 120), w = Math.Min(b.Width * 0.3, 170);
        foreach (var (fx, name) in new[] { (0.27, "R"), (0.73, "L") })
        {
            var housing = new Rect(Math.Round(b.X + b.Width * fx - w / 2), Math.Round(b.Y + (b.Height - h) / 2 - 4), w, h);
            dc.DrawRoundedRectangle(Brush(0x70, 0, 0, 0), null, new Rect(housing.X, housing.Y + 2, housing.Width, housing.Height), 12, 12);
            dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x343438), Rgb(0x1A1A1D), 90)), Pen(0x90, 0, 0, 0, 0.8), housing, 12, 12);
            dc.DrawRoundedRectangle(Grain, null, housing, 12, 12);
            var center = new Point(housing.X + housing.Width / 2, housing.Y + housing.Height / 2);
            double rr = Math.Min(housing.Height, housing.Width) * 0.28;
            dc.DrawEllipse(Frozen(new RadialGradientBrush { GradientOrigin = new Point(0.35, 0.3), GradientStops = { new GradientStop(Rgb(0x6E6E74), 0), new GradientStop(Rgb(0x1C1C1F), 1) } }),
                Pen(0xA0, 0, 0, 0, 1), center, rr, rr);
            foreach (double side in new[] { -1.0, 1.0 })
            {
                var lug = new Point(center.X + side * (rr + 16), center.Y);
                dc.DrawEllipse(Frozen(new RadialGradientBrush(Rgb(0xE0C070), Rgb(0x7A5A20))), Pen(0x90, 0, 0, 0, 0.6), lug, 4, 4);
            }
            Emboss(dc, name, 11, new Point(center.X, housing.Bottom + 11), Molded, center: true, bold: true);
        }
        // Calibration trimmers between them
        for (int i = 0; i < 2; i++)
        {
            var c = new Point(b.X + b.Width / 2 + (i == 0 ? -12 : 12), b.Y + b.Height / 2 - 6);
            dc.DrawEllipse(Frozen(new RadialGradientBrush(Rgb(0xF0F0F0), Rgb(0x9A9AA0))), Pen(0x90, 0, 0, 0, 0.6), c, 5, 5);
            dc.DrawLine(Pen(0xC0, 0, 0, 0, 1.2), new Point(c.X - 3, c.Y + 2), new Point(c.X + 3, c.Y - 2));
        }
        Emboss(dc, "CAL", 8, new Point(b.X + b.Width / 2, b.Y + b.Height / 2 + 12), Molded, center: true, bold: true);
    }

    /// <summary>The analyzer's back: an aluminum heat sink and its label.</summary>
    private void DrawSpectrumBack(DrawingContext dc, Rect b)
    {
        var sink = new Rect(Math.Round(b.X + b.Width * 0.3), Math.Round(b.Y + b.Height * 0.16), Math.Round(b.Width * 0.6), Math.Round(b.Height * 0.68));
        dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0x6A6C70), Rgb(0x3A3C40), 90)), Pen(0x90, 0, 0, 0, 0.8), sink, 3, 3);
        for (double x = sink.X + 5; x + 3 < sink.Right - 3; x += 8)
        {
            var fin = new Rect(x, sink.Y + 3, 4, sink.Height - 6);
            dc.DrawRectangle(Frozen(new LinearGradientBrush(Rgb(0xC4C6CA), Rgb(0x6E7074), 0)), null, fin);
            dc.DrawLine(Pen(0x80, 0, 0, 0, 1), new Point(fin.Right + 0.5, fin.Y), new Point(fin.Right + 0.5, fin.Bottom));
        }
        var label = new Rect(Math.Round(b.X + 28), Math.Round(b.Y + (b.Height - 52) / 2), Math.Round(b.Width * 0.3 - 50), 52);
        DrawSticker(dc, label, new[] { "SPECTRUM ANALYZER", "MODEL SA-16", "16 BANDS" });
    }

    /// <summary>The equalizer's back: just its label.</summary>
    private void DrawEqualizerBack(DrawingContext dc, Rect b)
    {
        double cy = b.Y + b.Height / 2;
        var label = new Rect(Math.Round(b.X + b.Width * 0.7), Math.Round(cy - 28), Math.Round(b.Width * 0.24), 56);
        DrawSticker(dc, label, new[] { "GRAPHIC EQUALIZER", "MODEL EQ-10", "10 BANDS · ±12 dB" });
    }

    /// <summary>A silver label with small print, and a barcode when there's room.</summary>
    private void DrawSticker(DrawingContext dc, Rect r, IReadOnlyList<string> lines)
    {
        if (r.Width < 20 || r.Height < 20) return;
        dc.DrawRoundedRectangle(Frozen(new LinearGradientBrush(Rgb(0xE2E2E6), Rgb(0xB4B4BA), 90)), Pen(0x80, 0, 0, 0, 0.6), r, 2, 2);
        dc.DrawLine(Pen(0x90, 255, 255, 255, 1), new Point(r.X + 2, r.Y + 0.5), new Point(r.Right - 2, r.Y + 0.5));
        var ink = Brush(0xE0, 0x1A, 0x1A, 0x1E);
        double y = r.Y + 4;
        for (int i = 0; i < lines.Count; i++)
        {
            var t = Text(lines[i], i == 0 ? 7.5 : 6.8, ink, i == 0 ? FontWeights.Bold : FontWeights.Normal);
            t.MaxTextWidth = r.Width - 8;
            t.Trimming = TextTrimming.CharacterEllipsis;
            t.MaxLineCount = 1;
            if (y + t.Height > r.Bottom - 2) break;
            dc.DrawText(t, new Point(r.X + 4, y));
            y += t.Height - 0.5;
        }
        if (r.Bottom - y >= 16)
        {
            // A barcode along the bottom
            var rng = new Random(lines[0].Length * 17);
            double x = r.X + 5;
            double top = r.Bottom - 15, height = 11;
            while (x < r.Right - 6)
            {
                double w = rng.Next(3) == 0 ? 1.6 : 0.8;
                dc.DrawRectangle(ink, null, new Rect(x, top, w, height));
                x += w + (rng.Next(2) == 0 ? 0.9 : 1.8);
            }
        }
    }

    // ------------------------------------------------------------------ drawing helpers

    private static readonly Brush Grain = MakeGrain();

    /// <summary>A fine stipple, tiled over the plastic so it reads as textured rather than flat.</summary>
    private static Brush MakeGrain()
    {
        const int n = 96;
        var px = new byte[n * n * 4];
        var rng = new Random(7);
        for (int i = 0; i < n * n; i++)
        {
            byte a = (byte)rng.Next(0, 30);
            byte v = rng.Next(2) == 0 ? (byte)(255 * a / 255) : (byte)0;
            px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = v;
            px[i * 4 + 3] = a;
        }
        var bmp = BitmapSource.Create(n, n, 96, 96, PixelFormats.Pbgra32, null, px, n * 4);
        bmp.Freeze();
        return Frozen(new ImageBrush(bmp)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None,
            Viewport = new Rect(0, 0, n, n), ViewportUnits = BrushMappingMode.Absolute,
        });
    }

    /// <summary>Text molded into the plastic: a shadow above, a highlight below, and the plastic's own color on top.</summary>
    private void Emboss(DrawingContext dc, string text, double size, Point at, Color face, bool center = false, bool bold = false)
    {
        var weight = bold ? FontWeights.Bold : FontWeights.Normal;
        var top = Text(text, size, Brush(0xD0, 0, 0, 0), weight);
        var bottom = Text(text, size, Brush(0x34, 255, 255, 255), weight);
        var main = Text(text, size, Frozen(new SolidColorBrush(face)), weight);
        double x = center ? at.X - main.Width / 2 : at.X;
        double y = at.Y - main.Height / 2;
        dc.DrawText(bottom, new Point(x, y + 0.8));
        dc.DrawText(top, new Point(x, y - 0.8));
        dc.DrawText(main, new Point(x, y));
    }

    private FormattedText Text(string text, double size, Brush brush, FontWeight weight) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>Lettering molded into the black plastic, a shade lighter than the plastic so it catches the light.</summary>
    private static readonly Color Molded = Rgb(0x56565C);

    /// <summary>Lettering molded into the floor of the battery compartment, which is in shadow.</summary>
    private static readonly Color MoldedDeep = Rgb(0x38383E);

    private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) => Frozen(new SolidColorBrush(Color.FromArgb(a, r, g, b)));

    private static Pen Pen(byte a, byte r, byte g, byte b, double thickness) => Frozen(new Pen(Brush(a, r, g, b), thickness));

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
