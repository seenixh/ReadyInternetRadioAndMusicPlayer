using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using static InternetRadio.Controls.VuMeterDeck;

namespace InternetRadio.Controls;

/// <summary>
/// The radio's play and stop knob: a metal knob like the equalizer's LEVEL knob. Its pointer turns from the stop mark to
/// the play mark when the radio plays, and back when it stops; the mark it points at is lit. Put it in a button's
/// template, so a click works it.
/// </summary>
public sealed class PowerKnob : FrameworkElement
{
    private const double KnobWidth = 62, KnobHeight = 50;
    private const double Radius = 19;
    private static readonly Point Center = new(KnobWidth / 2, 28);
    private const double OffAngle = -50, OnAngle = 50;
    private static readonly Duration Turn = new(TimeSpan.FromMilliseconds(260));

    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
        nameof(IsOn), typeof(bool), typeof(PowerKnob), new PropertyMetadata(false, (d, _) => ((PowerKnob)d).TurnToState()));

    public static readonly DependencyProperty AngleProperty = DependencyProperty.Register(
        nameof(Angle), typeof(double), typeof(PowerKnob), new FrameworkPropertyMetadata(OffAngle, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsPushedProperty = DependencyProperty.Register(
        nameof(IsPushed), typeof(bool), typeof(PowerKnob), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(PowerKnob), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The radio is playing: the knob points at the play mark.</summary>
    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    /// <summary>Where the pointer is, in degrees clockwise from straight up.</summary>
    public double Angle
    {
        get => (double)GetValue(AngleProperty);
        set => SetValue(AngleProperty, value);
    }

    /// <summary>Being pressed: the knob sinks a little.</summary>
    public bool IsPushed
    {
        get => (bool)GetValue(IsPushedProperty);
        set => SetValue(IsPushedProperty, value);
    }

    /// <summary>The color the play mark lights in (the album's).</summary>
    public Brush Accent
    {
        get => (Brush)GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    public PowerKnob()
    {
        Loaded += (_, _) => _loaded = true;
    }

    private bool _loaded;

    /// <summary>Turns the knob to play or stop: with a short turn once it's on screen, at once before that.</summary>
    private void TurnToState()
    {
        double to = IsOn ? OnAngle : OffAngle;
        if (!_loaded)
        {
            BeginAnimation(AngleProperty, null);
            Angle = to;
            return;
        }
        BeginAnimation(AngleProperty, new DoubleAnimation(to, Turn) { EasingFunction = Ease });
    }

    private static readonly IEasingFunction Ease = Frozen(new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut });

    protected override Size MeasureOverride(Size availableSize) => new(KnobWidth, KnobHeight);

    protected override void OnRender(DrawingContext dc)
    {
        // The whole area takes clicks, not just the knob
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, KnobWidth, KnobHeight));

        // The marks either side, and what they mean: a square for stop, a triangle for play
        var mark = Pen(Color.FromArgb(0x85, 255, 255, 255), 1.3);
        foreach (double a in new[] { OffAngle, OnAngle })
            dc.DrawLine(mark, OnCircle(Center, Radius + 2.5, a), OnCircle(Center, Radius + 6, a));
        var dim = Brush(Color.FromArgb(0x60, 255, 255, 255));
        var stop = OnCircle(Center, Radius + 11, OffAngle - 8);
        dc.DrawRoundedRectangle(IsOn ? dim : Brush(Color.FromArgb(0xE0, 255, 255, 255)), null, new Rect(stop.X - 3.2, stop.Y - 3.2, 6.4, 6.4), 1, 1);
        var play = OnCircle(Center, Radius + 11, OnAngle + 8);
        var triangle = new StreamGeometry();
        using (var ctx = triangle.Open())
        {
            ctx.BeginFigure(new Point(play.X - 2.8, play.Y - 4), true, true);
            ctx.LineTo(new Point(play.X + 4, play.Y), false, false);
            ctx.LineTo(new Point(play.X - 2.8, play.Y + 4), false, false);
        }
        triangle.Freeze();
        if (IsOn)
        {
            // Lit, with a soft glow
            dc.PushOpacity(0.35);
            dc.DrawEllipse(Accent, null, play, 7, 7);
            dc.Pop();
        }
        dc.DrawGeometry(IsOn ? Accent : dim, null, triangle);

        // Pressed: the knob sinks into the panel a little
        double sink = IsPushed ? 0.8 : 0;
        var c = new Point(Center.X, Center.Y + sink);

        // Its shadow on the screen
        dc.DrawEllipse(Brush(Color.FromArgb(IsPushed ? (byte)0x40 : (byte)0x70, 0, 0, 0)), null, new Point(c.X, c.Y + 2.5 - sink), Radius + 0.5, Radius + 0.5);
        // Skirt: black with a knurled edge
        dc.DrawEllipse(Frozen(new RadialGradientBrush(Hex(0x3A3A40), Hex(0x0C0C0E)) { GradientOrigin = new Point(0.4, 0.3) }),
            Pen(Color.FromArgb(0xC0, 0, 0, 0), 1), c, Radius, Radius);
        var knurl = Pen(Color.FromArgb(0x26, 255, 255, 255), 0.8);
        for (int k = 0; k < 48; k++)
        {
            double a = k * 7.5 + Angle;
            dc.DrawLine(knurl, OnCircle(c, Radius - 3.5, a), OnCircle(c, Radius - 0.8, a));
        }
        // Cap: spun aluminum
        double cap = Radius - 5;
        dc.DrawEllipse(Frozen(new LinearGradientBrush(Hex(0xF6F6F6), Hex(0x8A8A90), 50)), Pen(Color.FromArgb(0x80, 0, 0, 0), 0.8), c, cap, cap);
        var ring = Pen(Color.FromArgb(0x16, 0, 0, 0), 0.6);
        for (double r = 3; r < cap - 1; r += 2.2) dc.DrawEllipse(null, ring, c, r, r);
        dc.DrawEllipse(Frozen(new RadialGradientBrush(Color.FromArgb(IsPushed ? (byte)0x40 : (byte)0x70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))
        {
            Center = new Point(0.35, 0.3), GradientOrigin = new Point(0.35, 0.3), RadiusX = 0.5, RadiusY = 0.5,
        }), null, c, cap, cap);

        // Pointer: a dark line on the cap and a white mark on the skirt
        dc.DrawLine(Pen(Hex(0x1C1C20), 2), OnCircle(c, 3, Angle), OnCircle(c, cap - 1.5, Angle));
        dc.DrawLine(Pen(Color.FromArgb(0xE8, 255, 255, 255), 1.6), OnCircle(c, Radius - 4, Angle), OnCircle(c, Radius - 1, Angle));
    }

    private static Point OnCircle(Point c, double r, double degrees)
    {
        double a = degrees * Math.PI / 180;
        return new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
    }
}
