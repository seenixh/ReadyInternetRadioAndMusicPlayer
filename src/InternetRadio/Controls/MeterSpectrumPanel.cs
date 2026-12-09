using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace InternetRadio.Controls;

/// <summary>
/// The VU meters' piece. On its own it holds just the meters. With the spectrum analyzer put together with them, the
/// analyzer moves in from its own piece and the two make one: both meters and then the analyzer, the analyzer and then
/// both meters, or the analyzer between the two meters; or the meters stacked, one above the other at half their
/// height, with the analyzer taking the room the second meter left. Side by side, the meters give up the column with
/// their MODE button, which becomes a key shown while the pointer is on the piece, and the analyzer takes a meter's
/// size: three windows of one size in a row. The piece is scaled to the width the meters have on their own. Whichever
/// part the pointer is over comes to the front, so its strips can run along the whole piece, and a grip shows on its
/// top edge: drag it left or right to move the part, and the other makes room. Stacked meters have a grab bar beside
/// their grip: drag it up and they grow, up to twice their height, and the analyzer grows as tall beside them and gets
/// narrower to make room.
/// </summary>
public sealed class MeterSpectrumPanel : Panel
{
    public const string Apart = "Apart", MetersLeft = "MetersLeft", MetersRight = "MetersRight", MetersAround = "MetersAround",
        StackedLeft = "StackedLeft", StackedRight = "StackedRight";

    /// <summary>The ways the meters and the analyzer can sit, for menus and settings.</summary>
    public static IReadOnlyList<SpectrumOption> Arrangements { get; } = new SpectrumOption[]
    {
        new(Apart, "Apart, each on its own piece"),
        new(MetersLeft, "Together: meters, then the analyzer"),
        new(MetersRight, "Together: the analyzer, then the meters"),
        new(MetersAround, "Together: the analyzer between the meters"),
        new(StackedLeft, "Together: meters stacked, then the analyzer"),
        new(StackedRight, "Together: the analyzer, then meters stacked"),
    };

    public static string Find(string? key) => Arrangements.FirstOrDefault(a => a.Key == key)?.Key ?? Apart;

    public static bool IsStacked(string? arrangement) => arrangement is StackedLeft or StackedRight;

    // In the meters' units: the metal between two windows, and the analyzer, as wide as a meter and as tall
    private const double Gap = 16, MeterWidth = VuMeterDeck.MeterWidth, SpectrumWidth = MeterWidth;
    private const double PieceHeight = VuMeterDeck.DeckHeight;
    private const double SpectrumStretch = PieceHeight / SpectrumDeck.DeckHeight;
    // Every arrangement is as wide as this, so the piece is as tall whichever is chosen
    private const double Span = 2 * MeterWidth + SpectrumWidth + 2 * Gap;
    // Stacked, the meters are drawn small enough for both to stand in the piece's height, and the analyzer takes the rest
    private const double StackScale = PieceHeight / (2 * PieceHeight + VuMeterDeck.StackGap);

    /// <summary>How much taller than the analyzer the grab bar can make the stacked meters.</summary>
    public const double MaxGrowth = 2;

    /// <summary>Where the meters and the analyzer sit, from the left, how wide each is, and how much the meters are scaled.</summary>
    private readonly record struct Places(double MetersAt, double MetersWidth, double MetersScale, double SpectrumAt, double SpectrumWidth)
    {
        public double MetersCenter => MetersAt + MetersWidth / 2;
        public double SpectrumCenter => SpectrumAt + SpectrumWidth / 2;
    }

    /// <summary>Where the parts sit in an arrangement; stacked meters as big as <see cref="StackGrowth"/> makes them.</summary>
    private Places PlacesOf(string arrangement)
    {
        double stackScale = StackScale * _growth, stackWidth = MeterWidth * stackScale, wideSpectrum = Span - stackWidth - Gap;
        return arrangement switch
        {
            MetersRight => new(SpectrumWidth + Gap, 2 * MeterWidth + Gap, 1, 0, SpectrumWidth),
            MetersAround => new(0, Span, 1, MeterWidth + Gap, SpectrumWidth),
            StackedLeft => new(0, stackWidth, stackScale, stackWidth + Gap, wideSpectrum),
            StackedRight => new(wideSpectrum + Gap, stackWidth, stackScale, 0, wideSpectrum),
            _ => new(0, 2 * MeterWidth + Gap, 1, 2 * MeterWidth + 2 * Gap, SpectrumWidth),
        };
    }

