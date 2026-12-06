using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static InternetRadio.Controls.VuMeterDeck;

namespace InternetRadio.Controls;

/// <summary>
/// One look for the spectrum analyzer. A look draws the display's background (<see cref="DrawFace"/>), and either a
/// fully lit picture of every bar (<see cref="DrawLit"/>) that the analyzer reveals bar by bar with a clip, or the
/// moving parts directly each frame (<see cref="DrawFrame"/>), or both (peak markers usually go in the frame).
/// </summary>
internal abstract class SpectrumDesign
{
    public static SpectrumDesign Create(string key) => key switch
    {
        "Rainbow" => new RainbowDesign(),
        "Arcade" => new ArcadeDesign(),
        "Lines" => new LinesDesign(),
        "Mountain" => new MountainDesign(),
        "Acrylic" => new AcrylicDesign(),
        "Vfd" => new VfdDesign(),
        "Waterfall" => new WaterfallDesign(),
        "Neon" => new NeonDesign(),
        SpectrumDeck.AlbumKey => new AlbumDesign(),
        _ => new LedDesign(),
    };

    public abstract int Columns { get; }
    /// <summary>Steps from the line to the top for segmented looks; 0 for smooth bars.</summary>
    public virtual int Segments => 0;
    /// <summary>Bar width as a share of the column pitch.</summary>
    public virtual double BarFill => 0.75;
    /// <summary>Depth of a mirror image under the bars, as a share of their height.</summary>
    public virtual double Reflection => 0;
    /// <summary>Whether the look can show stereo up and down (a waterfall can't).</summary>
    public virtual bool CanSplit => true;
    public virtual bool HasLitLayer => true;
    /// <summary>Extra frames to keep drawing after everything has fallen to zero.</summary>
    public virtual int SettleFrames => 0;
    public virtual Thickness PaddingFor(string pattern) => new(8, 7, 8, 7);
    public virtual double ClipSide(SpectrumLayout l) => 0;
    public virtual double ClipRight(SpectrumLayout l) => 0;
    public virtual double ClipOverTop(SpectrumLayout l) => 0;

    public virtual void Prepare(SpectrumLayout l) { }
    public virtual void DrawFace(DrawingContext dc, SpectrumLayout l) => dc.DrawRectangle(Brush(Hex(0x050506)), null, l.Face);
    public virtual void DrawLit(DrawingContext dc, SpectrumLayout l) { }
    public virtual void Advance(SpectrumLayout l, SpectrumFrame f) { }
    public virtual void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f) { }
    public virtual void DrawGlass(DrawingContext dc, SpectrumLayout l) => Glass(dc, l.Face, 1);

    // ------------------------------------------------------------------ shared helpers

    /// <summary>The inner shadow and reflection of a glass window, as on the VU meters.</summary>
    protected static void Glass(DrawingContext dc, Rect f, double strength)
    {
        dc.DrawRoundedRectangle(null, Pen(Color.FromArgb((byte)(0x90 * strength), 0, 0, 0), 3), f, 4, 4);
        dc.DrawRectangle(Vertical(Color.FromArgb((byte)(0x50 * strength), 0, 0, 0), Color.FromArgb(0, 0, 0, 0)), null, new Rect(f.X, f.Y, f.Width, 14));
        var glass = new StreamGeometry();
        using (var ctx = glass.Open())
        {
            ctx.BeginFigure(new Point(f.X, f.Y), true, true);
            ctx.LineTo(new Point(f.X + f.Width * 0.34, f.Y), true, false);
            ctx.LineTo(new Point(f.X + f.Width * 0.22, f.Bottom), true, false);
            ctx.LineTo(new Point(f.X, f.Bottom), true, false);
        }
        glass.Freeze();
        dc.DrawGeometry(Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb((byte)(0x16 * strength), 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
            },
        }), null, glass);
    }

    protected readonly record struct Seg(Rect Rect, int Column, int Step, double Fraction, int Kind);

    /// <summary>
    /// Every segment's rectangle. Kind is 1 above the line, -1 below it (stereo up and down) and 0 for a reflection.
    /// Each segment's gap is on its far side, so a clip at a whole number of segments shows whole segments.
    /// </summary>
    protected static IEnumerable<Seg> SegmentsOf(SpectrumLayout l, double gap)
    {
        double sp = l.SegmentPitch;
        for (int i = 0; i < l.Columns; i++)
        {
            double x = l.Left(i);
            for (int j = 0; j < l.Segments; j++)
            {
                double fraction = (j + 0.5) / l.Segments;
                yield return new Seg(new Rect(x, l.UpBase - (j + 1) * sp + gap, l.Bar, sp - gap), i, j, fraction, 1);
                if (l.Split) yield return new Seg(new Rect(x, l.DownBase + j * sp, l.Bar, sp - gap), i, j, fraction, -1);
                else if (l.Reflect > 0)
                    yield return new Seg(new Rect(x, l.DownBase + j * sp * l.Reflect, l.Bar, (sp - gap) * l.Reflect), i, j, fraction, 0);
            }
        }
    }

    /// <summary>The segment a peak marker lights, or null when there's no peak.</summary>
    protected static Rect? PeakSegment(SpectrumLayout l, float peak, int column, bool up, double gap, out int step)
    {
        step = l.Lit(peak) - 1;
        if (step < 0) return null;
        double sp = l.SegmentPitch;
        return up
            ? new Rect(l.Left(column), l.UpBase - (step + 1) * sp + gap, l.Bar, sp - gap)
            : new Rect(l.Left(column), l.DownBase + step * sp, l.Bar, sp - gap);
    }

    /// <summary>A brush that runs from <paramref name="tip"/> at a bar's full height to <paramref name="root"/> at the line.</summary>
    protected static Brush BarGradient(SpectrumLayout l, bool up, params (double Offset, Color Color)[] stops)
    {
        double tipY = up ? l.UpBase - l.Up : l.DownBase + l.Down;
        double rootY = up ? l.UpBase : l.DownBase;
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, tipY), EndPoint = new Point(0, rootY),
        };
        foreach (var (offset, color) in stops) brush.GradientStops.Add(new GradientStop(color, offset));
        brush.Freeze();
        return brush;
    }

    protected static Color Gradient((double At, Color Color)[] stops, double t)
    {
        t = Math.Clamp(t, 0, 1);
        for (int k = 1; k < stops.Length; k++)
        {
            if (t <= stops[k].At)
            {
                double span = stops[k].At - stops[k - 1].At;
                return Mix(stops[k - 1].Color, stops[k].Color, span <= 0 ? 1 : (t - stops[k - 1].At) / span);
            }
        }
        return stops[^1].Color;
    }

    protected static Color Hsv(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        double c = value * saturation, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = value - c;
        var (r, g, b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    protected static Rect Grow(Rect r, double dx, double dy) => new(r.X - dx, r.Y - dy, r.Width + 2 * dx, r.Height + 2 * dy);

    public static FormattedText Text(string text, double size, Brush brush, FontWeight weight, double pixelsPerDip, string family = "Segoe UI") =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(family), FontStyles.Normal, weight, FontStretches.Normal), size, brush, null,
            TextFormattingMode.Ideal, pixelsPerDip);

    /// <summary>Smooths a line through the points (quadratic curves through the midpoints).</summary>
    protected static void Through(StreamGeometryContext ctx, Point[] p)
    {
        for (int i = 1; i < p.Length - 1; i++)
            ctx.QuadraticBezierTo(p[i], new Point((p[i].X + p[i + 1].X) / 2, (p[i].Y + p[i + 1].Y) / 2), true, true);
        ctx.LineTo(p[^1], true, true);
    }

    /// <summary>
    /// For each label frequency, the column showing the nearest band (one per half for mirrored patterns), so
    /// labels can sit under the right bars.
    /// </summary>
    protected static IEnumerable<(int Column, string Text)> FrequencyLabels(SpectrumLayout l)
    {
        (double Hz, string Text)[] labels =
        {
            (31.5, "31"), (63, "63"), (125, "125"), (250, "250"), (500, "500"),
            (1000, "1K"), (2000, "2K"), (4000, "4K"), (8000, "8K"), (16000, "16K"),
        };
        var ranges = l.Pattern is "Mirror" or "Sides"
            ? new[] { (0, l.Columns / 2), (l.Columns / 2, l.Columns) }
            : new[] { (0, l.Columns) };
        foreach (var (from, to) in ranges)
        {
            var used = new HashSet<int>();
            foreach (var (hz, text) in labels)
            {
                int best = -1;
                double bestDistance = double.MaxValue;
                for (int i = from; i < to; i++)
                {
                    double d = Math.Abs(Math.Log2(l.ColumnHz(i) / hz));
                    if (d < bestDistance) (best, bestDistance) = (i, d);
                }
                if (best >= 0 && bestDistance < 0.6 && used.Add(best)) yield return (best, text);
            }
        }
    }
}

