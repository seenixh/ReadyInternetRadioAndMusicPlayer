using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace InternetRadio.Views;

/// <summary>
/// Puts the radio's pieces (the radio itself, the world map, the VU meters, the spectrum analyzer and the equalizer) in
/// any order, top to bottom. Hover over a piece and a grip shows on its left side, halfway down, greyed out; hover over
/// the grip and it lights up. Press it and drag up or down: the piece lifts off the stack, over the others, a little
/// bigger and with a deeper shadow, and follows the pointer, and the other pieces make room as it passes them. Let go
/// and it settles into its new place, which is kept (<see cref="WidgetUnits.Order"/>). The window stays put meanwhile.
/// On the modern radio, whose units sit on one shared plate, a lifted unit rides on a card of that metal of its own.
/// </summary>
internal sealed class PieceMover
{
    private sealed class Piece(string key, FrameworkElement element, Border grip)
    {
        public string Key { get; } = key;
        public FrameworkElement Element { get; } = element;
        public Border Grip { get; } = grip;
    }

    private static readonly Brush DotIdle = Frozen(Color.FromRgb(0x9A, 0xA0, 0xA6));
    private static readonly Brush DotLit = Frozen(Colors.White);
    private static readonly Brush BackIdle = Frozen(Color.FromArgb(0x30, 0, 0, 0));
    private static readonly Brush BackLit = Frozen(Color.FromArgb(0x90, 0, 0, 0));

    /// <summary>How much bigger a piece gets while it's lifted.</summary>
    private const double Lift = 1.025;

    private readonly Window _window;
    private readonly Grid _root;
    private readonly double _gripLeft;
    private readonly Action _relayout;
    private readonly Func<FrameworkElement>? _makeCard;
    private readonly List<Piece> _pieces = new();
    private FrameworkElement? _card;

    private Piece? _dragging;

    /// <summary>The piece the pointer is over: anywhere across its band of the radio, the margins beside it included, where its grip is.</summary>
    private Piece? _hovered;
    private double _pressY, _startTop;
    private TranslateTransform? _shift;
    private ScaleTransform? _grow;
    private Transform? _ownTransform;
    private Point _ownOrigin;
    private Effect? _ownEffect;
    private int _ownZ;

