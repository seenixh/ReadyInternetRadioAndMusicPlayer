using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>
/// Five stars for rating a song or station (0 = not rated, up to 5). Clicking a star gives that many whole stars;
/// with partial stars turned on in Settings, each star is split into four instead: clicking the left quarter of a star
/// gives a quarter star, the middle a half, and so on. The stars fill in to show it as the mouse moves over them, and
/// clicking the rating it already has clears it. A rating given in quarters still shows in quarters when partial
/// stars are off. Screen readers and UI Automation see it as a slider from 0 to 5.
/// </summary>
public sealed class StarRating : FrameworkElement
{
    public const double Stars = 5;
    public const double Step = 0.25;

    /// <summary>Whether a click can give part of a star (¼, ½, ¾), or only whole stars. The "partial stars" setting.</summary>
    public static bool AllowPartial { get; set; }

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(StarRating),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender,
            OnValueChanged, (_, v) => Snap((double)v)));

    public static readonly DependencyProperty StarSizeProperty = DependencyProperty.Register(
        nameof(StarSize), typeof(double), typeof(StarRating),
        new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(StarRating),
        new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly), typeof(bool), typeof(StarRating), new PropertyMetadata(false));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(StarRating),
        new FrameworkPropertyMetadata(Frozen(Color.FromRgb(0xF5, 0xB3, 0x01)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EmptyBrushProperty = DependencyProperty.Register(
        nameof(EmptyBrush), typeof(Brush), typeof(StarRating),
        new FrameworkPropertyMetadata(Frozen(Color.FromArgb(0x99, 0x80, 0x80, 0x80)), FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly ToolTip _tip = new();
    private double? _hover;
    private Geometry? _star;
    private double _starFor;
    private readonly Dictionary<double, double> _fillWidths = new();

    public StarRating()
    {
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 300);
        // The setting may have changed since the tip was written
        ToolTipOpening += (_, _) => UpdateTip();
        Cursor = Cursors.Hand;
        UpdateTip();
    }

    /// <summary>What's being rated, for the tooltip: "song" or "station".</summary>
    public string Subject { get; set; } = "song";

    /// <summary>The rating: 0 (none) to 5 stars, in quarter steps.</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public double StarSize { get => (double)GetValue(StarSizeProperty); set => SetValue(StarSizeProperty, value); }
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public bool IsReadOnly { get => (bool)GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }

    /// <summary>The filled part of the stars.</summary>
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    /// <summary>The outline of the stars, and the empty part.</summary>
    public Brush EmptyBrush { get => (Brush)GetValue(EmptyBrushProperty); set => SetValue(EmptyBrushProperty, value); }

    /// <summary>A rating rounded to the nearest quarter star, between 0 and 5.</summary>
    public static double Snap(double value) =>
        double.IsNaN(value) ? 0 : Math.Clamp(Math.Round(value / Step) * Step, 0, Stars);

    /// <summary>"3¾ stars", "1 star", "Not rated".</summary>
    public static string Describe(double value)
    {
        value = Snap(value);
        if (value <= 0) return "Not rated";
        int whole = (int)Math.Floor(value);
        string part = (value - whole) switch { 0.25 => "¼", 0.5 => "½", 0.75 => "¾", _ => "" };
        string number = whole == 0 ? part : whole + part;
        return number + (value == 1 ? " star" : " stars");
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (StarRating)d;
        self.UpdateTip();
        if (UIElementAutomationPeer.FromElement(self) is StarRatingPeer peer)
            peer.RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, (double)e.OldValue, (double)e.NewValue);
    }

    // ------------------------------------------------------------------ layout and drawing

    protected override Size MeasureOverride(Size availableSize) =>
        new(Stars * StarSize + (Stars - 1) * Spacing, StarSize);

    protected override void OnRender(DrawingContext dc)
    {
        double size = StarSize, pitch = size + Spacing;
        // Catch the mouse between the stars too
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var star = StarGeometry(size);
        var outline = new Pen(EmptyBrush, Math.Max(1, size / 14)) { LineJoin = PenLineJoin.Round };
        outline.Freeze();
        double shown = _hover ?? Value;
        for (int i = 0; i < Stars; i++)
        {
            dc.PushTransform(new TranslateTransform(i * pitch, 0));
            double part = Math.Clamp(shown - i, 0, 1);
            if (part > 0)
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, FillWidth(star, size, part), size)));
                dc.DrawGeometry(Fill, null, star);
                dc.Pop();
            }
            dc.DrawGeometry(null, part >= 1 ? null : outline, star);
            dc.Pop();
        }
    }

    /// <summary>
    /// How far across to fill a star so that the given part of its surface is filled. Going by width alone, a quarter
    /// star would be little more than the tip of one arm.
    /// </summary>
    private double FillWidth(Geometry star, double size, double part)
    {
        if (part >= 1) return size;
        if (_fillWidths.TryGetValue(part, out var known)) return known;
        double total = star.GetArea();
        double low = 0, high = size;
        for (int i = 0; i < 14; i++)
        {
            double mid = (low + high) / 2;
            var clipped = Geometry.Combine(star, new RectangleGeometry(new Rect(0, 0, mid, size)), GeometryCombineMode.Intersect, null);
            if (clipped.GetArea() / total < part) low = mid; else high = mid;
        }
        return _fillWidths[part] = (low + high) / 2;
    }

    /// <summary>A five-pointed star filling a square of the given size.</summary>
    private Geometry StarGeometry(double size)
    {
        if (_star != null && _starFor == size) return _star;
        // Outer points on a circle, inner corners at 0.382 of the radius; sized so the star is as wide as the square
        double r = size / (2 * Math.Sin(72 * Math.PI / 180)) * 0.98;
        double inner = r * 0.382;
        double height = r * (1 + Math.Cos(36 * Math.PI / 180));
        double cx = size / 2, cy = (size - height) / 2 + r;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (int k = 0; k < 10; k++)
            {
                double angle = (-90 + k * 36) * Math.PI / 180;
                double radius = k % 2 == 0 ? r : inner;
                var p = new Point(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle));
                if (k == 0) ctx.BeginFigure(p, true, true);
                else ctx.LineTo(p, true, true);
            }
        }
        g.Freeze();
        _starFor = size;
        _fillWidths.Clear();
        return _star = g;
    }

    // ------------------------------------------------------------------ mouse

    /// <summary>
    /// The rating a click at this point gives: the star it's on, or with partial stars the quarter of the star's width
    /// it's in, rounded up. The four parts are equally wide so each is easy to hit; the stars light up to show what a
    /// click there gives.
    /// </summary>
    private double ValueAt(double x)
    {
        double pitch = StarSize + Spacing;
        int star = (int)Math.Clamp(Math.Floor(x / pitch), 0, Stars - 1);
        if (!AllowPartial) return star + 1;
        double within = Math.Clamp((x - star * pitch) / StarSize, 0, 1);
        double quarters = Math.Clamp(Math.Ceiling(within * 4), 1, 4);
        return star + quarters * Step;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsReadOnly || !IsEnabled) return;
        double v = ValueAt(e.GetPosition(this).X);
        if (_hover == v) return;
        _hover = v;
        UpdateTip();
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover == null) return;
        _hover = null;
        UpdateTip();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (IsReadOnly || !IsEnabled) return;
        double v = ValueAt(e.GetPosition(this).X);
        // Clicking the rating it has takes it away
        Value = Math.Abs(v - Value) < 0.001 ? 0 : v;
        _hover = null;
        UpdateTip();
        InvalidateVisual();
        e.Handled = true;
    }

    private void UpdateTip()
    {
        if (IsReadOnly) _tip.Content = Describe(Value);
        else if (_hover is { } h)
            _tip.Content = Math.Abs(h - Value) < 0.001 ? $"{Describe(h)} · click to clear the rating" : $"Rate it {Describe(h)}";
        else if (Value > 0) _tip.Content = $"{Describe(Value)} · click to change";
        else _tip.Content = AllowPartial
            ? $"Rate this {Subject}: click a star (the left part of a star for a quarter or half star)"
            : $"Rate this {Subject}: click a star";
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new StarRatingPeer(this);

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>A slider from 0 to 5 stars for UI Automation.</summary>
    private sealed class StarRatingPeer : FrameworkElementAutomationPeer, IRangeValueProvider
    {
        public StarRatingPeer(StarRating owner) : base(owner) { }

        private StarRating Rating => (StarRating)Owner;

        protected override string GetClassNameCore() => nameof(StarRating);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

        protected override string GetNameCore()
        {
            var name = base.GetNameCore();
            return string.IsNullOrEmpty(name) ? "Rating" : name;
        }

        protected override string GetHelpTextCore() => Describe(Rating.Value);

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.RangeValue ? this : base.GetPattern(patternInterface);

        public void SetValue(double value)
        {
            if (!IsEnabled() || Rating.IsReadOnly) throw new ElementNotEnabledException();
            Rating.Value = AllowPartial ? value : Math.Round(value, MidpointRounding.AwayFromZero);
        }

        public double Value => Rating.Value;
        public bool IsReadOnly => Rating.IsReadOnly;
        public double Maximum => Stars;
        public double Minimum => 0;
        public double LargeChange => 1;
        public double SmallChange => AllowPartial ? Step : 1;
    }
}
