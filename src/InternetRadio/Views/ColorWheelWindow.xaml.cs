using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using InternetRadio.Controls;

namespace InternetRadio.Views;

/// <summary>
/// Picks a color on a color wheel: the hue goes around it, the saturation out from its middle, and a slider sets the
/// brightness. It picks the radio's text color, or for one look of the spectrum analyzer its bar colors (the bottom
/// of the bars, their top, and the peaks, one at a time) or its background. The radio shows each color as it's
/// picked; Cancel puts back what it had. It also picks the VU meters' lamp, face or dome color, for one look.
/// </summary>
public partial class ColorWheelWindow : Window
{
    private const double WheelSize = 240;

    private double _hue, _saturation, _value = 1;
    private bool _picking, _syncing, _used;

    // The analyzer's colors: the look they're for, the three bar colors (bottom, top, peaks) and which one the wheel
    // is setting; or, for its background, the one color, and the bars' colors to show on it
    private static readonly string[] SlotNames = { "Bottom", "Top", "Peaks" };
    private readonly string? _look;
    private readonly bool _isBackground;
    private readonly Color[] _bars = new Color[3];
    private readonly Ellipse[] _slotDots = new Ellipse[3];
    private readonly Color[] _sampleRun = Array.Empty<Color>();
    private Color _samplePeak, _sampleBack = Colors.Black;
    private int _slot;

    // The VU meters' colors: the look they're for, and which part the wheel sets (in _bars[0])
    private readonly string? _vuLook;
    private readonly VuPart _vuPart;

    /// <summary>The wheel sets a color for a unit (the analyzer or the VU meters), not the radio's text.</summary>
    private bool ForUnit => _look != null || _vuLook != null;

    /// <summary>For the radio's text.</summary>
    private ColorWheelWindow(Color start)
    {
        InitializeComponent();
        Begin(start, RadioText.Presets);
        // Closed without choosing: the radio goes back to the color it had
        Closed += (_, _) =>
        {
            if (!_used) RadioText.Preview(null);
        };
    }

