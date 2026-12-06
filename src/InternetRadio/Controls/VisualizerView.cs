using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetRadio.Services.Visualizer;

namespace InternetRadio.Controls;

/// <summary>
/// Shows the projectM visualizer. It only asks the visualizer to run while it's loaded and visible, and requests
/// frames the size it's drawn at on screen.
/// </summary>
public sealed class VisualizerView : Grid
{
    public static readonly DependencyProperty StretchProperty = DependencyProperty.Register(
        nameof(Stretch), typeof(Stretch), typeof(VisualizerView), new PropertyMetadata(Stretch.UniformToFill,
            (d, e) => ((VisualizerView)d)._image.Stretch = (Stretch)e.NewValue));

    private readonly Image _image;
    private readonly TextBlock _message;
    private IDisposable? _lease;
    private WriteableBitmap? _bitmap;
    private int _lastFrame = -1;
    private bool _rendering;
    private DispatcherTimer? _sizeTimer;

    public VisualizerView()
    {
        Background = Brushes.Black;
        ClipToBounds = true;
        _image = new Image
        {
            Stretch = Stretch.UniformToFill,
            // OpenGL rows are bottom-up.
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, -1),
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.Linear);
        _message = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16),
            FontSize = 12,
            Visibility = Visibility.Collapsed,
        };
        Children.Add(_image);
        Children.Add(_message);

        Loaded += (_, _) => UpdateLease();
        Unloaded += (_, _) => UpdateLease();
        IsVisibleChanged += (_, _) => UpdateLease();
    }

    public Stretch Stretch
    {
        get => (Stretch)GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    private static VisualizerService? Service => App.Instance?.Visualizer;

    private void UpdateLease()
    {
        var service = Service;
        bool want = IsLoaded && IsVisible && service != null;
        if (want && _lease == null)
        {
            service!.PropertyChanged += OnServiceChanged;
            ShowError(service.Error);
            if (service.IsAvailable)
            {
                _lease = service.Attach(this);
                ReportSize();
            }
            if (!_rendering)
            {
                CompositionTarget.Rendering += OnRendering;
                _rendering = true;
            }
        }
        else if (!want && (_lease != null || _rendering))
        {
            _lease?.Dispose();
            _lease = null;
            if (service != null) service.PropertyChanged -= OnServiceChanged;
            if (_rendering)
            {
                CompositionTarget.Rendering -= OnRendering;
                _rendering = false;
            }
        }
    }

    private void OnServiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VisualizerService.Error))
        {
            ShowError(Service?.Error);
            if (Service?.Error != null)
            {
                _lease?.Dispose();
                _lease = null;
            }
        }
    }

    private void ShowError(string? error)
    {
        _message.Text = error ?? "";
        _message.Visibility = error != null ? Visibility.Visible : Visibility.Collapsed;
        _image.Visibility = error != null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        // While the view is being resized (the radio's picture growing across its screen, say), keep showing the
        // last frame stretched and only ask for the new size once it settles: resizing the visualizer on every
        // step would make it stutter.
        _sizeTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) =>
        {
            _sizeTimer!.Stop();
            ReportSize();
        }, Dispatcher);
        _sizeTimer.Stop();
        _sizeTimer.Start();
    }

    /// <summary>Tells the visualizer how many device pixels this view covers, after DPI and any scaling.</summary>
    private void ReportSize()
    {
        if (_lease == null || ActualWidth < 1 || ActualHeight < 1) return;
        double w = ActualWidth, h = ActualHeight;
        if (PresentationSource.FromVisual(this) is { CompositionTarget: { } target, RootVisual: Visual root })
        {
            try
            {
                var bounds = TransformToAncestor(root).TransformBounds(new Rect(RenderSize));
                var device = target.TransformToDevice;
                w = bounds.Width * device.M11;
                h = bounds.Height * device.M22;
            }
            catch (InvalidOperationException) { }
        }
        Service?.SetClientSize(this, (int)Math.Round(w), (int)Math.Round(h));
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var service = Service;
        if (service == null || _lease == null) return;
        var before = _bitmap;
        if (service.CopyFrame(ref _lastFrame, ref _bitmap) && !ReferenceEquals(before, _bitmap))
            _image.Source = _bitmap;
    }
}