// ====================================================================== Hi-fi LED

/// <summary>Classic hi-fi LED segments: green, then yellow, then red at the top, with peak markers.</summary>
internal sealed class LedDesign : SpectrumDesign
{
    private const double Gap = 1.6;
    private Brush[] _peak = Array.Empty<Brush>();

    public override int Columns => 32;
    public override int Segments => 16;
    public override double BarFill => 0.78;
    public override double ClipSide(SpectrumLayout l) => 1.5;
    public override double ClipOverTop(SpectrumLayout l) => 1;

    private static Color Zone(double f) => f < 0.6 ? Hex(0x2BE05A) : f < 0.84 ? Hex(0xF6D23A) : Hex(0xFF3B2F);

    public override void Prepare(SpectrumLayout l)
    {
        _peak = new Brush[Math.Max(1, l.Segments)];
        for (int j = 0; j < _peak.Length; j++) _peak[j] = Brush(Mix(Zone((j + 0.5) / Math.Max(1, l.Segments)), Colors.White, 0.35));
    }

    public override void DrawFace(DrawingContext dc, SpectrumLayout l)
    {
        dc.DrawRectangle(Vertical(Hex(0x0B0D0B), Hex(0x040504)), null, l.Face);
        foreach (var s in SegmentsOf(l, Gap))
            dc.DrawRectangle(Brush(Mix(Zone(s.Fraction), Colors.Black, s.Kind == 0 ? 0.95 : 0.86)), null, s.Rect);
    }

    public override void DrawLit(DrawingContext dc, SpectrumLayout l)
    {
        foreach (var s in SegmentsOf(l, Gap))
        {
            var c = Zone(s.Fraction);
            if (s.Kind == 0)
            {
                dc.DrawRectangle(Brush(WithAlpha(c, (byte)(0x48 * (1 - s.Fraction)))), null, s.Rect);
                continue;
            }
            dc.DrawRectangle(Brush(WithAlpha(c, 0x30)), null, Grow(s.Rect, 1.3, 1));
            dc.DrawRectangle(Vertical(Mix(c, Colors.White, 0.35), c), null, s.Rect);
        }
    }

    public override void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f)
    {
        for (int i = 0; i < l.Columns; i++)
        {
            if (PeakSegment(l, f.PeakUp[i], i, true, Gap, out int j) is { } up) dc.DrawRectangle(_peak[j], null, up);
            if (l.Split && PeakSegment(l, f.PeakDown[i], i, false, Gap, out j) is { } down) dc.DrawRectangle(_peak[j], null, down);
        }
    }
}

