using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace InternetRadio.Controls;

/// <summary>
/// Resizing the radio by hand: a grip just past its bottom-right corner, which shows while the mouse is over the
/// radio, and Ctrl + mouse wheel anywhere on it. The radio keeps its shape and scales as a whole, with its top-left
/// corner staying put, between <see cref="Smallest"/> and <see cref="Largest"/>, and never past the edge of the screen.
/// </summary>
public sealed class RadioResize
{
    /// <summary>The smallest and the largest the radio can be, as a scale of its full size.</summary>
    public const double Smallest = 0.5, Largest = 1.6;

    /// <summary>How much one notch of Ctrl + mouse wheel changes the size; the presets are all on these steps.</summary>
    private const double WheelStep = 0.05;

    public static double Clamp(double scale) => Math.Clamp(scale, Smallest, Largest);

    /// <summary>
    /// Lets a radio be resized by hand. Its light waits while the size changes; the new size is saved as the radio's
    /// size setting, and the radio lays itself out again with it.
    /// </summary>
    public static void Attach(Window window, FrameworkElement root, ScaleTransform scale, Backlight? light, Action applyLayout) =>
        _ = new RadioResize(window, root, scale, () => light?.Resizing(true), size =>
        {
            var settings = App.Instance.Settings;
            settings.Current.WidgetScale = Math.Round(size, 3);
            settings.Save();
            light?.Resizing(false);
            applyLayout();
        });

    private readonly Window _window;
    private readonly FrameworkElement _root;
    private readonly ScaleTransform _scale;
    private readonly Action _started;
    private readonly Action<double> _finished;
    private readonly Border _grip;
    private readonly Canvas _marks;
    private readonly DispatcherTimer _wheelDone;
    private bool _active, _dragging;
    private Point _start, _corner;
    private double _startScale;

    /// <param name="root">The window's content, which <paramref name="scale"/> scales as its layout transform.</param>
    /// <param name="started">Resizing has started: anything slow to follow a new size can wait.</param>
    /// <param name="finished">Resizing is done, at this scale: save it and lay the radio out again.</param>
    /// <param name="what">What the grip resizes, for its tooltip ("the radio").</param>
    public RadioResize(Window window, FrameworkElement root, ScaleTransform scale, Action started, Action<double> finished,
        string what = "the radio")
    {
        _window = window;
        _root = root;
        _scale = scale;
        _started = started;
        _finished = finished;

        // Three short diagonal lines, light on a dark edge so they show on any desktop. They stay a little see-through,
        // so the backlight doesn't take them for part of the radio.
        _marks = new Canvas { Width = 18, Height = 18, Opacity = 0, IsHitTestVisible = false };
        foreach (var (brush, thickness) in new[] { (Color.FromArgb(0x50, 0, 0, 0), 3.0), (Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF), 1.4) })
        {
            _marks.Children.Add(new Path
            {
                Data = Geometry.Parse("M 15,5 L 5,15 M 15,9.5 L 9.5,15 M 15,14 L 14,15"),
                Stroke = new SolidColorBrush(brush), StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
        }
        _grip = new Border
        {
            Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 1, 1),
            // Nearly clear, but not quite: a see-through window lets clicks through where nothing at all is drawn
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            Cursor = Cursors.SizeNWSE, Child = _marks,
            ToolTip = $"Drag to resize {what} (or hold Ctrl and scroll over it)",
        };
        AutomationProperties.SetName(_grip, $"Resize {what}");
        _grip.MouseLeftButtonDown += Grip_Down;
        _grip.MouseMove += Grip_Move;
        _grip.MouseLeftButtonUp += (_, _) =>
        {
            if (_dragging) _grip.ReleaseMouseCapture();
        };
        _grip.LostMouseCapture += (_, _) =>
        {
            if (!_dragging) return;
            _dragging = false;
            End();
            if (!_window.IsMouseOver) Show(false);
        };

        // The grip goes in a corner of the window itself, outside the radio, so it stays the same size at any scale
        window.Content = null;
        var host = new Grid();
        host.Children.Add(root);
        host.Children.Add(_grip);
        window.Content = host;

        window.MouseEnter += (_, _) => Show(true);
        window.MouseLeave += (_, _) =>
        {
            if (!_dragging) Show(false);
        };

        _wheelDone = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _wheelDone.Tick += (_, _) =>
        {
            _wheelDone.Stop();
            End();
        };
        window.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || _dragging || e.Delta == 0) return;
            e.Handled = true;
            Begin();
            SetScale(Math.Round((_scale.ScaleX + Math.Sign(e.Delta) * WheelStep) / WheelStep) * WheelStep);
            _wheelDone.Stop();
            _wheelDone.Start();
        };
    }

    private void Show(bool show) =>
        _marks.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(180)));

    private void Grip_Down(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_grip.CaptureMouse()) return;
        _wheelDone.Stop();
        _dragging = true;
        _start = e.GetPosition(_window);
        _startScale = _scale.ScaleX;
        Begin();
    }

    /// <summary>
    /// The radio's corner follows the mouse along the radio's diagonal: the top-left corner stays put, so the mouse's
    /// position in the window says how big the radio should be.
    /// </summary>
    private void Grip_Move(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        double w = _root.ActualWidth, h = _root.ActualHeight;
        if (w < 1 || h < 1) return;
        var p = e.GetPosition(_window);
        double dx = p.X - _start.X, dy = p.Y - _start.Y;
        SetScale(_startScale + (dx * w + dy * h) / (w * w + h * h));
    }

    private void SetScale(double scale)
    {
        scale = Math.Clamp(scale, Smallest, Math.Max(Smallest, Upper()));
        if (Math.Abs(scale - _scale.ScaleX) < 0.002) return;
        _scale.ScaleX = scale;
        _scale.ScaleY = scale;
    }

    /// <summary>As big as the radio can get without its right or bottom edge going past the screen it's on.</summary>
    private double Upper()
    {
        double now = _scale.ScaleX, w = _root.ActualWidth, h = _root.ActualHeight;
        if (w < 1 || h < 1 || PresentationSource.FromVisual(_window) is not { CompositionTarget: { } target }) return Largest;
        var area = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(_window).Handle).WorkingArea;
        var corner = target.TransformFromDevice.Transform(new Point(area.Right, area.Bottom));
        // The margins around the radio don't scale
        double spareWidth = _window.ActualWidth - w * now, spareHeight = _window.ActualHeight - h * now;
        double fits = Math.Min((corner.X - _window.Left - spareWidth) / w, (corner.Y - _window.Top - spareHeight) / h);
        // A radio already past the edge isn't made smaller, it just can't grow
        return Math.Min(Largest, Math.Max(fits, Math.Min(now, Largest)));
    }

    private void Begin()
    {
        if (_active) return;
        _active = true;
        _corner = new Point(_window.Left, _window.Top);
        _started();
    }

    private void End()
    {
        if (!_active) return;
        _active = false;
        _finished(_scale.ScaleX);
        // Laying the radio out again keeps the radio itself still, which can nudge the window by a rounding pixel at
        // the new size. A resize keeps the top-left corner where it was; the radio still moves back onto the screen.
        if (Math.Abs(_window.Left - _corner.X) > 0.01) _window.Left = _corner.X;
        if (Math.Abs(_window.Top - _corner.Y) > 0.01) _window.Top = _corner.Y;
    }
}
