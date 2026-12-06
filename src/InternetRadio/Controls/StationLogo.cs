using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;

namespace InternetRadio.Controls;

/// <summary>
/// Station artwork: a colored badge with the station's initials, replaced by its logo once that has loaded.
/// </summary>
public sealed class StationLogo : Border
{
    public static readonly DependencyProperty UrlProperty = DependencyProperty.Register(
        nameof(Url), typeof(string), typeof(StationLogo), new PropertyMetadata(null, (d, _) => ((StationLogo)d).Reload()));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StationLogo), new PropertyMetadata(null, (d, _) => ((StationLogo)d).UpdateInitials()));

    private static readonly Brush LogoBackground = MakeFrozen(Color.FromRgb(0xF6, 0xF4, 0xF1));

    private readonly TextBlock _initials;
    private readonly Image _image;
    private int _version;

    public StationLogo()
    {
        CornerRadius = new CornerRadius(6);
        SnapsToDevicePixels = true;
        _initials = new TextBlock
        {
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _image = new Image { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        var grid = new Grid();
        grid.Children.Add(_initials);
        grid.Children.Add(_image);
        Child = grid;
        UpdateInitials();
    }

    public string? Url
    {
        get => (string?)GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        var r = CornerRadius.TopLeft;
        Clip = new RectangleGeometry(new Rect(sizeInfo.NewSize), r, r);
        _initials.FontSize = Math.Max(9, sizeInfo.NewSize.Height * 0.36);
        _image.Margin = new Thickness(Math.Max(1, sizeInfo.NewSize.Height * 0.06));
    }

    private void UpdateInitials()
    {
        _initials.Text = Station.MakeInitials(Text);
        if (_image.Visibility != Visibility.Visible) Background = NameColors.For(Text);
    }

    private async void Reload()
    {
        int version = ++_version;
        var url = Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            ShowInitials();
            return;
        }

        if (FaviconCache.TryGetCached(url, out var cached))
        {
            if (cached != null) ShowImage(cached);
            else ShowInitials();
            return;
        }

        ShowInitials();
        var image = await FaviconCache.GetAsync(url);
        if (version != _version) return;
        if (image != null) ShowImage(image);
    }

    private void ShowInitials()
    {
        _image.Source = null;
        _image.Visibility = Visibility.Collapsed;
        _initials.Visibility = Visibility.Visible;
        Background = NameColors.For(Text);
    }

    private void ShowImage(ImageSource image)
    {
        _image.Source = image;
        _image.Visibility = Visibility.Visible;
        _initials.Visibility = Visibility.Collapsed;
        Background = LogoBackground;
    }

    private static Brush MakeFrozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