// ====================================================================== Rainbow

/// <summary>Glossy segments in rainbow colors from bass to treble, reflected in a shiny floor.</summary>
internal sealed class RainbowDesign : SpectrumDesign
{
    private const double Gap = 2;
    private Color[] _colors = Array.Empty<Color>();
    private Brush[] _peak = Array.Empty<Brush>();

    public override int Columns => 24;
    public override int Segments => 14;
    public override double BarFill => 0.8;
    public override double Reflection => 0.34;
    public override double ClipSide(SpectrumLayout l) => 1.5;
    public override double ClipOverTop(SpectrumLayout l) => 1;

    public override void Prepare(SpectrumLayout l)
    {
        _colors = new Color[l.Columns];
        _peak = new Brush[l.Columns];
        for (int i = 0; i < l.Columns; i++)
        {
            _colors[i] = Hsv(262 - 300 * l.BandFraction(i), 0.8, 1);
            _peak[i] = Brush(Mix(_colors[i], Colors.White, 0.6));
        }
    }

    public override void DrawFace(DrawingContext dc, SpectrumLayout l)
    {
        dc.DrawRectangle(Vertical(Hex(0x08070E), Hex(0x020205)), null, l.Face);
        if (l.Reflect > 0)
            dc.DrawRectangle(Vertical(Color.FromArgb(0x18, 0x60, 0x70, 0xFF), Color.FromArgb(0, 0x60, 0x70, 0xFF)), null,
                new Rect(l.Face.X, l.DownBase, l.Face.Width, l.Face.Bottom - l.DownBase));
        foreach (var s in SegmentsOf(l, Gap))
            dc.DrawRoundedRectangle(Brush(WithAlpha(_colors[s.Column], s.Kind == 0 ? (byte)0x08 : (byte)0x16)), null, s.Rect, 1.5, 1.5);
    }

    public override void DrawLit(DrawingContext dc, SpectrumLayout l)
    {
        var body = new Brush[l.Columns];
        for (int i = 0; i < l.Columns; i++)
        {
            var c = _colors[i];
            body[i] = Frozen(new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops = { new GradientStop(Mix(c, Colors.White, 0.4), 0), new GradientStop(c, 0.55), new GradientStop(Mix(c, Colors.Black, 0.2), 1) },
            });
        }
        var gloss = Brush(Color.FromArgb(0x50, 255, 255, 255));
        foreach (var s in SegmentsOf(l, Gap))
        {
            var c = _colors[s.Column];
            if (s.Kind == 0)
            {
                dc.DrawRoundedRectangle(Brush(WithAlpha(c, (byte)(0x60 * (1 - s.Fraction)))), null, s.Rect, 1.5, 1.5);
                continue;
            }
            dc.DrawRoundedRectangle(Brush(WithAlpha(c, 0x38)), null, Grow(s.Rect, 1.4, 1), 2, 2);
            dc.DrawRoundedRectangle(body[s.Column], null, s.Rect, 1.5, 1.5);
            dc.DrawRectangle(gloss, null, new Rect(s.Rect.X + 1, s.Rect.Y + 0.6, s.Rect.Width - 2, s.Rect.Height * 0.38));
        }
    }

    public override void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f)
    {
        for (int i = 0; i < l.Columns; i++)
        {
            if (PeakSegment(l, f.PeakUp[i], i, true, Gap, out _) is { } up) dc.DrawRoundedRectangle(_peak[i], null, up, 1.5, 1.5);
            if (l.Split && PeakSegment(l, f.PeakDown[i], i, false, Gap, out _) is { } down) dc.DrawRoundedRectangle(_peak[i], null, down, 1.5, 1.5);
        }
    }
}

// ====================================================================== Arcade

/// <summary>Chunky blocks colored by height, red at the bottom to blue at the top, with floating white peaks.</summary>
internal sealed class ArcadeDesign : SpectrumDesign
{
    private const double Gap = 1.3;
    private static readonly (double, Color)[] Rows =
    {
        (0, Hex(0xFF2A2A)), (0.22, Hex(0xFF8A1C)), (0.42, Hex(0xFFE53B)), (0.62, Hex(0x4BE34B)), (0.8, Hex(0x2BD9E6)), (1, Hex(0x3B6BFF)),
    };
    private readonly Brush _peak = Brush(Hex(0xF6F6F6));

    public override int Columns => 40;
    public override int Segments => 24;
    public override double BarFill => 0.84;

    public override void DrawFace(DrawingContext dc, SpectrumLayout l)
    {
        dc.DrawRectangle(Brushes.Black, null, l.Face);
        foreach (var s in SegmentsOf(l, Gap))
            dc.DrawRectangle(Brush(WithAlpha(Gradient(Rows, s.Fraction), 0x12)), null, s.Rect);
    }

    public override void DrawLit(DrawingContext dc, SpectrumLayout l)
    {
        foreach (var s in SegmentsOf(l, Gap)) dc.DrawRectangle(Brush(Gradient(Rows, s.Fraction)), null, s.Rect);
    }

    public override void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f)
    {
        double thick = Math.Max(1.5, (l.SegmentPitch - Gap) * 0.55);
        for (int i = 0; i < l.Columns; i++)
        {
            if (PeakSegment(l, f.PeakUp[i], i, true, Gap, out _) is { } up) dc.DrawRectangle(_peak, null, new Rect(up.X, up.Y, up.Width, thick));
            if (l.Split && PeakSegment(l, f.PeakDown[i], i, false, Gap, out _) is { } down)
                dc.DrawRectangle(_peak, null, new Rect(down.X, down.Bottom - thick, down.Width, thick));
        }
    }

    public override void DrawGlass(DrawingContext dc, SpectrumLayout l) => Glass(dc, l.Face, 0.6);
}