    /// <summary>
    /// How the arrangement changes when the meters are stacked or put side by side again (their Stack key): stacked
    /// on the side they were on, or side by side on the side they were stacked on. Apart, stacking puts them together.
    /// </summary>
    public static string Restacked(string? arrangement) => Find(arrangement) switch
    {
        StackedLeft => MetersLeft,
        StackedRight => MetersRight,
        MetersRight => StackedRight,
        _ => StackedLeft,
    };

    private string _arrangement = Apart;
    private SpectrumDeck? _spectrum;
    private double _growth = 1;

    // The grips on the parts' top edges: one for the meters (one on each, with the analyzer between them), one for the analyzer
    private readonly Border[] _meterGrips;
    private readonly Border _spectrumGrip;
    private UIElement? _dragging;
    private string _dragFrom = Apart;
    private double _pressX, _dragStart, _dragCenter;

    // The grab bar beside the stacked meters' grip, and a drag of it under way
    private readonly Border _growBar;
    private bool _growing;
    private double _pressY, _pressGrowth, _pixelsPerUnit = 1;

    /// <summary>Someone dragged the meters or the analyzer to a new place: the arrangement they're in now. The piece already shows it.</summary>
    public event EventHandler<string>? ArrangementChosen;

    /// <summary>
    /// The stacked meters' grab bar is being dragged: the size it asks for, from 1 to <see cref="MaxGrowth"/>. Whoever
    /// handles it sets <see cref="StackGrowth"/> (keeping the piece's bottom edge still, say); with no handler, the
    /// piece takes the size itself.
    /// </summary>
    public event EventHandler<double>? GrowthDragged;

    /// <summary>The grab bar was let go (or double-clicked): <see cref="StackGrowth"/> is the size to keep.</summary>
    public event EventHandler? GrowthPicked;

    public MeterSpectrumPanel()
    {
        _meterGrips = new[] { MakeGrip("the meters"), MakeGrip("the meters") };
        _spectrumGrip = MakeGrip("the analyzer");
        _growBar = MakeGrowBar();
        foreach (var grip in _meterGrips) Children.Add(grip);
        Children.Add(_spectrumGrip);
        Children.Add(_growBar);
        AddHandler(MouseMoveEvent, new MouseEventHandler((_, _) => UpdateGrips()), handledEventsToo: true);
    }

    /// <summary>
    /// How tall the stacked meters are, from 1 (each meter half its usual height) to <see cref="MaxGrowth"/> (twice
    /// that). The analyzer beside them stays as tall as they are, and gives up width to them.
    /// </summary>
    public double StackGrowth
    {
        get => _growth;
        set
        {
            value = Math.Clamp(double.IsFinite(value) ? value : 1, 1, MaxGrowth);
            if (Math.Abs(value - _growth) < 0.0005) return;
            _growth = value;
            if (Stacked) Lay();
        }
    }

    private bool Stacked => _spectrum != null && IsStacked(_arrangement);

    /// <summary>How tall the piece is, in the meters' units: taller with stacked meters grown.</summary>
    private double PieceTall => Stacked ? PieceHeight * _growth : PieceHeight;

    private VuMeterDeck? Meters => InternalChildren.OfType<VuMeterDeck>().FirstOrDefault();

    /// <summary>How the meters and the analyzer sit now: <see cref="Apart"/> unless the analyzer is here.</summary>
    public string Arrangement => _spectrum == null ? Apart : _arrangement;