    /// <param name="root">The grid the pieces are stacked in, a row each; the grips go in it too.</param>
    /// <param name="gripLeft">How far in from the grid's left edge the grips sit.</param>
    /// <param name="relayout">Lays the pieces out again after their order changed (the radio's layout settings).</param>
    /// <param name="makeCard">For pieces without a plate of their own: the card a lifted piece rides on.</param>
    public PieceMover(Window window, Grid root, double gripLeft, Action relayout, Func<FrameworkElement>? makeCard,
        params (string Key, FrameworkElement Element)[] pieces)
    {
        _window = window;
        _root = root;
        _gripLeft = gripLeft;
        _relayout = relayout;
        _makeCard = makeCard;
        foreach (var (key, element) in pieces)
        {
            var dots = new UniformGrid { Rows = 3, Columns = 2, Width = 7, Height = 13, IsHitTestVisible = false };
            for (int i = 0; i < 6; i++)
                dots.Children.Add(new Ellipse { Width = 2.6, Height = 2.6, Fill = DotIdle, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            string what = Name(key);
            var grip = new Border
            {
                Width = 13, Height = 30, CornerRadius = new CornerRadius(4), Background = BackIdle, Child = dots,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.SizeNS, Opacity = 0, IsHitTestVisible = false,
                ToolTip = $"Drag up or down to move {what}",
            };
            AutomationProperties.SetName(grip, $"Move {what}");
            Panel.SetZIndex(grip, 20);
            root.Children.Add(grip);

            var piece = new Piece(key, element, grip);
            _pieces.Add(piece);
            grip.MouseEnter += (_, _) => Refresh(piece);
            grip.MouseLeave += (_, _) => Refresh(piece);
            grip.MouseLeftButtonDown += (_, e) => Begin(piece, e);
            grip.MouseMove += (_, e) => Move(e);
            grip.MouseLeftButtonUp += (_, e) =>
            {
                if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
                e.Handled = true;
            };
            grip.LostMouseCapture += (_, _) => End();
        }
        root.AddHandler(UIElement.MouseMoveEvent, new MouseEventHandler((_, e) => Hover(e.GetPosition(_root))), handledEventsToo: true);
        root.MouseLeave += (_, _) => Hover(null);
        window.MouseLeave += (_, _) => Hover(null);
        Sync();
    }

    private void Hover(Point? at)
    {
        Piece? over = null;
        if (at is { } p && p.X >= 0 && p.X <= _root.ActualWidth)
            over = Shown().FirstOrDefault(piece =>
            {
                var band = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(piece.Element);
                return p.Y >= band.Top && p.Y < band.Bottom;
            });
        if (over == _hovered) return;
        var was = _hovered;
        _hovered = over;
        if (was != null) Refresh(was);
        if (over != null) Refresh(over);
    }

    private static string Name(string key) => key switch
    {
        WidgetUnits.MapKey => "the world map",
        WidgetUnits.MetersKey => "the VU meters",
        WidgetUnits.SpectrumKey => "the spectrum analyzer",
        WidgetUnits.EqualizerKey => "the equalizer",
        _ => "the radio",
    };

    /// <summary>Puts each grip beside its piece, halfway down it, after the pieces were laid out.</summary>
    public void Sync()
    {
        foreach (var piece in _pieces)
        {
            var m = piece.Element.Margin;
            Grid.SetRow(piece.Grip, Grid.GetRow(piece.Element));
            piece.Grip.Margin = new Thickness(_gripLeft, m.Top, 0, m.Bottom);
            // A hidden piece's grip takes no room, or its row would open a gap in the stack
            piece.Grip.Visibility = piece.Element.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            Refresh(piece);
        }
    }

    private List<Piece> Shown() =>
        _pieces.Where(p => p.Element.Visibility == Visibility.Visible).OrderBy(p => Grid.GetRow(p.Element)).ToList();

    /// <summary>The grip shows while the pointer is over its piece (with another piece to move it past), greyed out, and lights up while it's over the grip itself or the piece is being moved.</summary>
    private void Refresh(Piece piece)
    {
        bool moving = _dragging == piece;
        bool show = moving || (_dragging == null && piece.Element.Visibility == Visibility.Visible && Shown().Count > 1
            && (_hovered == piece || piece.Grip.IsMouseOver));
        bool lit = moving || piece.Grip.IsMouseOver;
        piece.Grip.IsHitTestVisible = show;
        piece.Grip.Background = lit ? BackLit : BackIdle;
        foreach (var dot in ((Panel)piece.Grip.Child).Children.OfType<Shape>()) dot.Fill = lit ? DotLit : DotIdle;
        double opacity = show ? 1 : 0;
        if (Math.Abs(piece.Grip.Opacity - opacity) > 0.01 || piece.Grip.HasAnimatedProperties)
            piece.Grip.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(show ? 120 : 220)));
    }

    /// <summary>Where the piece's top is in the grid, as laid out (not where it's lifted to).</summary>
    private double LayoutTop(FrameworkElement element) =>
        System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(element).Top + element.Margin.Top;

    private void Begin(Piece piece, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_dragging != null || Shown().Count < 2) return;
        _dragging = piece;
        _pressY = e.GetPosition(_root).Y;
        _startTop = LayoutTop(piece.Element);