// ====================================================================== Fine lines

/// <summary>A dense comb of thin glowing lines, white-hot at the tips and fading to ember at the base.</summary>
internal sealed class LinesDesign : SpectrumDesign
{
    private static readonly (double, Color)[] Heat =
    {
        (0, Hex(0xFFF8E8)), (0.22, Hex(0xFFD486)), (0.5, Hex(0xFF8E2E)), (0.8, Hex(0xC2470F)), (1, Hex(0x5A1A05)),
    };

    public override int Columns => 176;
    public override double BarFill => 0.42;
    public override Thickness PaddingFor(string pattern) => new(8, 6, 8, 4);
    public override double ClipSide(SpectrumLayout l) => (l.Pitch - l.Bar) / 2;
    public override double ClipOverTop(SpectrumLayout l) => 1.5;

    public override void DrawFace(DrawingContext dc, SpectrumLayout l)
    {
        dc.DrawRectangle(Brushes.Black, null, l.Face);
        var haze = Color.FromRgb(0xFF, 0x6A, 0x1A);
        if (l.Split)
        {
            dc.DrawRectangle(Vertical(WithAlpha(haze, 0), WithAlpha(haze, 0x14)), null, new Rect(l.Face.X, l.UpBase - 20, l.Face.Width, 20));
            dc.DrawRectangle(Vertical(WithAlpha(haze, 0x14), WithAlpha(haze, 0)), null, new Rect(l.Face.X, l.DownBase, l.Face.Width, 20));
        }
        else dc.DrawRectangle(Vertical(WithAlpha(haze, 0), WithAlpha(haze, 0x16)), null, new Rect(l.Face.X, l.UpBase - 34, l.Face.Width, 34 + l.Face.Bottom - l.UpBase));
    }

    public override void DrawLit(DrawingContext dc, SpectrumLayout l)
    {
        foreach (bool up in l.Split ? new[] { true, false } : new[] { true })
        {
            var heat = BarGradient(l, up, Heat);
            double top = up ? l.UpBase - l.Up : l.DownBase;
            double height = up ? l.Up : l.Down;
            dc.PushOpacity(0.22);
            for (int i = 0; i < l.Columns; i++) dc.DrawRectangle(heat, null, new Rect(l.Area.X + i * l.Pitch, top, l.Pitch, height));
            dc.Pop();
            for (int i = 0; i < l.Columns; i++) dc.DrawRectangle(heat, null, new Rect(l.Left(i), top, l.Bar, height));
        }
    }
}

// ====================================================================== Mountain

/// <summary>A smooth, filled outline of the spectrum, like a mountain range, over a faint grid.</summary>
internal sealed class MountainDesign : SpectrumDesign
{
    private static readonly Color Teal = Hex(0x3FF2D4);
    private Brush _fillUp = null!, _fillDown = null!;
    private readonly Pen _line = Frozen(new Pen(Brush(Hex(0x8CFFEA)), 1.4) { LineJoin = PenLineJoin.Round });
    private readonly Pen _glow = Frozen(new Pen(Brush(WithAlpha(Teal, 0x45)), 4.5) { LineJoin = PenLineJoin.Round });
    private readonly Pen _peakLine = Frozen(new Pen(Brush(Color.FromArgb(0x50, 255, 255, 255)), 1) { LineJoin = PenLineJoin.Round });
    private Point[] _points = Array.Empty<Point>();

    public override int Columns => 120;
    public override bool HasLitLayer => false;
    public override Thickness PaddingFor(string pattern) => new(6, 10, 6, pattern == "UpDown" ? 10 : 6);

    public override void Prepare(SpectrumLayout l)
    {
        _fillUp = BarGradient(l, true, (0, WithAlpha(Teal, 0xA0)), (1, WithAlpha(Teal, 0x08)));
        _fillDown = BarGradient(l, false, (0, WithAlpha(Teal, 0xA0)), (1, WithAlpha(Teal, 0x08)));
        _points = new Point[l.Columns];
    }

    public override void DrawFace(DrawingContext dc, SpectrumLayout l)
    {
        dc.DrawRectangle(Vertical(Hex(0x041615), Hex(0x020909)), null, l.Face);
        var grid = Pen(Hex(0x0E2E2B), 1);
        if (l.Split)
        {
            foreach (double k in new[] { 0.5, 1.0 })
            {
                dc.DrawLine(grid, new Point(l.Face.X, Math.Round(l.UpBase - l.Up * k) + 0.5), new Point(l.Face.Right, Math.Round(l.UpBase - l.Up * k) + 0.5));
                dc.DrawLine(grid, new Point(l.Face.X, Math.Round(l.DownBase + l.Down * k) - 0.5), new Point(l.Face.Right, Math.Round(l.DownBase + l.Down * k) - 0.5));
            }
            dc.DrawLine(Pen(Hex(0x1C5A54), 1), new Point(l.Face.X, l.UpBase + 1), new Point(l.Face.Right, l.UpBase + 1));
        }
        else
        {
            for (int k = 1; k <= 3; k++)
            {
                double y = Math.Round(l.UpBase - l.Up * k / 4) + 0.5;
                dc.DrawLine(grid, new Point(l.Face.X, y), new Point(l.Face.Right, y));
            }
        }
        var label = Brush(Hex(0x2A6A64));
        foreach (var (column, text) in FrequencyLabels(l))
        {
            if (text is not ("63" or "250" or "1K" or "4K" or "16K")) continue;
            double x = Math.Round(l.CenterX(column)) + 0.5;
            dc.DrawLine(grid, new Point(x, l.Face.Y), new Point(x, l.Face.Bottom));
            if (l.Split) continue;
            var t = Text(text, 7, label, FontWeights.SemiBold, l.PixelsPerDip);
            dc.DrawText(t, new Point(x + 3 + t.Width > l.Face.Right - 4 ? x - 3 - t.Width : x + 3, l.Face.Y + 3));
        }
    }