    /// <summary>
    /// Takes the analyzer in from <paramref name="home"/>, its own piece, and lays it out with the meters as
    /// <paramref name="arrangement"/> says; <see cref="Apart"/> (or null) sends it back.
    /// </summary>
    public void Combine(SpectrumDeck spectrum, Decorator home, string? arrangement)
    {
        arrangement = Find(arrangement);
        if (_dragging != null && arrangement != _arrangement) CancelDrag();
        if (_growing && !IsStacked(arrangement) && _growBar.IsMouseCaptured) _growBar.ReleaseMouseCapture();
        if (arrangement == Apart)
        {
            if (_spectrum != null)
            {
                var leaving = _spectrum;
                _spectrum = null;
                Children.Remove(leaving);
                leaving.RenderTransform = Transform.Identity;
                leaving.DisplayWidth = SpectrumDeck.DeckWidth;
                leaving.StripReach = default;
                leaving.CanStretch = true;
                home.Child = leaving;
            }
        }
        else if (_spectrum == null)
        {
            if (home.Child == spectrum) home.Child = null;
            Children.Add(spectrum);
            _spectrum = spectrum;
        }
        _arrangement = arrangement;
        Lay();
        // The gaps between the windows count as the piece, so the Mode key doesn't flicker on the way across
        Background = _spectrum != null ? Brushes.Transparent : null;
        if (Meters is { } meters) meters.PieceHovered = _spectrum != null && IsMouseOver;
        UpdateGrips();
    }

    /// <summary>Sets up the meters and the analyzer for the arrangement: how the meters stand, and the analyzer's size.</summary>
    private void Lay()
    {
        var at = PlacesOf(_arrangement);
        if (Meters is { } meters)
        {
            bool together = _spectrum != null;
            bool stacked = together && IsStacked(_arrangement);
            meters.Stacked = stacked;
            meters.Between = !together || stacked ? null : _arrangement == MetersAround ? SpectrumWidth + 2 * Gap : Gap;
            // Small stacked meters keep keys the size of the analyzer's; the strips run along the whole piece
            meters.KeyZoom = together ? 1 / at.MetersScale : 1;
            meters.StripReach = together ? new Thickness(at.MetersAt, 0, Span - at.MetersAt - at.MetersWidth, 0) : default;
        }
        if (_spectrum is { } s)
        {
            // As tall as the meters beside it (grown with them, stacked), so its own grab bar is hidden; its strip of
            // colors runs along the whole piece
            s.Stretch = SpectrumStretch * PieceTall / PieceHeight;
            s.CanStretch = false;
            s.DisplayWidth = at.SpectrumWidth;
            s.StripReach = new Thickness(at.SpectrumAt, 0, Span - at.SpectrumAt - at.SpectrumWidth, 0);
        }
        InvalidateMeasure();
        InvalidateArrange();
    }

