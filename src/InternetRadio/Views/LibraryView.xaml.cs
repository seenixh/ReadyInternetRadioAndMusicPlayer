using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class LibraryView : UserControl
{
    private Point? _dragStart;

    public LibraryView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is LibraryPageViewModel old) old.PropertyChanged -= OnVmChanged;
            if (e.NewValue is LibraryPageViewModel vm) vm.PropertyChanged += OnVmChanged;
            ShowLibraryColumn();
        };
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryPageViewModel.ShowsLibrary)) ShowLibraryColumn();
    }

    /// <summary>The Library column shows on Recently played and Most played, the pages with stations that aren't in the library.</summary>
    private void ShowLibraryColumn() => ColumnMemory.SetOffered(LibraryColumn, Vm?.ShowsLibrary == true);

    private LibraryPageViewModel? Vm => DataContext as LibraryPageViewModel;

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm != null) Vm.SelectedStations = Grid.SelectedItems.OfType<Station>().ToList();
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Controls.StarRating) return; // rating the station, not playing it
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Grid, source) is DataGridRow row &&
            row.Item is Station station)
        {
            Vm?.PlayCommand.Execute(station);
        }
    }

    private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm == null) return;
        switch (e.Key)
        {
            case Key.Enter when Grid.SelectedItem is Station s:
                Vm.PlayCommand.Execute(s);
                e.Handled = true;
                break;
            case Key.Delete:
                // On Recently played, a station that isn't in the library is taken off the list instead
                if (Vm.DeleteCommand.CanExecute(null)) Vm.DeleteCommand.Execute(null);
                else if (Vm.ForgetPlaysCommand.CanExecute(null)) Vm.ForgetPlaysCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    // ---- drag stations onto a list in the sidebar

    private void Grid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        _dragStart = IsInsideRow(source) && !IsInside<ButtonBase>(source) && !IsInside<ScrollBar>(source)
            ? e.GetPosition(Grid)
            : null;
    }

    private void Grid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart == null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(Grid) - _dragStart.Value;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null;
        var stations = Grid.SelectedItems.OfType<Station>().ToList();
        if (stations.Count == 0) return;
        var data = new DataObject(MainWindow.StationsDragFormat, stations);
        DragDrop.DoDragDrop(Grid, data, DragDropEffects.Copy);
    }

    private bool IsInsideRow(DependencyObject? source) =>
        source != null && ItemsControl.ContainerFromElement(Grid, source) is DataGridRow;

    private static bool IsInside<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    // ---- toolbar drop-downs

    private void AddToListButton_Click(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var menu = new ContextMenu();
        if (Vm.Lists.Count > 0) menu.Items.Add(WidgetMenu.Heading("Add to list"));
        foreach (var list in Vm.Lists)
            menu.Items.Add(new MenuItem { Header = list.Name, Icon = "\uE8FD", Command = Vm.AddToListCommand, CommandParameter = list });
        WidgetMenu.Section(menu);
        menu.Items.Add(new MenuItem { Header = "New list…", Icon = "\uE710", Command = Vm.AddToNewListCommand });
        menu.PlacementTarget = AddToListButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = MoreButton.ContextMenu;
        if (menu == null) return;
        menu.DataContext = DataContext;
        menu.PlacementTarget = MoreButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