    public override void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f)
    {
        DrawRange(dc, l, f.Up, f.PeakUp, true);
        if (l.Split) DrawRange(dc, l, f.Down, f.PeakDown, false);
    }

    private void DrawRange(DrawingContext dc, SpectrumLayout l, float[] values, float[] peaks, bool up)
    {
        double baseY = up ? l.UpBase : l.DownBase, sign = up ? -1 : 1;
        for (int i = 0; i < l.Columns; i++) _points[i] = new Point(l.CenterX(i), baseY + sign * l.Height(values[i]));
        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(l.Face.X, baseY), true, true);
            ctx.LineTo(new Point(l.Face.X, _points[0].Y), false, false);
            ctx.LineTo(_points[0], false, false);
            Through(ctx, _points);
            ctx.LineTo(new Point(l.Face.Right, _points[^1].Y), false, false);
            ctx.LineTo(new Point(l.Face.Right, baseY), false, false);
        }
        area.Freeze();
        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(_points[0], false, false);
            Through(ctx, _points);
        }
        line.Freeze();
        for (int i = 0; i < l.Columns; i++) _points[i] = new Point(l.CenterX(i), baseY + sign * l.Height(peaks[i]));
        var peak = new StreamGeometry();
        using (var ctx = peak.Open())
        {
            ctx.BeginFigure(_points[0], false, false);
            Through(ctx, _points);
        }
        peak.Freeze();
        dc.DrawGeometry(up ? _fillUp : _fillDown, null, area);
        dc.DrawGeometry(null, _peakLine, peak);
        dc.DrawGeometry(null, _glow, line);
        dc.DrawGeometry(null, _line, line);
    }
}

// ====================================================================== Acrylic

/// <summary>Stacks of glowing acrylic slabs seen slightly from above, with a red slab marking each peak.</summary>
internal sealed class AcrylicDesign : SpectrumDesign
{
    private static readonly Color PeakColor = Hex(0xFF2A20);
    private double _dx, _front, _top;
    private Brush _peakFront = null!, _peakTop = null!, _peakGlow = null!;

    public override int Columns => 16;
    public override int Segments => 12;
    public override double BarFill => 0.7;
    public override Thickness PaddingFor(string pattern) => new(10, 8, 16, 6);
    public override double ClipSide(SpectrumLayout l) => 3;
    public override double ClipRight(SpectrumLayout l) => _dx + 1;
    public override double ClipOverTop(SpectrumLayout l) => 2;

    private static Color Zone(double f) => f < 0.6 ? Hex(0x2EF07A) : f < 0.85 ? Hex(0xFFD640) : Hex(0xFF7A2E);

    public override void Prepare(SpectrumLayout l)
    {
        double sp = l.SegmentPitch;
        _dx = Math.Min(7, l.Bar * 0.14);
        _front = Math.Max(1.4, sp * 0.3);
        _top = sp * 0.42;
        _peakFront = Vertical(Mix(PeakColor, Colors.White, 0.45), PeakColor);
        _peakTop = Brush(WithAlpha(PeakColor, 0x90));
        _peakGlow = Brush(WithAlpha(PeakColor, 0x40));
    }

    /// <summary>The bottom of the band a slab sits in: its front edge rests there.</summary>
    private static double Floor(SpectrumLayout l, int step, bool up) =>
        up ? l.UpBase - step * l.SegmentPitch : l.DownBase + (step + 1) * l.SegmentPitch;

    private void Slab(DrawingContext dc, double x, double floor, double bar, Brush front, Brush top, Brush? glow, Pen? edge)
    {
        double frontTop = floor - _front;
        if (glow != null) dc.DrawRectangle(glow, null, new Rect(x - 2, frontTop - _top - 1.5, bar + _dx + 4, _front + _top + 3));
        var face = new StreamGeometry();
        using (var ctx = face.Open())
        {
            ctx.BeginFigure(new Point(x, frontTop), true, true);
            ctx.LineTo(new Point(x + _dx, frontTop - _top), true, false);
            ctx.LineTo(new Point(x + bar + _dx, frontTop - _top), true, false);
            ctx.LineTo(new Point(x + bar, frontTop), true, false);
        }
        face.Freeze();
        dc.DrawGeometry(top, edge, face);
        dc.DrawRectangle(front, null, new Rect(x, frontTop, bar, _front));
    }

    public override void DrawFace(DrawingContext dc, SpectrumLayout l)
    {
        dc.DrawRectangle(Vertical(Hex(0x07120B), Hex(0x010302)), null, l.Face);
        var front = Brush(Color.FromArgb(0x1C, 0x9A, 0xFF, 0xC0));
        var top = Brush(Color.FromArgb(0x0C, 0x9A, 0xFF, 0xC0));
        for (int i = 0; i < l.Columns; i++)
        {
            for (int j = 0; j < l.Segments; j++)
            {
                Slab(dc, l.Left(i), Floor(l, j, true), l.Bar, front, top, null, null);
                if (l.Split) Slab(dc, l.Left(i), Floor(l, j, false), l.Bar, front, top, null, null);
            }
        }
    }