    /// <summary>How much the piece is scaled to fit the width the meters have on their own.</summary>
    private static double Fit(double width) => (double.IsFinite(width) && width > 0 ? width : VuMeterDeck.DeckWidth) / Span;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in InternalChildren) child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (_spectrum == null) return Meters?.DesiredSize ?? default;
        double k = Fit(availableSize.Width);
        return new Size(Span * k, PieceTall * k);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var meters = Meters;
        if (_spectrum == null)
        {
            if (meters != null)
            {
                Place(meters, Matrix.Identity);
                meters.Arrange(new Rect(meters.DesiredSize));
            }
            foreach (var grip in _meterGrips.Append(_spectrumGrip).Append(_growBar)) grip.Arrange(new Rect(grip.DesiredSize));
            return finalSize;
        }
        double k = Fit(finalSize.Width);
        var at = PlacesOf(_arrangement);
        double metersAt = at.MetersAt, spectrumAt = at.SpectrumAt;
        // The part being dragged follows the pointer
        if (_dragging is VuMeterDeck) metersAt = _dragCenter - at.MetersWidth / 2;
        else if (_dragging != null) spectrumAt = _dragCenter - at.SpectrumWidth / 2;
        if (meters != null)
        {
            Place(meters, new Matrix(at.MetersScale * k, 0, 0, at.MetersScale * k, metersAt * k, 0));
            meters.Arrange(new Rect(meters.DesiredSize));
        }
        Place(_spectrum, new Matrix(k, 0, 0, k, spectrumAt * k, 0));
        _spectrum.Arrange(new Rect(_spectrum.DesiredSize));

        // The grips straddle the top edges, in the middle of what they move: with the analyzer between the meters, one
        // on each meter. Stacked meters have their grab bar beside their grip, the two in the middle together.
        bool around = _arrangement == MetersAround;
        double first = around ? metersAt + MeterWidth / 2 : metersAt + at.MetersWidth / 2;
        if (Stacked)
        {
            double grip = _meterGrips[0].DesiredSize.Width, bar = _growBar.DesiredSize.Width, left = first * k - (grip + GripSpacing + bar) / 2;
            PutGrip(_meterGrips[0], left + grip / 2, 0);
            PutGrip(_growBar, left + grip + GripSpacing + bar / 2, 0);
        }
        else
        {
            PutGrip(_meterGrips[0], first * k, 0);
            _growBar.Arrange(new Rect(_growBar.DesiredSize));
        }
        PutGrip(_meterGrips[1], (metersAt + at.MetersWidth - MeterWidth / 2) * k, 0);
        PutGrip(_spectrumGrip, (spectrumAt + at.SpectrumWidth / 2) * k, 0);
        return finalSize;
    }

    private const double GripSpacing = 4;

    private static void PutGrip(FrameworkElement grip, double centerX, double edgeY)
    {
        var size = grip.DesiredSize;
        grip.Arrange(new Rect(centerX - size.Width / 2, edgeY - size.Height / 2, size.Width, size.Height));
    }

    /// <summary>Scales and moves a part into its place, changing its transform only when the place changes.</summary>
    private static void Place(UIElement part, Matrix matrix)
    {
        if (part.RenderTransform is MatrixTransform now && now.Matrix == matrix) return;
        if (matrix.IsIdentity && (part.RenderTransform == null || part.RenderTransform.Value.IsIdentity)) return;
        part.RenderTransform = matrix.IsIdentity ? Transform.Identity : new MatrixTransform(matrix);
    }

    // ------------------------------------------------------------------ the part under the pointer comes to the front

    protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
    {
        base.OnVisualChildrenChanged(visualAdded, visualRemoved);
        if (visualAdded is VuMeterDeck or SpectrumDeck) ((UIElement)visualAdded).MouseEnter += ToFront;
        if (visualRemoved is VuMeterDeck or SpectrumDeck)
        {
            var removed = (UIElement)visualRemoved;
            removed.MouseEnter -= ToFront;
            removed.Effect = null;
            SetZIndex(removed, 0);
        }
    }

    private void ToFront(object sender, MouseEventArgs e) => ToFront((UIElement)sender);

    private void ToFront(UIElement part)
    {
        if (_dragging != null) return;
        foreach (UIElement child in InternalChildren)
            if (child is VuMeterDeck or SpectrumDeck) SetZIndex(child, child == part ? 1 : 0);
    }

    // The meters' Mode key shows while the pointer is anywhere on the piece, the analyzer too

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        if (Meters is { } meters) meters.PieceHovered = _spectrum != null;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (Meters is { } meters) meters.PieceHovered = false;
        UpdateGrips();
    }

    // ------------------------------------------------------------------ moving the parts

    private static readonly Brush GripFill = Frozen(new SolidColorBrush(Color.FromArgb(0xE0, 0x12, 0x12, 0x16)));
    private static readonly Brush GripEdge = Frozen(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GripEdgeLit = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush DotIdle = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)));
    private static readonly Brush DotLit = Frozen(new SolidColorBrush(Colors.White));

    /// <summary>A grip for moving a part left or right: a small pill of dots, lit under the pointer.</summary>
    private Border MakeGrip(string what)
    {
        var dots = new UniformGrid { Rows = 2, Columns = 3, Width = 14, Height = 7, IsHitTestVisible = false };
        for (int i = 0; i < 6; i++)
            dots.Children.Add(new Ellipse { Width = 2.6, Height = 2.6, Fill = DotIdle, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var grip = new Border
        {
            Width = 32, Height = 14, CornerRadius = new CornerRadius(7), Background = GripFill, BorderBrush = GripEdge,
            BorderThickness = new Thickness(1), Child = dots, Cursor = Cursors.SizeWE, Opacity = 0, IsHitTestVisible = false,
            Visibility = Visibility.Collapsed, ToolTip = $"Drag left or right to move {what}",
        };
        AutomationProperties.SetName(grip, $"Move {what}");
        SetZIndex(grip, 10);
        void Ink()
        {
            bool lit = grip.IsMouseOver || grip.IsMouseCaptured;
            grip.BorderBrush = lit ? GripEdgeLit : GripEdge;
            foreach (var dot in dots.Children.OfType<Ellipse>()) dot.Fill = lit ? DotLit : DotIdle;
        }
        grip.MouseEnter += (_, _) => Ink();
        grip.MouseLeave += (_, _) =>
        {
            Ink();
            UpdateGrips();
        };
        grip.MouseLeftButtonDown += (_, e) =>
        {
            // A press here moves the part, not the radio
            e.Handled = true;
            BeginDrag(grip, e);
            Ink();
        };
        grip.MouseMove += (_, e) =>
        {
            if (grip.IsMouseCaptured) DragTo(e);
        };
        grip.MouseLeftButtonUp += (_, e) =>
        {
            if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            e.Handled = true;
        };
        grip.LostMouseCapture += (_, _) =>
        {
            EndDrag();
            Ink();
        };
        return grip;
    }

    /// <summary>Shows the grips of the part the pointer is over (and of the one being dragged).</summary>
    private void UpdateGrips()
    {
        bool together = _spectrum != null;
        var meters = Meters;
        bool onMeters = together && (_dragging is VuMeterDeck || _growing
            || (_dragging == null && (meters?.IsMouseOver == true || _meterGrips.Any(g => g.IsMouseOver) || _growBar.IsMouseOver)));
        bool onSpectrum = together && !_growing && (_dragging is SpectrumDeck || (_dragging == null && (_spectrum!.IsMouseOver || _spectrumGrip.IsMouseOver)));
        // Over the meters' strip, which can reach across the analyzer, the pointer is on the meters
        if (onMeters && onSpectrum && _dragging == null) onSpectrum = _spectrumGrip.IsMouseOver;
        ShowGrip(_meterGrips[0], together, onMeters);
        ShowGrip(_meterGrips[1], together && _arrangement == MetersAround, onMeters);
        ShowGrip(_spectrumGrip, together, onSpectrum);
        // The grab bar shows with the stacked meters' grip, but not while they're being moved
        ShowGrip(_growBar, Stacked, onMeters && _dragging == null);
    }

    private static void ShowGrip(Border grip, bool there, bool shown)
    {
        grip.Visibility = there ? Visibility.Visible : Visibility.Collapsed;
        shown &= there;
        if (grip.IsHitTestVisible == shown) return;
        grip.IsHitTestVisible = shown;
        grip.BeginAnimation(OpacityProperty, new DoubleAnimation(shown ? 1 : 0, SpectrumDeck.KeyFade));
    }

    private void BeginDrag(Border grip, MouseButtonEventArgs e)
    {
        if (_spectrum == null || _dragging != null || _growing) return;
        UIElement? part = grip == _spectrumGrip ? _spectrum : Meters;
        if (part == null) return;
        var at = PlacesOf(_arrangement);
        _dragging = part;
        _dragFrom = _arrangement;
        _pressX = e.GetPosition(this).X;
        _dragStart = _dragCenter = part is VuMeterDeck ? at.MetersCenter : at.SpectrumCenter;
        SetZIndex(part, 2);
        // It lifts off the piece a little while it moves
        part.Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Direction = 270, Opacity = 0.6 };
        grip.CaptureMouse();
        UpdateGrips();
    }

    /// <summary>
    /// The part follows the pointer, and the piece takes the arrangement that has its place nearest: the other part
    /// makes room as it passes.
    /// </summary>
    private void DragTo(MouseEventArgs e)
    {
        if (_dragging == null) return;
        bool meters = _dragging is VuMeterDeck;
        string[] choices = IsStacked(_arrangement) ? new[] { StackedLeft, StackedRight } : new[] { MetersLeft, MetersAround, MetersRight };
        double Center(string a) => meters ? PlacesOf(a).MetersCenter : PlacesOf(a).SpectrumCenter;
        double low = choices.Min(Center) - 30, high = choices.Max(Center) + 30;
        _dragCenter = Math.Clamp(_dragStart + (e.GetPosition(this).X - _pressX) / Fit(ActualWidth), low, high);
        string nearest = choices.MinBy(a => Math.Abs(Center(a) - _dragCenter))!;
        if (nearest != _arrangement)
        {
            _arrangement = nearest;
            Lay();
        }
        InvalidateArrange();
    }

    /// <summary>Lets the part settle into its place, and keeps the arrangement if it changed.</summary>
    private void EndDrag()
    {
        if (_dragging == null) return;
        var part = _dragging;
        _dragging = null;
        part.Effect = null;
        ToFront(part);
        InvalidateArrange();
        UpdateGrips();
        if (_arrangement != _dragFrom) ArrangementChosen?.Invoke(this, _arrangement);
    }

    /// <summary>Drops a drag without keeping it: the arrangement changed from elsewhere meanwhile.</summary>
    private void CancelDrag()
    {
        var part = _dragging;
        if (part == null) return;
        _dragging = null;
        part.Effect = null;
        foreach (var grip in _meterGrips.Append(_spectrumGrip))
            if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
    }

    // ------------------------------------------------------------------ making stacked meters bigger

    private static readonly Brush RidgeIdle = Frozen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)));

    /// <summary>
    /// The stacked meters' grab bar: a pill with two ridges, like the analyzer's own, beside their grip. Drag it up to
    /// make the meters bigger, down to make them smaller; double-click it for their smallest size.
    /// </summary>
    private Border MakeGrowBar()
    {
        var ridges = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
        for (int i = 0; i < 2; i++)
            ridges.Children.Add(new Border { Width = 20, Height = 1.3, Background = RidgeIdle, Margin = new Thickness(0, i == 0 ? 0 : 2.4, 0, 0) });
        var bar = new Border
        {
            Width = 38, Height = 14, CornerRadius = new CornerRadius(7), Background = GripFill, BorderBrush = GripEdge,
            BorderThickness = new Thickness(1), Child = ridges, Cursor = Cursors.SizeNS, Opacity = 0, IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            ToolTip = "Drag up to make the meters and the analyzer taller (the analyzer gets narrower), down to make them shorter. Double-click for their smallest size.",
        };
        AutomationProperties.SetName(bar, "Meters' size");
        SetZIndex(bar, 10);
        void Ink()
        {
            bool lit = bar.IsMouseOver || _growing;
            bar.BorderBrush = lit ? GripEdgeLit : GripEdge;
            foreach (var ridge in ridges.Children.OfType<Border>()) ridge.Background = lit ? DotLit : RidgeIdle;
        }
        bar.MouseEnter += (_, _) => Ink();
        bar.MouseLeave += (_, _) =>
        {
            Ink();
            UpdateGrips();
        };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            // A press here sizes the meters, not the radio
            e.Handled = true;
            if (!Stacked || _dragging != null) return;
            if (e.ClickCount == 2)
            {
                PickGrowth(1);
                GrowthPicked?.Invoke(this, EventArgs.Empty);
                return;
            }
            _pixelsPerUnit = Math.Max(0.01, (PointToScreen(new Point(0, 100)).Y - PointToScreen(new Point(0, 0)).Y) / 100);
            _pressY = PointToScreen(e.GetPosition(this)).Y;
            _pressGrowth = _growth;
            _growing = true;
            bar.CaptureMouse();
            Ink();
        };
        bar.MouseMove += (_, e) =>
        {
            if (!_growing || !bar.IsMouseCaptured) return;
            // On screen, so it doesn't matter that the radio moves up as the meters grow
            double y = PointToScreen(e.GetPosition(this)).Y;
            double growth = Math.Clamp(_pressGrowth + (_pressY - y) / _pixelsPerUnit / (PieceHeight * Fit(ActualWidth)), 1, MaxGrowth);
            if (Math.Abs(growth - _growth) >= 0.002) PickGrowth(growth);
        };
        bar.MouseLeftButtonUp += (_, e) =>
        {
            if (bar.IsMouseCaptured) bar.ReleaseMouseCapture();
            e.Handled = true;
        };
        bar.LostMouseCapture += (_, _) =>
        {
            if (!_growing) return;
            _growing = false;
            Ink();
            UpdateGrips();
            GrowthPicked?.Invoke(this, EventArgs.Empty);
        };
        return bar;
    }

    private void PickGrowth(double growth)
    {
        if (GrowthDragged != null) GrowthDragged.Invoke(this, growth);
        else StackGrowth = growth;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
