using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>
/// The modern radio's tuning bar: one tick per station in the band and a glowing marker on the tuned one.
/// Click to jump, hover to see which station sits where.
/// </summary>
public sealed class ModernTuner : FrameworkElement
{
    public static readonly DependencyProperty PositionProperty = DependencyProperty.Register(
        nameof(Position), typeof(double), typeof(ModernTuner), new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(
        nameof(Count), typeof(int), typeof(ModernTuner), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(ModernTuner), new FrameworkPropertyMetadata(Brushes.OrangeRed, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
        nameof(IsOn), typeof(bool), typeof(ModernTuner), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Color), typeof(ModernTuner), new FrameworkPropertyMetadata(Colors.White, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ModernTuner)d).MakeBrushes()));

    private const double Pad = 8;
    private Brush _track = null!, _tick = null!, _tickMajor = null!;
    private Pen _ring = null!;
    private double _hover = -1;

    public ModernTuner()
    {
        Cursor = Cursors.Hand;
        Height = 30;
        MakeBrushes();
    }

    /// <summary>The color of the track and ticks: white on a dark plate, near-black on a silver one.</summary>
    public Color Ink { get => (Color)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    private void MakeBrushes()
    {
        var ink = Ink;
        bool dark = ink.R + ink.G + ink.B < 384;
        _track = Frozen(new SolidColorBrush(Color.FromArgb(dark ? (byte)0x2E : (byte)0x30, ink.R, ink.G, ink.B)));
        _tick = Frozen(new SolidColorBrush(Color.FromArgb(dark ? (byte)0x60 : (byte)0x55, ink.R, ink.G, ink.B)));
        _tickMajor = Frozen(new SolidColorBrush(Color.FromArgb(dark ? (byte)0xA0 : (byte)0x90, ink.R, ink.G, ink.B)));
        var ring = new Pen(Frozen(new SolidColorBrush(dark ? Color.FromRgb(0xFA, 0xFA, 0xFA) : Colors.White)), 2);
        ring.Freeze();
        _ring = ring;
    }

    public double Position { get => (double)GetValue(PositionProperty); set => SetValue(PositionProperty, value); }
    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public bool IsOn { get => (bool)GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }

    public event EventHandler<double>? PositionClicked;
    public event EventHandler<double>? PositionHovered;

    private double FractionAt(Point p) => Math.Clamp((p.X - Pad) / Math.Max(1, ActualWidth - 2 * Pad), 0, 1);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true; // don't start dragging the window
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (Count > 0) PositionClicked?.Invoke(this, FractionAt(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _hover = FractionAt(e.GetPosition(this));
        PositionHovered?.Invoke(this, _hover);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        double mid = h / 2, left = Pad, width = Math.Max(1, w - 2 * Pad);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // hit-testable everywhere
        dc.DrawRoundedRectangle(_track, null, new Rect(left, mid - 1, width, 2), 1, 1);

        int count = Count;
        if (count > 0)
        {
            // Thin out the ticks for big bands so they stay readable.
            int step = Math.Max(1, (int)Math.Ceiling(count / (width / 4)));
            for (int i = 0; i < count; i += step)
            {
                double x = left + (count == 1 ? 0.5 : (double)i / (count - 1)) * width;
                bool major = i % (step * 5) == 0;
                double len = major ? 7 : 4;
                dc.DrawRectangle(major ? _tickMajor : _tick, null, new Rect(Math.Round(x) - 0.5, mid + 4, 1, len));
            }
        }

        if (_hover >= 0 && count > 0)
        {
            double hx = left + _hover * width;
            dc.DrawRectangle(_tickMajor, null, new Rect(Math.Round(hx) - 0.5, mid - 8, 1, 16));
        }

        if (count > 0)
        {
            double x = left + Math.Clamp(Position, 0, 1) * width;
            var accent = Accent;
            if (IsOn)
            {
                var glow = accent.CloneCurrentValue();
                glow.Opacity = 0.28;
                glow.Freeze();
                dc.DrawEllipse(glow, null, new Point(x, mid), 11, 11);
            }
            dc.DrawRoundedRectangle(accent, null, new Rect(left, mid - 1, Math.Max(0, x - left), 2), 1, 1);
            dc.DrawEllipse(IsOn ? accent : _tickMajor, _ring, new Point(x, mid), 6, 6);
        }
    }

    private static Brush Frozen(Brush b)
    {
        b.Freeze();
        return b;
    }
}