    public override void DrawLit(DrawingContext dc, SpectrumLayout l)
    {
        for (int j = 0; j < l.Segments; j++)
        {
            var c = Zone((j + 0.5) / l.Segments);
            var front = Vertical(Mix(c, Colors.White, 0.5), c);
            var top = Vertical(WithAlpha(c, 0x80), WithAlpha(c, 0x38));
            var glow = Brush(WithAlpha(c, 0x24));
            var edge = Pen(WithAlpha(Mix(c, Colors.White, 0.4), 0x90), 0.6);
            for (int i = 0; i < l.Columns; i++)
            {
                Slab(dc, l.Left(i), Floor(l, j, true), l.Bar, front, top, glow, edge);
                if (l.Split) Slab(dc, l.Left(i), Floor(l, j, false), l.Bar, front, top, glow, edge);
            }
        }
    }

    public override void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f)
    {
        for (int i = 0; i < l.Columns; i++)
        {
            int j = l.Lit(f.PeakUp[i]) - 1;
            if (j >= 0) Slab(dc, l.Left(i), Floor(l, j, true), l.Bar, _peakFront, _peakTop, _peakGlow, null);
            if (!l.Split) continue;
            j = l.Lit(f.PeakDown[i]) - 1;
            if (j >= 0) Slab(dc, l.Left(i), Floor(l, j, false), l.Bar, _peakFront, _peakTop, _peakGlow, null);
        }
    }
}

// ====================================================================== Vacuum fluorescent display

/// <summary>
/// An 80s hi-fi vacuum fluorescent display: cyan segments behind a fine mesh, the unlit ones faintly visible,
/// amber peaks and frequency labels.
/// </summary>
internal sealed class VfdDesign : SpectrumDesign
{
    private const double Gap = 2;
    private static readonly Color Cyan = Hex(0x52F7E8);
    private static readonly Color Amber = Hex(0xFFB547);
    private readonly Brush _peak = Vertical(Mix(Amber, Colors.White, 0.4), Amber);
    private readonly Brush _peakGlow = Brush(WithAlpha(Amber, 0x48));

    public override int Columns => 20;
    public override int Segments => 12;
    public override double BarFill => 0.8;
    public override Thickness PaddingFor(string pattern) => new(10, 8, 10, pattern == "UpDown" ? 8 : 18);
    public override double ClipSide(SpectrumLayout l) => 2;
    public override double ClipOverTop(SpectrumLayout l) => 1.5;

    public override void DrawFace(DrawingContext dc, SpectrumLayout l)
    {
        dc.DrawRectangle(Vertical(Hex(0x08222C), Hex(0x03090D)), null, l.Face);
        var ghost = Brush(Color.FromArgb(0x4C, 0x24, 0x63, 0x68));
        foreach (var s in SegmentsOf(l, Gap)) dc.DrawRectangle(ghost, null, s.Rect);
        if (l.Split) return;
        var label = Brush(WithAlpha(Cyan, 0xB0));
        foreach (var (column, text) in FrequencyLabels(l))
        {
            var t = Text(text, 7, label, FontWeights.SemiBold, l.PixelsPerDip);
            dc.DrawText(t, new Point(l.CenterX(column) - t.Width / 2, l.Area.Bottom + 3));
        }
    }

    public override void DrawLit(DrawingContext dc, SpectrumLayout l)
    {
        var glow = Brush(WithAlpha(Cyan, 0x40));
        var lit = Vertical(Mix(Cyan, Colors.White, 0.55), Cyan);
        foreach (var s in SegmentsOf(l, Gap))
        {
            dc.DrawRectangle(glow, null, Grow(s.Rect, 1.6, 1.2));
            dc.DrawRectangle(lit, null, s.Rect);
        }
    }

    public override void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f)
    {
        for (int i = 0; i < l.Columns; i++)
        {
            if (PeakSegment(l, f.PeakUp[i], i, true, Gap, out _) is { } up)
            {
                dc.DrawRectangle(_peakGlow, null, Grow(up, 1.6, 1.2));
                dc.DrawRectangle(_peak, null, up);
            }
            if (l.Split && PeakSegment(l, f.PeakDown[i], i, false, Gap, out _) is { } down)
            {
                dc.DrawRectangle(_peakGlow, null, Grow(down, 1.6, 1.2));
                dc.DrawRectangle(_peak, null, down);
            }
        }
    }

    public override void DrawGlass(DrawingContext dc, SpectrumLayout l)
    {
        // The fine wire mesh in front of a fluorescent display
        var cell = new DrawingGroup();
        using (var g = cell.Open())
        {
            var wire = Pen(Color.FromArgb(0x48, 0, 0, 0), 0.5);
            g.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 2.4, 2.4));
            g.DrawLine(wire, new Point(0, 0.25), new Point(2.4, 0.25));
            g.DrawLine(wire, new Point(0.25, 0), new Point(0.25, 2.4));
        }
        cell.Freeze();
        dc.DrawRectangle(Frozen(new DrawingBrush(cell)
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 2.4, 2.4), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None,
        }), null, l.Face);
        Glass(dc, l.Face, 1);
    }
}

// ====================================================================== Waterfall

/// <summary>
/// A scrolling spectrogram: each moment is a row of color (dark for quiet, through purple and orange to white for
/// loud), and the history drifts upward, so you can see the music's shape over the last two seconds.
/// </summary>
internal sealed class WaterfallDesign : SpectrumDesign
{
    private const int Rows = 64;
    private static readonly (double, Color)[] Heat =
    {
        (0, Hex(0x000000)), (0.14, Hex(0x04051C)), (0.32, Hex(0x2A0E6E)), (0.52, Hex(0x9C1E7E)),
        (0.7, Hex(0xFF4E2E)), (0.86, Hex(0xFFC23A)), (1, Hex(0xFFFFF0)),
    };
    private static readonly uint[] Palette = MakePalette();
    private WriteableBitmap? _bitmap;
    private uint[] _pixels = Array.Empty<uint>();

