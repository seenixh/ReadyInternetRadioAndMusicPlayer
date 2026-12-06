using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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

    private ListBox? _tabStrip;
    private PageTab? _dragTab;
    private Point _tabPress;
    private bool _tabMoved;

    private void Tabs_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        EndTabDrag();
        if (sender is not ListBox strip || e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(strip, source) is not ListBoxItem { DataContext: PageTab tab }) return;
        _tabStrip = strip;
        _dragTab = tab;
        _tabPress = e.GetPosition(strip);
    }

    /// <summary>Once the mouse has moved a little, the tab follows it: it swaps places with each tab it passes the middle of.</summary>
    private void Tabs_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTab == null || _tabStrip == null || !ReferenceEquals(sender, _tabStrip) || _tabStrip.DataContext is not TabGroup group) return;
        var pos = e.GetPosition(_tabStrip);
        if (!_tabMoved)
        {
            if (Math.Abs(pos.X - _tabPress.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            _tabMoved = true;
            if (Mouse.Captured == null) _tabStrip.CaptureMouse();
            _tabStrip.Cursor = Cursors.SizeWE;
        }
        // Don't let the list select whatever tab is under the mouse
        e.Handled = true;

        int from = group.Tabs.IndexOf(_dragTab), to = from;
        if (from < 0) return;
        for (int i = from + 1; i < group.Tabs.Count; i++)
            if (MiddleOf(_tabStrip, i) is { } middle && pos.X > middle) to = i;
        if (to == from)
            for (int i = from - 1; i >= 0; i--)
                if (MiddleOf(_tabStrip, i) is { } middle && pos.X < middle) to = i;
        if (to != from) group.Tabs.Move(from, to);
    }

    private static double? MiddleOf(ListBox strip, int index)
    {
        if (strip.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement item || !item.IsVisible) return null;
        var box = item.TransformToAncestor(strip).TransformBounds(new Rect(item.RenderSize));
        return box.Left + box.Width / 2;
    }

    private void Tabs_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => EndTabDrag();

    private void Tabs_LostMouseCapture(object sender, MouseEventArgs e) => EndTabDrag();

    private void EndTabDrag()
    {
        var strip = _tabStrip;
        bool moved = _tabMoved;
        _tabStrip = null;
        _dragTab = null;
        _tabMoved = false;
        if (strip == null || !moved) return;
        strip.ClearValue(CursorProperty);
        if (strip.IsMouseCaptured) strip.ReleaseMouseCapture();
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
            library.AddToList(list, stations);
        }
        else if (e.Data.GetData(DirectoryDragFormat) is IList<RbStation> results)
        {
            library.AddStations(results.Select(r => r.ToStation()), list);
            _vm.DiscoverPage.RefreshLibraryMarks();
        }
        e.Handled = true;
    }
}