    /// <summary>For the bars of the analyzer's <paramref name="look"/>, shown on its <paramref name="background"/>.</summary>
    private ColorWheelWindow(string look, Color foot, Color top, Color peak, Color background)
    {
        InitializeComponent();
        _look = look;
        _bars[0] = foot;
        _bars[1] = top;
        _bars[2] = peak;
        _sampleBack = background;
        Title = "Bar colors";
        Heading.Text = "Pick colors for the bars";
        Explain.Text = $"For the {SpectrumDeck.FindLook(look).Name} look. Choose the bottom of the bars, their top or the peaks, then go " +
                       "around the wheel for its color and toward the middle for paler shades. The slider sets how bright it is. " +
                       "The analyzer shows them as you pick.";
        SampleHeading.Text = "On the analyzer";
        TextSample.Visibility = Visibility.Collapsed;
        BarSample.Visibility = Visibility.Visible;
        SlotRow.Visibility = Visibility.Visible;
        UseButton.Content = "Use these colors";
        for (int k = 0; k < SlotNames.Length; k++)
        {
            int slot = k;
            _slotDots[k] = new Ellipse
            {
                Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(_bars[k]), Stroke = new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x80)), StrokeThickness = 1,
            };
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(_slotDots[k]);
            label.Children.Add(new TextBlock { Text = SlotNames[k], VerticalAlignment = VerticalAlignment.Center });
            var choice = new RadioButton
            {
                Content = label, GroupName = "Slot", IsChecked = k == 0, Margin = new Thickness(0, 0, 22, 0), MinWidth = 0,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(choice, SlotNames[k] == "Peaks" ? "Peak color" : $"{SlotNames[k]} color");
            choice.Checked += (_, _) => SelectSlot(slot);
            SlotRow.Children.Add(choice);
        }
        Begin(foot, RadioText.Presets);
        // Closed, chosen or not: the analyzer shows the colors it keeps
        Closed += (_, _) => SpectrumDeck.PreviewColors(null, null);
    }

    /// <summary>For the background of the analyzer's <paramref name="look"/>, with its bars in their colors on it.</summary>
    private ColorWheelWindow(string look, Color background, Color[] run, Color peak)
    {
        InitializeComponent();
        _look = look;
        _isBackground = true;
        _bars[0] = background;
        _sampleRun = run;
        _samplePeak = peak;
        Title = "Analyzer background";
        Heading.Text = "Pick a background for the analyzer";
        Explain.Text = $"For the {SpectrumDeck.FindLook(look).Name} look. Go around the wheel for the color and toward the middle " +
                       "for paler shades. The slider sets how bright it is; the darker it is, the more the bars stand out. " +
                       "The analyzer shows it as you pick.";
        SampleHeading.Text = "On the analyzer";
        TextSample.Visibility = Visibility.Collapsed;
        BarSample.Visibility = Visibility.Visible;
        // Backgrounds are often nearly black, so the slider goes all the way down
        Brightness.Minimum = 0;
        Begin(background, SpectrumBackground.Presets.Select(p => (p.Name, p.Color)));
        Closed += (_, _) => SpectrumDeck.PreviewBackground(null, null);
    }

    /// <summary>For a part of the VU meters (lamps, faces or domes) in their <paramref name="look"/>, starting from <paramref name="start"/>.</summary>
    private ColorWheelWindow(string look, VuPart part, Color start)
    {
        InitializeComponent();
        _vuLook = look;
        _vuPart = part;
        _bars[0] = start;
        string name = VuTheme.Find(look).Name;
        const string HowTo = "Go around the wheel for the color and toward the middle for paler shades. The slider sets how bright it is";
        (Title, Heading.Text, Explain.Text) = part switch
        {
            VuPart.Faces => ("Meter face color", "Pick a color for the meter faces",
                $"For the {name} look. {HowTo}; light faces take dark markings. The meters show it as you pick."),
            VuPart.Domes => ("Meter dome color", "Pick a color for the meter domes",
                $"For the {name} look: the glowing domes at the bottom of the meters. {HowTo}; domes look best bright. The meters show it as you pick."),
            _ => ("Meter lamp color", "Pick a color for the meter lamps",
                $"For the {name} look. {HowTo}; lamps look best bright. The meters show it as you pick."),
        };
        SampleHeading.Text = "On the meters";
        TextSample.Visibility = Visibility.Collapsed;
        BarSample.Visibility = Visibility.Visible;
        if (part == VuPart.Faces) Brightness.Minimum = 0; // faces are often nearly black
        Begin(start, VuColors.For(part).Presets.Select(p => (p.Name, p.Color)));
        Closed += (_, _) => VuMeterDeck.PreviewColor(part, null, null);
    }

    private void Begin(Color start, IEnumerable<(string Name, Color Color)> presets)
    {
        (_hue, _saturation, _value) = RadioText.ToHsv(start);
        _value = Math.Max(_value, Brightness.Minimum);
        foreach (var (name, color) in presets)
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
            ShowColor(updateHex: true, picked: !ForUnit);
            if (ForUnit) ShowBars();
        };
    }

    /// <summary>Opens the wheel for the radio's text over the given window, starting from the color it has now.</summary>
    public static void OpenTextColor(Window? owner)
    {
        bool vintage = App.Instance.Settings.Current.WidgetStyle == "Vintage";
        Show(new ColorWheelWindow(RadioText.Shown(vintage)), owner);
    }

    // Stands in for the album cover's color, which only the radio knows
    private static readonly Color AlbumStandIn = Color.FromRgb(0xFF, 0x7A, 0x45);

    /// <summary>
    /// Opens the wheel for the bars of the analyzer's <paramref name="look"/>, starting from the colors they have:
    /// colors picked before, or the ends of the chosen ones, or the look's own.
    /// </summary>
    public static void OpenBarColors(Window? owner, string look)
    {
        var spec = WidgetMenu.SpectrumColorsOf(look);
        if (!SpectrumPalette.TryParseCustom(spec, out var foot, out var top, out var peak))
        {
            var (run, chosenPeak) = BarsOf(look);
            (foot, top, peak) = (run[0], run[^1], chosenPeak);
        }
        Show(new ColorWheelWindow(look, foot, top, peak, BackgroundOf(look)), owner);
    }

    /// <summary>Opens the wheel for the background of the analyzer's <paramref name="look"/>, starting from the one it has.</summary>
    public static void OpenBackground(Window? owner, string look)
    {
        var (run, peak) = BarsOf(look);
        Show(new ColorWheelWindow(look, BackgroundOf(look), run, peak), owner);
    }

    /// <summary>Opens the wheel for a part of the VU meters in their <paramref name="look"/>, starting from the color it has.</summary>
    public static void OpenVuColor(Window? owner, string look, VuPart part)
    {
        var start = part switch
        {
            VuPart.Lamps => VuLampOf(look),
            VuPart.Faces => VuFaceOf(look),
            _ => VuColors.Domes.Resolve(WidgetMenu.VuColorOf(VuPart.Domes, look), AlbumStandIn) ?? VuLampOf(look),
        };
        Show(new ColorWheelWindow(look, part, start), owner);
    }

    /// <summary>The color a VU meter look's lamps have: a chosen one, or the look's own.</summary>
    private static Color VuLampOf(string look) =>
        (look == VuTheme.AlbumKey ? null : VuColors.Lamps.Resolve(WidgetMenu.VuColorOf(VuPart.Lamps, look), AlbumStandIn)) ?? VuTheme.Find(look).Glow;

    /// <summary>The color a VU meter look's faces have: a chosen one, or (near enough) the look's own.</summary>
    private static Color VuFaceOf(string look) =>
        VuColors.Faces.Resolve(WidgetMenu.VuColorOf(VuPart.Faces, look), AlbumStandIn) ?? VuTheme.Find(look).Face switch
        {
            VuFace.Amber => Color.FromRgb(0xF2, 0xA4, 0x48),
            VuFace.White => Color.FromRgb(0xF7, 0xF7, 0xF4),
            VuFace.Cream => Color.FromRgb(0xF3, 0xE4, 0xBD),
            _ => Color.FromRgb(0x1A, 0x1B, 0x1E),
        };

    /// <summary>The colors a look's bars have: chosen ones, or the look's own.</summary>
    private static (Color[] Run, Color Peak) BarsOf(string look)
    {
        var spec = look == SpectrumDeck.AlbumKey ? SpectrumPalette.AlbumKey : WidgetMenu.SpectrumColorsOf(look);
        return SpectrumPalette.Resolve(spec, AlbumStandIn) is { } chosen ? (chosen.Run, chosen.Peak) : SpectrumDesign.Create(look).OwnColors;
    }

    /// <summary>A look's background: a chosen one, or the look's own.</summary>
    private static Color BackgroundOf(string look) =>
        SpectrumBackground.Resolve(WidgetMenu.SpectrumBackgroundOf(look), AlbumStandIn) ?? SpectrumDesign.Create(look).OwnBackground;

    private static void Show(ColorWheelWindow window, Window? owner)
    {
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
        MoveTo(color);
        ShowColor(updateHex);
    }

    /// <summary>Puts the wheel, its marker and the slider on a color, without picking it.</summary>
    private void MoveTo(Color color)
    {
        (_hue, _saturation, _value) = RadioText.ToHsv(color);
        _value = Math.Max(_value, Brightness.Minimum);
        _syncing = true;
        Brightness.Value = _value;
        _syncing = false;
        DrawWheel();
    }

    /// <summary>The wheel moves to the bars' bottom color, top color or peak color, to change that one.</summary>
    private void SelectSlot(int slot)
    {
        if (slot == _slot || !IsLoaded)
        {
            _slot = slot;
            return;
        }
        _slot = slot;
        MoveTo(_bars[slot]);
        ShowColor(updateHex: true, picked: false);
    }

    /// <summary>
    /// Moves the marker, and shows the color: on the sample and the radio's text, or (for bar colors) in the color
    /// being set, on the sample bars and on the analyzer. <paramref name="picked"/> is false when the wheel has only
    /// moved to a color it already has.
    /// </summary>
    private void ShowColor(bool updateHex, bool picked = true)
    {
        var color = Current;
        double radius = WheelSize / 2 - 1, angle = _hue * Math.PI / 180;
        Canvas.SetLeft(Marker, WheelSize / 2 + Math.Cos(angle) * _saturation * radius - Marker.Width / 2);
        Canvas.SetTop(Marker, WheelSize / 2 - Math.Sin(angle) * _saturation * radius - Marker.Height / 2);
        if (ForUnit)
        {
            if (picked)
            {
                _bars[_slot] = color;
                ShowBars();
            }
            color = _bars[_slot];
        }
        else
        {
            SampleTitle.Foreground = new SolidColorBrush(RadioText.WithAlpha(color, 0xF2));
            SampleLine.Foreground = new SolidColorBrush(RadioText.WithAlpha(color, 0xC8));
            SampleContext.Foreground = new SolidColorBrush(RadioText.WithAlpha(color, 0x85));
            RadioText.Preview(color);
        }
        if (updateHex)
        {
            _syncing = true;
            HexBox.Text = RadioText.ToHex(color);
            _syncing = false;
        }
    }

    /// <summary>The colors on the slot dots, the sample and the analyzer.</summary>
    private void ShowBars()
    {
        if (_vuLook != null)
        {
            // The meters as they'll look: the color on its part, the other parts as the look has them now
            string spec = VuColors.Custom(_bars[0]);
            var look = _vuLook;
            var specs = VuColors.Parts.Select(p => p == _vuPart ? spec : WidgetMenu.VuColorOf(p, look)).ToArray();
            BarSample.Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x20));
            // With the domes hidden, the sample shows them only while their own color is being picked
            bool domes = _vuPart == VuPart.Domes || App.Instance.Settings.Current.VuMeterDomesOn;
            BarImage.Source = VuMeterDeck.SampleMeters(look, specs, AlbumStandIn, 214, 92, domes);
            VuMeterDeck.PreviewColor(_vuPart, look, spec);
            return;
        }
        if (_isBackground)
        {
            ShowSample(_sampleRun, _samplePeak, _bars[0]);
            SpectrumDeck.PreviewBackground(_look, BackgroundSpec);
            return;
        }
        for (int k = 0; k < _slotDots.Length; k++) _slotDots[k].Fill = new SolidColorBrush(_bars[k]);
        ShowSample(new[] { _bars[0], _bars[1] }, _bars[2], _sampleBack);
        SpectrumDeck.PreviewColors(_look, BarSpec);
    }

    private string BarSpec => SpectrumPalette.Custom(_bars[0], _bars[1], _bars[2]);
    private string BackgroundSpec => SpectrumBackground.Custom(_bars[0]);

    private void ShowSample(Color[] run, Color peak, Color back)
    {
        BarSample.Background = new SolidColorBrush(back);
        BarImage.Source = SampleBars(run, peak, back);
    }

    /// <summary>A small analyzer: bars rising through the colors of <paramref name="run"/>, each with its peak, on a background.</summary>
    private static ImageSource SampleBars(Color[] run, Color peak, Color back)
    {
        const double W = 214, H = 92, Bars = 16, Pitch = W / Bars, Bar = Pitch * 0.7;
        double[] levels = { 0.62, 0.84, 0.95, 0.78, 0.66, 0.72, 0.58, 0.5, 0.56, 0.44, 0.38, 0.46, 0.34, 0.26, 0.3, 0.18 };
        var picture = new DrawingGroup();
        using (var dc = picture.Open())
        {
            dc.DrawRectangle(new SolidColorBrush(back), null, new Rect(0, 0, W, H));
            var fill = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, H), EndPoint = new Point(0, 4) };
            for (int k = 0; k < run.Length; k++) fill.GradientStops.Add(new GradientStop(run[k], k / (double)Math.Max(1, run.Length - 1)));
            fill.Freeze();
            var tip = new SolidColorBrush(peak);
            tip.Freeze();
            for (int i = 0; i < Bars; i++)
            {
                double x = i * Pitch + (Pitch - Bar) / 2, h = levels[i] * (H - 8);
                dc.DrawRectangle(fill, null, new Rect(x, H - h, Bar, h));
                dc.DrawRectangle(tip, null, new Rect(x, Math.Max(0, H - h - 7), Bar, 2.2));
            }
        }
        picture.Freeze();
        var image = new DrawingImage(picture);
        image.Freeze();
        return image;
    }

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        _used = true;
        if (_vuLook != null)
        {
            WidgetMenu.SetVuColor(_vuPart, _vuLook, VuColors.Custom(_bars[0]));
        }
        else if (_look == null) RadioText.Use(RadioText.ToHex(Current));
        else if (_isBackground) WidgetMenu.SetSpectrumBackground(_look, BackgroundSpec);
        else WidgetMenu.SetSpectrumColors(_look, BarSpec);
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