    public override int Columns => 128;
    public override bool CanSplit => false;
    public override bool HasLitLayer => false;
    public override int SettleFrames => Rows;
    public override Thickness PaddingFor(string pattern) => new(4, 4, 4, 4);

    private static uint[] MakePalette()
    {
        var p = new uint[256];
        for (int k = 0; k < 256; k++)
        {
            var c = Gradient(Heat, k / 255.0);
            p[k] = 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        }
        return p;
    }

    public override void Prepare(SpectrumLayout l)
    {
        _bitmap = new WriteableBitmap(l.Columns, Rows, 96, 96, PixelFormats.Bgra32, null);
        _pixels = new uint[l.Columns * Rows];
        Array.Fill(_pixels, Palette[0]);
        _bitmap.WritePixels(new Int32Rect(0, 0, l.Columns, Rows), _pixels, l.Columns * 4, 0);
    }

    public override void Advance(SpectrumLayout l, SpectrumFrame f)
    {
        if (_bitmap == null) return;
        int n = l.Columns;
        Array.Copy(_pixels, n, _pixels, 0, n * (Rows - 1));
        // A curve keeps the quieter parts dark, so the music's shape stands out
        for (int i = 0; i < n; i++) _pixels[(Rows - 1) * n + i] = Palette[(int)(Math.Pow(Math.Clamp(f.Up[i], 0, 1), 1.5) * 255)];
        _bitmap.WritePixels(new Int32Rect(0, 0, n, Rows), _pixels, n * 4, 0);
    }

    public override void DrawFace(DrawingContext dc, SpectrumLayout l) => dc.DrawRectangle(Brushes.Black, null, l.Face);

    public override void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f)
    {
        if (_bitmap != null) dc.DrawImage(_bitmap, l.Area);
    }

    public override void DrawGlass(DrawingContext dc, SpectrumLayout l)
    {
        if (l.Pattern is "Mirror" or "Sides")
        {
            double x = Math.Round(l.Area.X + l.Area.Width / 2) + 0.5;
            dc.DrawLine(Pen(Color.FromArgb(0x50, 255, 255, 255), 1), new Point(x, l.Face.Y), new Point(x, l.Face.Bottom));
        }
        Glass(dc, l.Face, 0.8);
    }
}

// ====================================================================== Neon skyline

/// <summary>Neon-outlined towers on a synthwave horizon, with a striped sunset sun and a glowing grid floor.</summary>
internal sealed class NeonDesign : SpectrumDesign
{
    private static readonly Color Cyan = Hex(0x3CF2FF);
    private static readonly Color Magenta = Hex(0xFF3CD2);
    private Brush _fillUp = null!, _fillDown = null!;
    private Pen _coreUp = null!, _glowUp = null!, _coreDown = null!, _glowDown = null!;
    private readonly Pen _peak = Frozen(new Pen(Brush(Mix(Cyan, Colors.White, 0.5)), 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private readonly Pen _peakGlow = Frozen(new Pen(Brush(WithAlpha(Cyan, 0x50)), 5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

    public override int Columns => 24;
    public override bool HasLitLayer => false;
    public override double BarFill => 0.6;
    public override Thickness PaddingFor(string pattern) => new(10, 10, 10, pattern == "UpDown" ? 10 : 26);

    public override void Prepare(SpectrumLayout l)
    {
        _fillUp = BarGradient(l, true, (0, WithAlpha(Cyan, 0x30)), (1, WithAlpha(Magenta, 0x20)));
        _fillDown = BarGradient(l, false, (0, WithAlpha(Cyan, 0x30)), (1, WithAlpha(Magenta, 0x20)));
        var up = BarGradient(l, true, (0, Cyan), (1, Magenta));
        var down = BarGradient(l, false, (0, Cyan), (1, Magenta));
        var upGlow = BarGradient(l, true, (0, WithAlpha(Cyan, 0x48)), (1, WithAlpha(Magenta, 0x48)));
        var downGlow = BarGradient(l, false, (0, WithAlpha(Cyan, 0x48)), (1, WithAlpha(Magenta, 0x48)));
        _coreUp = Frozen(new Pen(up, 1.5) { LineJoin = PenLineJoin.Round });
        _coreDown = Frozen(new Pen(down, 1.5) { LineJoin = PenLineJoin.Round });
        _glowUp = Frozen(new Pen(upGlow, 5) { LineJoin = PenLineJoin.Round });
        _glowDown = Frozen(new Pen(downGlow, 5) { LineJoin = PenLineJoin.Round });
    }

    public override void DrawFace(DrawingContext dc, SpectrumLayout l)
    {
        var f = l.Face;
        dc.DrawRectangle(Vertical(Hex(0x0C031C), Hex(0x2C0B40)), null, f);
        double cx = l.Area.X + l.Area.Width / 2;
        if (l.Split)
        {
            dc.DrawLine(Pen(WithAlpha(Magenta, 0x50), 4), new Point(f.X, l.UpBase + 1), new Point(f.Right, l.UpBase + 1));
            dc.DrawLine(Pen(Magenta, 1), new Point(f.X, l.UpBase + 1), new Point(f.Right, l.UpBase + 1));
            return;
        }

        // A striped sunset sun sitting on the horizon
        double horizon = l.UpBase, r = l.Up * 0.62;
        dc.PushClip(Frozen(new RectangleGeometry(new Rect(f.X, f.Y, f.Width, horizon - f.Y))));
        dc.DrawEllipse(Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops = { new GradientStop(Color.FromArgb(0x90, 0xFF, 0xE3, 0x6A), 0), new GradientStop(Color.FromArgb(0x90, 0xFF, 0x4F, 0xA3), 0.75) },
        }), null, new Point(cx, horizon), r, r);
        var sky = Hex(0x26093A);
        for (int k = 0; k < 4; k++)
        {
            double y = horizon - r * (0.52 - k * 0.13);
            dc.DrawRectangle(Brush(sky), null, new Rect(cx - r, y, 2 * r, 1.2 + k * 1.1));
        }
        dc.Pop();

        // The grid floor, running off to a vanishing point on the horizon
        var floor = new Rect(f.X, horizon, f.Width, f.Bottom - horizon);
        dc.DrawRectangle(Vertical(Hex(0x1C0634), Hex(0x060110)), null, floor);
        dc.PushClip(Frozen(new RectangleGeometry(floor)));
        var line = Pen(WithAlpha(Magenta, 0x70), 1);
        for (int k = 1; k <= 6; k++)
        {
            double y = horizon + floor.Height * Math.Pow(k / 6.0, 1.8);
            dc.DrawLine(line, new Point(f.X, y), new Point(f.Right, y));
        }
        for (int k = -14; k <= 14; k++)
            dc.DrawLine(line, new Point(cx + k * 9, horizon), new Point(cx + k * 70, f.Bottom + 10));
        dc.Pop();
        dc.DrawLine(Pen(WithAlpha(Magenta, 0x60), 4), new Point(f.X, horizon), new Point(f.Right, horizon));
        dc.DrawLine(Pen(Mix(Magenta, Colors.White, 0.3), 1.2), new Point(f.X, horizon), new Point(f.Right, horizon));
    }

    public override void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f)
    {
        for (int i = 0; i < l.Columns; i++)
        {
            double x = l.Left(i);
            double h = l.Height(f.Up[i]);
            if (h >= 0.8)
            {
                var r = new Rect(x, l.UpBase - h, l.Bar, h);
                dc.DrawRectangle(_fillUp, _glowUp, r);
                dc.DrawRectangle(null, _coreUp, r);
            }
            if (f.PeakUp[i] > 0.01f)
            {
                double y = l.UpBase - l.Height(f.PeakUp[i]) - 3;
                dc.DrawLine(_peakGlow, new Point(x + 1, y), new Point(x + l.Bar - 1, y));
                dc.DrawLine(_peak, new Point(x + 1, y), new Point(x + l.Bar - 1, y));
            }
            if (!l.Split) continue;
            double d = l.Height(f.Down[i]);
            if (d >= 0.8)
            {
                var r = new Rect(x, l.DownBase, l.Bar, d);
                dc.DrawRectangle(_fillDown, _glowDown, r);
                dc.DrawRectangle(null, _coreDown, r);
            }
            if (f.PeakDown[i] > 0.01f)
            {
                double y = l.DownBase + l.Height(f.PeakDown[i]) + 3;
                dc.DrawLine(_peakGlow, new Point(x + 1, y), new Point(x + l.Bar - 1, y));
                dc.DrawLine(_peak, new Point(x + 1, y), new Point(x + l.Bar - 1, y));
            }
        }
    }

    public override void DrawGlass(DrawingContext dc, SpectrumLayout l) => Glass(dc, l.Face, 0.7);
}

// ====================================================================== Album colors

/// <summary>Soft rounded bars in the album cover's color, resting as a row of dots when it's quiet.</summary>
internal sealed class AlbumDesign : SpectrumDesign
{
    private Brush _up = null!, _down = null!, _peak = null!;
    private Color _accent;

