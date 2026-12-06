using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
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
