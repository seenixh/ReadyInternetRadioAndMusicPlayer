using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class DiscoverView : UserControl
{
    private Point? _dragStart;

    public DiscoverView()
    {
        InitializeComponent();
    }

    private DiscoverPageViewModel? Vm => DataContext as DiscoverPageViewModel;

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Vm?.SearchCommand.Execute(null);
    }

    /// <summary>The chip row only scrolls sideways, so let the mouse wheel do that.</summary>
    private void Chips_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.ScrollableWidth <= 0) return;
        sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm != null) Vm.SelectedResults = Grid.SelectedItems.OfType<RbStation>().ToList();
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Grid, source) is DataGridRow row &&
            row.Item is RbStation station)
        {
            Vm?.PreviewCommand.Execute(station);
        }
    }

    private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Grid.SelectedItem is RbStation s)
        {
            Vm?.PreviewCommand.Execute(s);
            e.Handled = true;
        }
    }

    private void Grid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        _dragStart = source != null && ItemsControl.ContainerFromElement(Grid, source) is DataGridRow &&
                     !IsInside<ButtonBase>(source) && !IsInside<ScrollBar>(source)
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
        var items = Grid.SelectedItems.OfType<RbStation>().ToList();
        if (items.Count == 0) return;
        DragDrop.DoDragDrop(Grid, new DataObject(MainWindow.DirectoryDragFormat, items), DragDropEffects.Copy);
    }

    private static bool IsInside<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T) return true;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void AddToListButton_Click(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var menu = new ContextMenu();
        menu.Items.Add(WidgetMenu.Heading("Add to list"));
        foreach (var list in Vm.Lists)
            menu.Items.Add(new MenuItem { Header = list.Name, Icon = "\uE8FD", Command = Vm.AddToListCommand, CommandParameter = list });
        if (Vm.Lists.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Make a list first with + under MY LISTS", IsEnabled = false });
        menu.PlacementTarget = AddToListButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
