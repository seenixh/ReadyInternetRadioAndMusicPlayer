using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class MainWindow : Window
{
    public const string StationsDragFormat = "InternetRadio.Stations";
    public const string DirectoryDragFormat = "InternetRadio.DirectoryStations";

    private static readonly Brush Green = Frozen(Color.FromRgb(0x3F, 0xB9, 0x50));
    private static readonly Brush Amber = Frozen(Color.FromRgb(0xF0, 0xA0, 0x20));
    private static readonly Brush Red = Frozen(Color.FromRgb(0xE5, 0x48, 0x4D));
    private static readonly Brush Gray = Frozen(Color.FromRgb(0x90, 0x90, 0x90));

    private readonly MainViewModel _vm;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        RestoreSavedBounds();
        vm.Player.PropertyChanged += OnPlayerChanged;
        vm.Recorder.PropertyChanged += OnRecorderChanged;
        UpdateStateDot();
        UpdateRecordDot();
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    // ------------------------------------------------------------------ window state

    private void RestoreSavedBounds()
    {
        // First run: a roomy default that still fits small or low-resolution screens.
        var work = SystemParameters.WorkArea;
        Width = Math.Min(Width, work.Width - 40);
        Height = Math.Min(Height, work.Height - 40);

        var s = App.Instance.Settings.Current;
        if (s.MainWidth is > 400 && s.MainHeight is > 300 && s.MainLeft is { } left && s.MainTop is { } top)
        {
            var rect = new Rect(left, top, s.MainWidth.Value, s.MainHeight.Value);
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (screen.IntersectsWith(rect))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
                Width = s.MainWidth.Value;
                Height = s.MainHeight.Value;
            }
        }
        if (s.MainMaximized) WindowState = WindowState.Maximized;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        var s = App.Instance.Settings.Current;
        s.MainMaximized = WindowState == WindowState.Maximized;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty)
        {
            s.MainLeft = bounds.Left;
            s.MainTop = bounds.Top;
            s.MainWidth = bounds.Width;
            s.MainHeight = bounds.Height;
        }
        App.Instance.Settings.Save();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _vm.Player.PropertyChanged -= OnPlayerChanged;
        _vm.Recorder.PropertyChanged -= OnRecorderChanged;
        base.OnClosed(e);
        App.Instance.OnMainWindowClosed();
    }

    // ------------------------------------------------------------------ now playing bar

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerService.State)) UpdateStateDot();
    }

    private void UpdateStateDot()
    {
        StateDot.Fill = _vm.Player.State switch
        {
            PlaybackState.Playing => Green,
            PlaybackState.Connecting or PlaybackState.Buffering => Amber,
            PlaybackState.Error => Red,
            _ => Gray,
        };
    }

    private void OnRecorderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StreamRecorder.IsRecording)) UpdateRecordDot();
    }

    private void UpdateRecordDot()
    {
        bool rec = _vm.Recorder.IsRecording;
        RecDot.Fill = rec ? Red : Brushes.Transparent;
        RecordButton.ToolTip = rec ? "Stop recording (Ctrl+R)" : "Record this station to a file (Ctrl+R)";
    }

    // ------------------------------------------------------------------ seek bar (songs from My music)

    private bool _seeking;

    /// <summary>While the thumb is dragged, the song's progress mustn't pull it back.</summary>
    private void SeekBar_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
    {
        _seeking = true;
        double value = SeekBar.Value;
        System.Windows.Data.BindingOperations.ClearBinding(SeekBar, System.Windows.Controls.Primitives.RangeBase.ValueProperty);
        SeekBar.Value = value;
    }

    private void SeekBar_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _seeking = false;
        _vm.Player.Seek(SeekBar.Value);
        SeekBar.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
            new System.Windows.Data.Binding("Player.Position") { Mode = System.Windows.Data.BindingMode.OneWay });
    }

    /// <summary>
    /// A click on the bar (or a screen reader setting it) jumps there. The song's own progress moves the bar too, but
    /// always to where the song is, so only a change away from that seeks.
    /// </summary>
    private void SeekBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_seeking || !IsLoaded || Math.Abs(e.NewValue - _vm.Player.Position) < 1) return;
        _vm.Player.Seek(e.NewValue);
    }

    private void SleepButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = SleepButton.ContextMenu;
        if (menu == null) return;
        menu.DataContext = DataContext;
        menu.PlacementTarget = SleepButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    /// <summary>The cover's question mark, or "Search by name…" on its menu.</summary>
    private void SearchCover_Click(object sender, RoutedEventArgs e) => CoverSearchWindow.Open(this);

    // ------------------------------------------------------------------ lists sidebar

    private static StationList? ListOf(object sender) => (sender as FrameworkElement)?.DataContext as StationList;

    // ------------------------------------------------------------------ page tabs: click to open, drag to move

    private static readonly Duration TabSlide = new(TimeSpan.FromMilliseconds(170));
    private static readonly IEasingFunction TabEase = FrozenEase();

    private ListBox? _tabStrip;
    private PageTab? _dragTab;
    private ListBoxItem? _dragItem;
    private Point _tabPress;
    private double _tabGrab;
    private bool _tabMoved;

    private static IEasingFunction FrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private void Tabs_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        EndTabDrag();
        if (sender is not ListBox strip || e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(strip, source) is not ListBoxItem { DataContext: PageTab tab }) return;
        _tabStrip = strip;
        _dragTab = tab;
        _tabPress = e.GetPosition(strip);
    }

    /// <summary>
    /// Once the mouse has moved a little, the tab is lifted off the strip and follows the mouse, over the other tabs. When
    /// it's nearer another tab's place than its own, they swap places, and the other tab slides out of its way.
    /// </summary>
    private void Tabs_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTab == null || _tabStrip is not { DataContext: TabGroup group } strip || !ReferenceEquals(sender, strip)) return;
        if (!_tabMoved)
        {
            if (Math.Abs(e.GetPosition(strip).X - _tabPress.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            if (!LiftTab(strip)) return;
        }
        // Don't let the list select whatever tab is under the mouse
        e.Handled = true;
        if (_dragItem is not { } dragged || VisualTreeHelper.GetParent(dragged) is not Panel panel) return;

        var tabs = group.Tabs;
        var items = tabs.Select(t => strip.ItemContainerGenerator.ContainerFromItem(t) as ListBoxItem).ToList();
        if (items.Any(i => i == null)) return;
        var others = items.Where(i => i != dragged).Cast<ListBoxItem>().ToList();

        // Where the tab would sit at each place in the strip, with the other tabs in their order
        double edge = items.Min(i => SlotLeft(i!) - i!.Margin.Left);
        var places = new double[items.Count];
        for (int k = 0; k < places.Length; k++)
        {
            places[k] = edge + dragged.Margin.Left;
            if (k < others.Count) edge += others[k].ActualWidth + others[k].Margin.Left + others[k].Margin.Right;
        }

        // It goes where the mouse takes it, but not past the ends of the strip
        double left = Math.Clamp(e.GetPosition(panel).X - _tabGrab, places[0], places[^1]);
        int from = tabs.IndexOf(_dragTab), to = 0;
        for (int k = 1; k < places.Length; k++)
            if (Math.Abs(places[k] - left) < Math.Abs(places[to] - left)) to = k;

        if (from >= 0 && to != from)
        {
            var before = others.ToDictionary(i => i, SlotLeft);
            // The tabs it passed step over it one at a time, so the dragged tab itself stays put in the strip
            for (int i = from; i < to; i++) tabs.Move(i + 1, i);
            for (int i = from; i > to; i--) tabs.Move(i - 1, i);
            panel.UpdateLayout();
            // ...and they glide from where they were to their new places
            foreach (var item in others)
            {
                double moved = before[item] - SlotLeft(item);
                if (Math.Abs(moved) < 0.5) continue;
                var shift = ShiftOf(item);
                Slide(shift, moved + shift.X, 0);
            }
        }
        ShiftOf(dragged).X = left - SlotLeft(dragged);
    }

    /// <summary>Lifts the tab being dragged off the strip, above the others.</summary>
    private bool LiftTab(ListBox strip)
    {
        if (strip.ItemContainerGenerator.ContainerFromItem(_dragTab) is not ListBoxItem item || VisualTreeHelper.GetParent(item) is not Panel panel)
            return false;
        _tabMoved = true;
        _dragItem = item;
        if (Mouse.Captured == null) strip.CaptureMouse();
        strip.Cursor = Cursors.SizeWE;

        // It may still be gliding back from the last drag: take it from where it is
        var shift = ShiftOf(item);
        double x = shift.X;
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        shift.X = x;
        _tabGrab = strip.TranslatePoint(_tabPress, panel).X - (SlotLeft(item) + x);

        Panel.SetZIndex(item, 1);
        ToolTipService.SetIsEnabled(item, false);
        PageChrome.SetLifted(item, true);
        return true;
    }

    /// <summary>The dropped tab glides into its place and settles back onto the strip.</summary>
    private static void SettleTab(ListBoxItem item)
    {
        item.ClearValue(PageChrome.LiftedProperty);
        item.ClearValue(ToolTipService.IsEnabledProperty);
        var shift = ShiftOf(item);
        Slide(shift, shift.X, 0, () =>
        {
            if (!PageChrome.GetLifted(item)) item.ClearValue(Panel.ZIndexProperty);
        });
    }

    /// <summary>Where the tab's place in the strip starts, wherever it's drawn for now.</summary>
    private static double SlotLeft(UIElement item) => VisualTreeHelper.GetOffset(item).X;

    /// <summary>The shift a tab is drawn with, away from its place in the strip.</summary>
    private static TranslateTransform ShiftOf(UIElement item)
    {
        if (item.RenderTransform is TranslateTransform { IsFrozen: false } shift) return shift;
        shift = new TranslateTransform();
        item.RenderTransform = shift;
        return shift;
    }

    private static void Slide(TranslateTransform shift, double from, double to, Action? done = null)
    {
        var slide = new DoubleAnimation(from, to, TabSlide) { EasingFunction = TabEase };
        if (done != null) slide.Completed += (_, _) => done();
        shift.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void Tabs_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => EndTabDrag();

    private void Tabs_LostMouseCapture(object sender, MouseEventArgs e) => EndTabDrag();

    private void EndTabDrag()
    {
        var strip = _tabStrip;
        var item = _dragItem;
        bool moved = _tabMoved;
        _tabStrip = null;
        _dragTab = null;
        _dragItem = null;
        _tabMoved = false;
        if (strip == null || !moved) return;
        strip.ClearValue(CursorProperty);
        if (strip.IsMouseCaptured) strip.ReleaseMouseCapture();
        if (item != null) SettleTab(item);
        if (strip.DataContext is TabGroup group) _vm.SaveTabOrder(group);
    }

    /// <summary>Ctrl+Shift+Left/Right moves the selected tab.</summary>
    private void Tabs_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right) || Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return;
        if (sender is ListBox { DataContext: TabGroup { SelectedTab: { } tab } }) _vm.MoveTab(tab, e.Key == Key.Left ? -1 : 1);
        e.Handled = true;
    }

    private static PageTab? TabOf(object sender) => (sender as FrameworkElement)?.DataContext as PageTab;

    private void TabMenu_MoveLeft(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { } tab) _vm.MoveTab(tab, -1);
    }

    private void TabMenu_MoveRight(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { } tab) _vm.MoveTab(tab, 1);
    }

    /// <summary>The first tab can't go further left, nor the last further right.</summary>
    private void TabMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu { DataContext: PageTab tab } menu) return;
        var group = new[] { _vm.StationsTabs, _vm.HistoryTabs }.FirstOrDefault(g => g.Tabs.Contains(tab));
        if (group == null || menu.Items.Count < 2) return;
        int index = group.Tabs.IndexOf(tab);
        ((MenuItem)menu.Items[0]).IsEnabled = index > 0;
        ((MenuItem)menu.Items[1]).IsEnabled = index < group.Tabs.Count - 1;
    }

    private void ListMenu_Play(object sender, RoutedEventArgs e)
    {
        if (ListOf(sender) is { } list) _vm.PlayListCommand.Execute(list);
    }

    private void ListMenu_Rename(object sender, RoutedEventArgs e)
    {
        if (ListOf(sender) is { } list) _vm.RenameListCommand.Execute(list);
    }

    private void ListMenu_Delete(object sender, RoutedEventArgs e)
    {
        if (ListOf(sender) is { } list) _vm.DeleteListCommand.Execute(list);
    }

    private static bool HasStations(DragEventArgs e) =>
        e.Data.GetDataPresent(StationsDragFormat) || e.Data.GetDataPresent(DirectoryDragFormat);

    private void ListItem_DragEnter(object sender, DragEventArgs e)
    {
        if (sender is ListBoxItem item && HasStations(e)) item.Tag = "DropTarget";
    }

    private void ListItem_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasStations(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ListItem_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is ListBoxItem item) item.Tag = null;
    }

    private void ListItem_Drop(object sender, DragEventArgs e)
    {
        if (sender is not ListBoxItem item || item.DataContext is not StationList list) return;
        item.Tag = null;
        var library = App.Instance.Library;
        if (e.Data.GetData(StationsDragFormat) is IList<Station> stations)
        {
            // From Recently played, ones not in the library join it first
            library.AddToList(list, library.Adopt(stations));
        }
        else if (e.Data.GetData(DirectoryDragFormat) is IList<RbStation> results)
        {
            library.AddStations(results.Select(r => r.ToStation()), list);
            _vm.DiscoverPage.RefreshLibraryMarks();
        }
        e.Handled = true;
    }
}