        // Lifted: over the other pieces, a little bigger, with a deeper shadow under it
        var element = piece.Element;
        _ownTransform = element.RenderTransform;
        _ownOrigin = element.RenderTransformOrigin;
        _ownEffect = element.Effect;
        _ownZ = Panel.GetZIndex(element);
        _shift = new TranslateTransform();
        _grow = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        var lifted = new TransformGroup { Children = { _grow, _shift } };
        element.RenderTransform = lifted;
        var shadow = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 14, Direction = 270, Opacity = 0.7 };
        Panel.SetZIndex(element, 15);
        if (_makeCard?.Invoke() is { } card)
        {
            _card = card;
            card.IsHitTestVisible = false;
            card.RenderTransformOrigin = new Point(0.5, 0.5);
            card.RenderTransform = lifted;
            card.Effect = shadow;
            Panel.SetZIndex(card, 14);
            _root.Children.Add(card);
            PlaceCard(piece);
        }
        else element.Effect = shadow;
        piece.Grip.RenderTransform = _shift;
        var grow = new DoubleAnimation(Lift, TimeSpan.FromMilliseconds(140)) { EasingFunction = new QuadraticEase() };
        _grow.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        _grow.BeginAnimation(ScaleTransform.ScaleYProperty, grow);

        WidgetUnits.HoldWindow = true;
        piece.Grip.CaptureMouse();
        Refresh(piece);
    }

    private void Move(MouseEventArgs e)
    {
        if (_dragging is not { } piece || _shift == null || !piece.Grip.IsMouseCaptured) return;
        var shown = Shown();
        double height = piece.Element.ActualHeight;
        // It goes no further than the ends of the stack
        double first = shown.Min(p => LayoutTop(p.Element)), last = shown.Max(p => LayoutTop(p.Element) + p.Element.ActualHeight);
        double top = Math.Clamp(_startTop + e.GetPosition(_root).Y - _pressY, first - 12, Math.Max(first, last - height + 12));

        // The others make room as its middle passes theirs
        var others = shown.Where(p => p != piece).ToList();
        double middle = top + height / 2;
        int place = others.Count(p => LayoutTop(p.Element) + p.Element.ActualHeight / 2 < middle);
        if (place != shown.IndexOf(piece))
        {
            var s = App.Instance.Settings.Current;
            var order = WidgetUnits.Order(s);
            order.Remove(piece.Key);
            int at = place == 0 ? order.IndexOf(others[0].Key) : order.IndexOf(others[place - 1].Key) + 1;
            order.Insert(at, piece.Key);
            WidgetUnits.SetOrder(s, order);
            _relayout();
            PlaceCard(piece);
            _root.UpdateLayout();
            PlaceMapKeys();
        }
        _shift.Y = top - LayoutTop(piece.Element);
    }

    /// <summary>The card goes under the lifted piece, a little bigger than it all round.</summary>
    private void PlaceCard(Piece piece)
    {
        if (_card == null) return;
        const double rim = 10;
        var m = piece.Element.Margin;
        Grid.SetRow(_card, Grid.GetRow(piece.Element));
        Grid.SetColumnSpan(_card, Math.Max(1, _root.ColumnDefinitions.Count));
        _card.Margin = new Thickness(m.Left - rim, m.Top - rim, m.Right - rim, m.Bottom - rim);
    }

    private void End()
    {
        if (_dragging is not { } piece || _shift is not { } shift || _grow is not { } grow) return;
        _dragging = null;
        WidgetUnits.HoldWindow = false;
        App.Instance.Settings.Save();

        // Settles into its place
        var element = piece.Element;
        var settle = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase() };
        var shrink = new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase() };
        var card = _card;
        _card = null;
        settle.Completed += (_, _) =>
        {
            if (card != null) _root.Children.Remove(card);
            if (_dragging == piece) return; // picked up again meanwhile
            element.RenderTransform = _ownTransform;
            element.RenderTransformOrigin = _ownOrigin;
            element.Effect = _ownEffect;
            Panel.SetZIndex(element, _ownZ);
            piece.Grip.RenderTransform = Transform.Identity;
        };
        shift.BeginAnimation(TranslateTransform.YProperty, settle);
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        Refresh(piece);
        PlaceMapKeys();
        WidgetPlacement.KeepOnScreen(_window);
    }

    /// <summary>The world map's key sits beside the map: it follows it to its new place.</summary>
    private void PlaceMapKeys()
    {
        foreach (var key in Application.Current.Windows.OfType<RadioMapKeyWindow>())
            if (key.Radio == _window && key.IsVisible) key.Place();
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