    public override int Columns => 36;
    public override bool HasLitLayer => false;
    public override double BarFill => 0.55;
    public override Thickness PaddingFor(string pattern) => new(10, 9, 10, 9);

    public override void Prepare(SpectrumLayout l)
    {
        _accent = Vivid(l.Accent);
        var light = Mix(_accent, Colors.White, 0.55);
        var deep = Mix(_accent, Colors.Black, 0.3);
        _up = BarGradient(l, true, (0, light), (0.45, _accent), (1, deep));
        _down = BarGradient(l, false, (0, light), (0.45, _accent), (1, deep));
        _peak = Brush(Mix(_accent, Colors.White, 0.7));
    }

    public override void DrawFace(DrawingContext dc, SpectrumLayout l)
    {
        dc.DrawRectangle(Vertical(Hex(0x101014), Hex(0x070709)), null, l.Face);
        double y = l.Split ? l.UpBase : l.Face.Bottom;
        dc.DrawEllipse(Frozen(new RadialGradientBrush
        {
            GradientStops = { new GradientStop(WithAlpha(_accent, 0x34), 0), new GradientStop(WithAlpha(_accent, 0), 1) },
        }), null, new Point(l.Face.X + l.Face.Width / 2, y), l.Face.Width * 0.55, l.Face.Height * 0.7);
    }

    public override void DrawFrame(DrawingContext dc, SpectrumLayout l, SpectrumFrame f)
    {
        double w = l.Bar, r = w / 2;
        for (int i = 0; i < l.Columns; i++)
        {
            double x = l.Left(i);
            double h = Math.Max(w, l.Height(f.Up[i]));
            dc.DrawRoundedRectangle(_up, null, new Rect(x, l.UpBase - h, w, h), r, r);
            double p = l.Height(f.PeakUp[i]);
            if (p > h + w * 0.6) dc.DrawEllipse(_peak, null, new Point(x + r, l.UpBase - p - r), r * 0.8, r * 0.8);
            if (!l.Split) continue;
            double d = Math.Max(w, l.Height(f.Down[i]));
            dc.DrawRoundedRectangle(_down, null, new Rect(x, l.DownBase, w, d), r, r);
            p = l.Height(f.PeakDown[i]);
            if (p > d + w * 0.6) dc.DrawEllipse(_peak, null, new Point(x + r, l.DownBase + p + r), r * 0.8, r * 0.8);
        }
    }
}
