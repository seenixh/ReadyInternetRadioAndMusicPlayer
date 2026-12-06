using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>
/// The glass tuning scale of the radio widget: printed FM/AM scales, a marker per station and the red needle.
/// </summary>
public sealed class TuningDial : FrameworkElement
{
    public static readonly DependencyProperty NeedlePositionProperty = DependencyProperty.Register(
        nameof(NeedlePosition), typeof(double), typeof(TuningDial),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StationCountProperty = DependencyProperty.Register(
        nameof(StationCount), typeof(int), typeof(TuningDial),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighlightIndexProperty = DependencyProperty.Register(
        nameof(HighlightIndex), typeof(int), typeof(TuningDial),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
        nameof(IsOn), typeof(bool), typeof(TuningDial),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double Pad = 16;
    private const int MaxMarkers = 240;

    private static readonly Typeface Serif = new(new FontFamily("Georgia"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface SerifBold = new(new FontFamily("Georgia"), FontStyles.Italic, FontWeights.Bold, FontStretches.Normal);

    public double NeedlePosition { get => (double)GetValue(NeedlePositionProperty); set => SetValue(NeedlePositionProperty, value); }
    public int StationCount { get => (int)GetValue(StationCountProperty); set => SetValue(StationCountProperty, value); }
    public int HighlightIndex { get => (int)GetValue(HighlightIndexProperty); set => SetValue(HighlightIndexProperty, value); }
    public bool IsOn { get => (bool)GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }

    /// <summary>Raised when the scale is clicked, with the clicked position (0..1).</summary>
    public event EventHandler<double>? PositionClicked;

    /// <summary>Raised while hovering, with the hovered position (0..1).</summary>
    public event EventHandler<double>? PositionHovered;

    public TuningDial()
    {
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;
    }

    public static double PositionFor(int index, int count) =>
        count <= 1 ? 0.5 : Math.Clamp((double)index / (count - 1), 0, 1);

    private double FractionAt(Point p) =>
        Math.Clamp((p.X - Pad) / Math.Max(1, ActualWidth - 2 * Pad), 0, 1);

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        PositionClicked?.Invoke(this, FractionAt(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true; // don't start a window drag from the dial
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        PositionHovered?.Invoke(this, FractionAt(e.GetPosition(this)));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 30) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        bool on = IsOn;

        // Transparent hit area so clicks anywhere on the glass register.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        var ink = new SolidColorBrush(on ? Color.FromRgb(0x4A, 0x2A, 0x0E) : Color.FromRgb(0x9C, 0x8A, 0x6C));
        var faint = new SolidColorBrush(on ? Color.FromArgb(0xB0, 0x5A, 0x38, 0x18) : Color.FromArgb(0x90, 0x8A, 0x7A, 0x60));
        var tickPen = new Pen(ink, 1);
        var faintPen = new Pen(faint, 1);
        double span = w - 2 * Pad;

        // ---- FM scale (top)
        double fmBase = h * 0.36;
        DrawText(dc, "FM", Pad - 12, h * 0.07, 8.5, SerifBold, faint, dpi, center: false);
        DrawText(dc, "MHz", w - Pad - 8, h * 0.07, 8, Serif, faint, dpi, center: false);
        for (int i = 0; i <= 40; i++)
        {
            double x = Pad + span * i / 40.0;
            bool major = i % 4 == 0;
            dc.DrawLine(major ? tickPen : faintPen, new Point(x, fmBase), new Point(x, fmBase - (major ? 8 : 4)));
            if (major && i > 0 && i < 40)
                DrawText(dc, (88 + i / 2).ToString(CultureInfo.InvariantCulture), x, fmBase - 20, 10, Serif, ink, dpi);
        }
        dc.DrawLine(tickPen, new Point(Pad, fmBase), new Point(w - Pad, fmBase));

        // ---- AM scale (bottom)
        double amBase = h * 0.70;
        dc.DrawLine(faintPen, new Point(Pad, amBase), new Point(w - Pad, amBase));
        int[] am = { 55, 60, 70, 80, 100, 120, 140, 160 };
        for (int i = 0; i < am.Length; i++)
        {
            double x = Pad + span * (i + 0.5) / am.Length;
            dc.DrawLine(faintPen, new Point(x, amBase), new Point(x, amBase + 4));
            DrawText(dc, am[i].ToString(CultureInfo.InvariantCulture), x, amBase + 6, 8.5, Serif, faint, dpi);
        }
        DrawText(dc, "AM", Pad - 12, amBase + 6, 8, SerifBold, faint, dpi, center: false);
        DrawText(dc, "KC", w - Pad - 4, amBase + 6, 7.5, Serif, faint, dpi, center: false);

        // ---- station markers
        int count = StationCount;
        if (count > 0 && count <= MaxMarkers)
        {
            var marker = new SolidColorBrush(on ? Color.FromArgb(0xC0, 0x7A, 0x24, 0x10) : Color.FromArgb(0x90, 0x70, 0x60, 0x48));
            var markerHi = new SolidColorBrush(on ? Color.FromRgb(0xC0, 0x1E, 0x10) : Color.FromRgb(0x90, 0x60, 0x40));
            double y = (fmBase + amBase) / 2;
            double size = count > 120 ? 2 : count > 60 ? 2.6 : 3.2;
            for (int i = 0; i < count; i++)
            {
                double x = Pad + span * PositionFor(i, count);
                bool hi = i == HighlightIndex;
                dc.DrawRoundedRectangle(hi ? markerHi : marker, null,
                    new Rect(x - size / 2, y - (hi ? 6 : 4), size, hi ? 12 : 8), size / 2, size / 2);
            }
        }
        else if (count > MaxMarkers)
        {
            double y = (fmBase + amBase) / 2;
            dc.DrawRectangle(faint, null, new Rect(Pad, y - 1, span, 2));
        }

        // ---- needle
        double nx = Pad + span * Math.Clamp(NeedlePosition, 0, 1);
        if (on)
        {
            var glow = new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0x30, 0x10)), 7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(glow, new Point(nx, 5), new Point(nx, h - 5));
        }
        var needle = new Pen(new SolidColorBrush(on ? Color.FromRgb(0xD8, 0x1B, 0x10) : Color.FromRgb(0x8A, 0x2A, 0x20)), 2.2)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        dc.DrawLine(needle, new Point(nx, 4), new Point(nx, h - 4));
    }

    private static void DrawText(DrawingContext dc, string text, double x, double y, double size, Typeface face, Brush brush, double dpi, bool center = true)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, dpi);
        dc.DrawText(ft, new Point(center ? x - ft.Width / 2 : x, y));
    }
}

/// <summary>
/// A "magic eye" tuning indicator: a glowing green fan whose shadow narrows when a station is locked in.
/// </summary>
public sealed class MagicEye : FrameworkElement
{
    public static readonly DependencyProperty OpennessProperty = DependencyProperty.Register(
        nameof(Openness), typeof(double), typeof(MagicEye),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GlowProperty = DependencyProperty.Register(
        nameof(Glow), typeof(double), typeof(MagicEye),
        new FrameworkPropertyMetadata(0.2, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 = fully closed (strong signal), 1 = wide open (no signal).</summary>
    public double Openness { get => (double)GetValue(OpennessProperty); set => SetValue(OpennessProperty, value); }

    /// <summary>Brightness of the phosphor, 0..1.</summary>
    public double Glow { get => (double)GetValue(GlowProperty); set => SetValue(GlowProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 6) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = size / 2;
        double glow = Math.Clamp(Glow, 0, 1);

        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x10)), null, c, r, r);

        byte Lerp(byte a, byte b) => (byte)(a + (b - a) * glow);
        var phosphor = new RadialGradientBrush(
            Color.FromRgb(Lerp(0x1A, 0xB8), Lerp(0x3A, 0xFF), Lerp(0x22, 0xB0)),
            Color.FromRgb(Lerp(0x0C, 0x1F), Lerp(0x22, 0x9A), Lerp(0x10, 0x45)));
        double ir = r * 0.86;
        dc.DrawEllipse(phosphor, null, c, ir, ir);

        // Shadow wedge, centered at the top.
        double sweep = 12 + 150 * Math.Clamp(Openness, 0, 1);
        double a0 = (-90 - sweep / 2) * Math.PI / 180;
        double a1 = (-90 + sweep / 2) * Math.PI / 180;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(c, true, true);
            ctx.LineTo(new Point(c.X + ir * Math.Cos(a0), c.Y + ir * Math.Sin(a0)), false, false);
            ctx.ArcTo(new Point(c.X + ir * Math.Cos(a1), c.Y + ir * Math.Sin(a1)), new Size(ir, ir), 0, sweep > 180, SweepDirection.Clockwise, false, false);
        }
        geo.Freeze();
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0xE8, 0x06, 0x14, 0x08)), null, geo);

        // Center cap and glass highlight.
        dc.DrawEllipse(new RadialGradientBrush(Color.FromRgb(0x50, 0x50, 0x48), Color.FromRgb(0x14, 0x14, 0x12)), null, c, r * 0.3, r * 0.3);
        var shine = new RadialGradientBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF))
        {
            Center = new Point(0.35, 0.3),
            GradientOrigin = new Point(0.35, 0.3),
            RadiusX = 0.5,
            RadiusY = 0.5,
        };
        dc.DrawEllipse(shine, null, c, r, r);
    }
}
