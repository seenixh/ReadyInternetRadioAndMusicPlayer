using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Interop;
using InternetRadio.Controls;
using InternetRadio.Infrastructure;
using InternetRadio.Services;

namespace InternetRadio.Views;

/// <summary>The key to the radio's world map unit: what the dots mean, and how many stations were clicked.</summary>
public partial class RadioMapKey : UserControl
{
    public RadioMapKey()
    {
        InitializeComponent();
        DataContext = Model;
    }

    public RadioMapKeyModel Model { get; } = new();

    /// <summary>The × was clicked.</summary>
    public event EventHandler? CloseRequested;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Asks the host to close the key (the × or Esc).</summary>
    public void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// The key to the radio's world map, in a little window of its own: just below the map (over the radio's other units)
/// when the screen has room there, otherwise beside the radio (right, then left), and above the map as a last resort.
/// It follows the radio when the radio moves or changes size, and goes away with it. Its grip (or Ctrl + mouse wheel)
/// makes it bigger or smaller, and it keeps that size.
/// </summary>
internal sealed class RadioMapKeyWindow : Window
{
    private const double Gap = 8;      // between the radio and the key
    private const double Shadow = 14;  // the see-through margin the key's shadow is drawn in

    private readonly Window _radio;
    private readonly FrameworkElement _map;
    private bool _resizing;

    public RadioMapKeyWindow(Window radio, FrameworkElement map, RadioMapKey key)
    {
        _radio = radio;
        _map = map;
        Owner = radio;
        Title = "World map key";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        UseLayoutRounding = true;
        Topmost = radio.Topmost;
        key.Margin = new Thickness(Shadow);
        key.Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.5, Color = Colors.Black };
        double size = RadioResize.Clamp(App.Instance.Settings.Current.WidgetMapKeyScale);
        var scale = new ScaleTransform(size, size);
        key.LayoutTransform = scale;
        Content = key;
        // Resized like the radio: the grip past its bottom-right corner, or Ctrl + mouse wheel over it
        _ = new RadioResize(this, key, scale, () => _resizing = true, done =>
        {
            var settings = App.Instance.Settings;
            settings.Current.WidgetMapKeyScale = Math.Round(done, 3);
            settings.Save();
            _resizing = false;
            Place();
        }, "the key");

        SizeChanged += (_, _) => Place();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            key.Close();
            e.Handled = true;
        };
        _radio.LocationChanged += OnRadioMoved;
        _radio.SizeChanged += OnRadioMoved;
        // Clicking the key doesn't take the focus from the radio (or whatever had it)
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) | WsExNoActivate);
        };
        Closed += (_, _) =>
        {
            _radio.LocationChanged -= OnRadioMoved;
            _radio.SizeChanged -= OnRadioMoved;
            // The key card can go into a new window later
            if (key.Parent is Panel host) host.Children.Remove(key);
            Content = null;
            key.LayoutTransform = Transform.Identity;
        };
    }

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    /// <summary>The radio this key belongs to.</summary>
    public Window Radio => _radio;

    private void OnRadioMoved(object? sender, EventArgs e) => Place();

    /// <summary>Puts the key next to the radio, where the screen has room for it.</summary>
    public void Place()
    {
        // While it's being resized its top-left corner stays put, as with the radio
        if (_resizing || !_radio.IsVisible || PresentationSource.FromVisual(_radio) == null || Content is not FrameworkElement card) return;
        Topmost = _radio.Topmost;
        // The radio itself, without the see-through margin around it (its shadow)
        var body = _radio.FindName("Root") as FrameworkElement ?? _radio.Content as FrameworkElement;
        if (body == null || !body.IsDescendantOf(_radio) || !_map.IsDescendantOf(_radio)) return;
        var radio = body.TransformToAncestor(_radio).TransformBounds(new Rect(body.RenderSize));
        var map = _map.TransformToAncestor(_radio).TransformBounds(new Rect(_map.RenderSize));
        radio.Offset(_radio.Left, _radio.Top);
        map.Offset(_radio.Left, _radio.Top);

        var work = WidgetPlacement.ScreenArea(_radio);
        // Its size before it first shows, too, so it never appears somewhere else first
        if (ActualWidth <= 0) card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ActualWidth > 0 ? new Size(ActualWidth, ActualHeight) : card.DesiredSize;
        double w = size.Width - 2 * Shadow, h = size.Height - 2 * Shadow;
        double ClampX(double x) => Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        double ClampY(double y) => Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));

        Point at;
        if (map.Bottom + Gap + h <= work.Bottom)
            at = new Point(ClampX(map.Left), map.Bottom + Gap);                     // just below the map
        else if (radio.Right + Gap + w <= work.Right)
            at = new Point(radio.Right + Gap, ClampY(map.Top));                     // to the right of the radio
        else if (radio.Left - Gap - w >= work.Left)
            at = new Point(radio.Left - Gap - w, ClampY(map.Top));                  // to the left of the radio
        else if (map.Top - Gap - h >= work.Top)
            at = new Point(ClampX(map.Left), map.Top - Gap - h);                    // above the map
        else
            at = new Point(ClampX(map.Left), ClampY(map.Bottom + Gap));             // no room: as low as it fits

        double left = at.X - Shadow, top = at.Y - Shadow;
        if (double.IsNaN(Left) || Math.Abs(Left - left) > 0.5) Left = left;
        if (double.IsNaN(Top) || Math.Abs(Top - top) > 0.5) Top = top;
    }
}

/// <summary>What the radio's map key shows that changes: how clicked dots look, and the counts.</summary>
public sealed class RadioMapKeyModel : ObservableObject
{
    private string _counts = "";

    public string Counts
    {
        get => _counts;
        private set => Set(ref _counts, value);
    }

    public bool MarkWithLine => !App.Instance.MapMarks.UsesColor;
    public bool MarkWithColor => App.Instance.MapMarks.UsesColor;

    /// <summary>Counts the map's stations again (after the list or the marks changed).</summary>
    public void Refresh(IReadOnlyList<MapStation>? stations, bool everyStation)
    {
        Counts = App.Instance.MapMarks.CountText(stations ?? Array.Empty<MapStation>(), everyStation, separator: "\n");
        OnPropertyChanged(nameof(MarkWithLine));
        OnPropertyChanged(nameof(MarkWithColor));
    }
}
