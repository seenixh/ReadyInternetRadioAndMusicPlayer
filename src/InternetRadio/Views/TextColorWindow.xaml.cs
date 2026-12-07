using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InternetRadio.Controls;

namespace InternetRadio.Views;

/// <summary>
/// Picks a color for the radio's text on a color wheel: the hue goes around it, the saturation out from its middle,
/// and a slider sets the brightness. The radio shows each color as it's picked; Cancel puts back what it had.
/// </summary>
public partial class TextColorWindow : Window
{
    private const double WheelSize = 240;

    private double _hue, _saturation, _value = 1;
    private bool _picking, _syncing, _used;

    private TextColorWindow(Color start)
    {
        InitializeComponent();
        (_hue, _saturation, _value) = RadioText.ToHsv(start);
        _value = Math.Max(_value, Brightness.Minimum);
        foreach (var (name, color) in RadioText.Presets)
        {
            var swatch = new Button { Style = (Style)FindResource("SwatchButton"), Background = new SolidColorBrush(color), ToolTip = name };
            AutomationProperties.SetName(swatch, name);
            swatch.Click += (_, _) => SetColor(color);
            SwatchPanel.Children.Add(swatch);
        }
        _syncing = true;
        Brightness.Value = _value;
        _syncing = false;
        Loaded += (_, _) =>
        {
            KeepOnScreen();
            DrawWheel();
            ShowColor(updateHex: true);
        };
        // Closed without choosing: the radio goes back to the color it had
        Closed += (_, _) =>
        {
            if (!_used) RadioText.Preview(null);
        };
    }

    /// <summary>Opens the wheel over the given window, starting from the color the radio's text has now.</summary>
    public static void Open(Window? owner)
    {
        bool vintage = App.Instance.Settings.Current.WidgetStyle == "Vintage";
        var window = new TextColorWindow(RadioText.Shown(vintage));
        if (owner is { IsVisible: true }) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.ShowDialog();
    }

    private Color Current => RadioText.FromHsv(_hue, _saturation, _value);

    // ------------------------------------------------------------------ the wheel

    /// <summary>Every hue around the edge, fading to white in the middle, at the brightness the slider sets.</summary>
    private void DrawWheel()
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int size = (int)Math.Ceiling(WheelSize * dpi);
        double center = (size - 1) / 2.0, radius = size / 2.0 - 1;
        var pixels = new int[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double dx = x - center, dy = y - center, distance = Math.Sqrt(dx * dx + dy * dy);
                // A soft edge, a pixel wide
                double alpha = Math.Clamp(radius + 0.5 - distance, 0, 1);
                if (alpha <= 0) continue;
                var c = RadioText.FromHsv(Math.Atan2(-dy, dx) * 180 / Math.PI, Math.Min(1, distance / radius), _value);
                int a = (int)Math.Round(alpha * 255);
                pixels[y * size + x] = (a << 24) | ((int)(c.R * alpha) << 16) | ((int)(c.G * alpha) << 8) | (int)(c.B * alpha);
            }
        }
        var bitmap = new WriteableBitmap(size, size, 96 * dpi, 96 * dpi, PixelFormats.Pbgra32, null);
        bitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
        Wheel.Source = bitmap;
    }

    private void Wheel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!WheelHost.CaptureMouse()) return;
        _picking = true;
        PickAt(e.GetPosition(WheelHost));
    }

    private void Wheel_MouseMove(object sender, MouseEventArgs e)
    {
        if (_picking) PickAt(e.GetPosition(WheelHost));
    }

    private void Wheel_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _picking = false;
        WheelHost.ReleaseMouseCapture();
    }

    /// <summary>The color under the mouse; past the edge, the one at the edge in that direction.</summary>
    private void PickAt(Point p)
    {
        double dx = p.X - WheelSize / 2, dy = p.Y - WheelSize / 2, radius = WheelSize / 2 - 1;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance > 0.5) _hue = (Math.Atan2(-dy, dx) * 180 / Math.PI + 360) % 360;
        _saturation = Math.Min(1, distance / radius);
        ShowColor(updateHex: true);
    }

    private void Brightness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || !IsLoaded) return;
        _value = e.NewValue;
        DrawWheel();
        ShowColor(updateHex: true);
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing || !IsLoaded || !RadioText.TryParse(HexBox.Text, out var color)) return;
        SetColor(color, updateHex: false);
    }

    private void SetColor(Color color, bool updateHex = true)
    {
        (_hue, _saturation, _value) = RadioText.ToHsv(color);
        _value = Math.Max(_value, Brightness.Minimum);
        _syncing = true;
        Brightness.Value = _value;
        _syncing = false;
        DrawWheel();
        ShowColor(updateHex);
    }

    /// <summary>Moves the marker, colors the sample like the radio's screen, and shows the color on the radio.</summary>
    private void ShowColor(bool updateHex)
    {
        var color = Current;
        double radius = WheelSize / 2 - 1, angle = _hue * Math.PI / 180;
        Canvas.SetLeft(Marker, WheelSize / 2 + Math.Cos(angle) * _saturation * radius - Marker.Width / 2);
        Canvas.SetTop(Marker, WheelSize / 2 - Math.Sin(angle) * _saturation * radius - Marker.Height / 2);
        SampleTitle.Foreground = new SolidColorBrush(RadioText.WithAlpha(color, 0xF2));
        SampleLine.Foreground = new SolidColorBrush(RadioText.WithAlpha(color, 0xC8));
        SampleContext.Foreground = new SolidColorBrush(RadioText.WithAlpha(color, 0x85));
        if (updateHex)
        {
            _syncing = true;
            HexBox.Text = RadioText.ToHex(color);
            _syncing = false;
        }
        RadioText.Preview(color);
    }

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        _used = true;
        RadioText.Use(RadioText.ToHex(Current));
        Close();
    }

    /// <summary>Centered over a radio near the screen's edge, the window could hang off it; pull it back.</summary>
    private void KeepOnScreen()
    {
        var work = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).WorkingArea;
        var toDips = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = toDips.Transform(new Point(work.Left, work.Top));
        var bottomRight = toDips.Transform(new Point(work.Right, work.Bottom));
        Left = Math.Max(topLeft.X, Math.Min(Left, bottomRight.X - ActualWidth));
        Top = Math.Max(topLeft.Y, Math.Min(Top, bottomRight.Y - ActualHeight));
    }
}
