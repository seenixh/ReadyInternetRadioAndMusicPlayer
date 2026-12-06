using System.Windows;
using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>
/// The glass over the modern radio's LCD screen: a soft shadow where the glass meets the bezel, a diagonal reflection
/// across the upper left and a thin highlight along the top edge. It only lies over the picture; it never blurs or
/// patterns it, so the screen stays as sharp as the display it's shown on.
/// </summary>
public sealed class ScreenGlass : FrameworkElement
{
    private static readonly Brush TopShadow = Frozen(new LinearGradientBrush(Color.FromArgb(0x50, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90));
    private static readonly Brush BottomShadow = Frozen(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0x30, 0, 0, 0), 90));
    private static readonly Brush LeftShadow = Frozen(new LinearGradientBrush(Color.FromArgb(0x30, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 0));
    private static readonly Brush RightShadow = Frozen(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0x30, 0, 0, 0), 0));
    private static readonly Brush Reflection = Frozen(new LinearGradientBrush(Color.FromArgb(0x12, 255, 255, 255), Color.FromArgb(0x03, 255, 255, 255), 90));
    private static readonly Pen EdgeLight = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255))), 1));

    public ScreenGlass()
    {
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;

        // Shadow along the bezel, deepest at the top where the frame overhangs the glass
        dc.DrawRectangle(TopShadow, null, new Rect(0, 0, w, 10));
        dc.DrawRectangle(BottomShadow, null, new Rect(0, h - 5, w, 5));
        dc.DrawRectangle(LeftShadow, null, new Rect(0, 0, 6, h));
        dc.DrawRectangle(RightShadow, null, new Rect(w - 6, 0, 6, h));

        // A broad reflection across the upper left, with a clean diagonal edge
        var sheen = new StreamGeometry();
        using (var g = sheen.Open())
        {
            g.BeginFigure(new Point(0, 0), true, true);
            g.LineTo(new Point(w * 0.56, 0), false, false);
            g.LineTo(new Point(w * 0.36, h), false, false);
            g.LineTo(new Point(0, h), false, false);
        }
        sheen.Freeze();
        dc.DrawGeometry(Reflection, null, sheen);

        // The glass's top edge catching the light
        dc.DrawLine(EdgeLight, new Point(10, 0.5), new Point(w - 10, 0.5));
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
