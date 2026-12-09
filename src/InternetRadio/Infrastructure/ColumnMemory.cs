using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using InternetRadio.Models;

namespace InternetRadio.Infrastructure;

/// <summary>
/// Remembers how each page's list is shown: the column it's sorted by, the order of its columns and the ones hidden. Set
/// <c>Key</c> on a DataGrid to the page's name.
/// <para>A click on a column header sorts by that column: ascending, then descending, then back to the page's own order;
/// Shift+click adds a column to the sort. Columns are dragged by their header to move them. Right-click a header for the
/// Columns menu: tick the columns to show, or Show all columns.</para>
/// <para>All of it is saved in the settings and put back whenever the page shows again, after a restart too. It changes
/// only when the user clicks or drags a header, or uses the Columns menu.</para>
/// </summary>
public static class ColumnMemory
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(ColumnMemory), new PropertyMetadata(null, OnKeyChanged));

    public static string? GetKey(DependencyObject element) => (string?)element.GetValue(KeyProperty);
    public static void SetKey(DependencyObject element, string? value) => element.SetValue(KeyProperty, value);

    /// <summary>
    /// The name the column order is kept under, when pages share one (the library's pages all have the same columns).
    /// Unset: the page's own <c>Key</c>.
    /// </summary>
    public static readonly DependencyProperty LayoutKeyProperty = DependencyProperty.RegisterAttached(
        "LayoutKey", typeof(string), typeof(ColumnMemory), new PropertyMetadata(null, OnInputChanged));

    public static string? GetLayoutKey(DependencyObject element) => (string?)element.GetValue(LayoutKeyProperty);
    public static void SetLayoutKey(DependencyObject element, string? value) => element.SetValue(LayoutKeyProperty, value);

    /// <summary>
    /// What rows that sort alike by the chosen column fall back on, newest or most first: the page's own order (last
    /// played on Recently played), so they keep it within each group.
    /// </summary>
    public static readonly DependencyProperty TieBreakProperty = DependencyProperty.RegisterAttached(
        "TieBreak", typeof(string), typeof(ColumnMemory), new PropertyMetadata(null, OnInputChanged));

    public static string? GetTieBreak(DependencyObject element) => (string?)element.GetValue(TieBreakProperty);
    public static void SetTieBreak(DependencyObject element, string? value) => element.SetValue(TieBreakProperty, value);

    /// <summary>The page's own order, which its list goes back to when the sort is taken off (null: as the items are kept).</summary>
    public static readonly DependencyProperty PageOrderProperty = DependencyProperty.RegisterAttached(
        "PageOrder", typeof(IComparer), typeof(ColumnMemory), new PropertyMetadata(null));

    public static IComparer? GetPageOrder(DependencyObject element) => (IComparer?)element.GetValue(PageOrderProperty);
    public static void SetPageOrder(DependencyObject element, IComparer? value) => element.SetValue(PageOrderProperty, value);

    /// <summary>
    /// A column's name in the Columns menu, for one whose header is a symbol or nothing (the logos, ★). A column with
    /// neither a text header nor this name can't be hidden, and isn't in the menu.
    /// </summary>
    public static readonly DependencyProperty NameProperty = DependencyProperty.RegisterAttached(
        "Name", typeof(string), typeof(ColumnMemory), new PropertyMetadata(null));

    public static string? GetName(DependencyObject element) => (string?)element.GetValue(NameProperty);
    public static void SetName(DependencyObject element, string? value) => element.SetValue(NameProperty, value);

    /// <summary>
    /// Whether the page has the column at all (default true): a page can leave one out, as only some of the library's
    /// pages have Library. Set this rather than the column's Visibility, which follows it and the user's choice.
    /// </summary>
    public static readonly DependencyProperty OfferedProperty = DependencyProperty.RegisterAttached(
        "Offered", typeof(bool), typeof(ColumnMemory), new PropertyMetadata(true, OnOfferedChanged));

    public static bool GetOffered(DependencyObject element) => (bool)element.GetValue(OfferedProperty);
    public static void SetOffered(DependencyObject element, bool value) => element.SetValue(OfferedProperty, value);

    /// <summary>The grid each column is in, once its page has been put back: a column doesn't say.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGridColumn, DataGrid> Owners = new();

    // Bound to the grid's own ItemsSource, so a new list (the grid clears the sort when it gets one) gets the page's sort back
    private static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(object), typeof(ColumnMemory), new PropertyMetadata(null, OnInputChanged));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(GridState), typeof(ColumnMemory), new PropertyMetadata(null));

    private sealed class GridState
    {
        public bool Pending;
        /// <summary>The grid's page went away: its DataContext moved on to the next page, which has a grid of its own.</summary>
        public bool Gone;
    }

    private static AppSettings Settings => App.Instance.Settings.Current;

    private static string? OrderKey(DataGrid grid) => GetLayoutKey(grid) is { Length: > 0 } layout ? layout : GetKey(grid);

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        if (grid.GetValue(StateProperty) == null)
        {
            grid.SetValue(StateProperty, new GridState());
            grid.Sorting += OnSorting;
            grid.ColumnReordered += OnColumnReordered;
            grid.DataContextChanged += OnDataContextChanged;
            grid.AddHandler(FrameworkElement.ContextMenuOpeningEvent, new ContextMenuEventHandler(OnHeaderMenu));
            BindingOperations.SetBinding(grid, SourceProperty,
                new Binding(nameof(ItemsControl.ItemsSource)) { RelativeSource = RelativeSource.Self });
        }
        Schedule(grid);
    }

    private static void OnInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DataGrid grid) Schedule(grid);
    }

    private static void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue != null && e.NewValue != null && sender is DataGrid grid && grid.GetValue(StateProperty) is GridState state)
            state.Gone = true;
    }

    /// <summary>Puts it all back once the page has settled (its key, list and tie-break can change one after another), before it's drawn.</summary>
    private static void Schedule(DataGrid grid)
    {
        if (grid.GetValue(StateProperty) is not GridState { Pending: false } state) return;
        state.Pending = true;
        grid.Dispatcher.InvokeAsync(() =>
        {
            state.Pending = false;
            if (state.Gone) return;
            RestoreOrder(grid);
            RestoreHidden(grid);
            RestoreSort(grid);
        }, DispatcherPriority.DataBind);
    }

    // ------------------------------------------------------------------ column order

    /// <summary>A column's name in the saved order: its header, else what it sorts on, else its place in the page's own order.</summary>
    private static string ColumnId(DataGrid grid, DataGridColumn column) =>
        column.Header is string { Length: > 0 } header ? header
        : !string.IsNullOrEmpty(column.SortMemberPath) ? column.SortMemberPath
        : "#" + grid.Columns.IndexOf(column);

    private static void RestoreOrder(DataGrid grid)
    {
        var columns = grid.Columns.ToList(); // the page's own order: moving a column changes only its DisplayIndex
        var order = new List<DataGridColumn>();
        if (OrderKey(grid) is { Length: > 0 } key && Settings.ColumnOrders.TryGetValue(key, out var ids))
        {
            foreach (string id in ids)
                if (columns.FirstOrDefault(c => ColumnId(grid, c) == id) is { } column && !order.Contains(column))
                    order.Add(column);
        }
        // Columns the saved order doesn't name (added since) keep their own place
        for (int i = 0; i < columns.Count; i++)
            if (!order.Contains(columns[i])) order.Insert(Math.Min(i, order.Count), columns[i]);
        // Placing them left to right: each one set moves the ones after it along
        for (int i = 0; i < order.Count; i++)
            if (order[i].DisplayIndex != i) order[i].DisplayIndex = i;
    }

    private static void OnColumnReordered(object? sender, DataGridColumnEventArgs e)
    {
        if (sender is not DataGrid grid || OrderKey(grid) is not { Length: > 0 } key) return;
        var shown = grid.Columns.OrderBy(c => c.DisplayIndex).ToList();
        if (shown.SequenceEqual(grid.Columns)) Settings.ColumnOrders.Remove(key); // back in the page's own order
        else Settings.ColumnOrders[key] = shown.Select(c => ColumnId(grid, c)).ToList();
        App.Instance.Settings.Save();
    }

    // ------------------------------------------------------------------ hidden columns

    /// <summary>The column's name in the Columns menu (null: it's always shown, and not in the menu).</summary>
    private static string? MenuName(DataGridColumn column) =>
        GetName(column) is { Length: > 0 } name ? name : column.Header is string { Length: > 0 } header ? header : null;

    private static List<string>? HiddenIds(DataGrid grid) =>
        OrderKey(grid) is { Length: > 0 } key && Settings.HiddenColumns.TryGetValue(key, out var ids) ? ids : null;

    /// <summary>Shows each column the page has, unless the user hid it; never hides them all.</summary>
    private static void RestoreHidden(DataGrid grid)
    {
        var hidden = HiddenIds(grid);
        bool Hidden(DataGridColumn c) => hidden != null && MenuName(c) != null && hidden.Contains(ColumnId(grid, c));
        // A saved choice that would leave nothing to see (the page's columns changed since) is set aside
        bool anyLeft = grid.Columns.Any(c => GetOffered(c) && MenuName(c) != null && !Hidden(c));
        foreach (var column in grid.Columns)
        {
            Owners.AddOrUpdate(column, grid);
            var shown = GetOffered(column) && (!anyLeft || !Hidden(column)) ? Visibility.Visible : Visibility.Collapsed;
            if (column.Visibility != shown) column.Visibility = shown;
        }
    }

    private static void OnOfferedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGridColumn column) return;
        if (Owners.TryGetValue(column, out var grid)) RestoreHidden(grid);
        // Not put back yet: the column follows the page's choice alone until it is
        else column.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void SetHidden(DataGrid grid, DataGridColumn column, bool hide)
    {
        if (OrderKey(grid) is not { Length: > 0 } key) return;
        var ids = HiddenIds(grid) ?? new List<string>();
        string id = ColumnId(grid, column);
        ids.Remove(id);
        if (hide) ids.Add(id);
        if (ids.Count == 0) Settings.HiddenColumns.Remove(key);
        else Settings.HiddenColumns[key] = ids;
        App.Instance.Settings.Save();
        RestoreHidden(grid);
    }

    /// <summary>Right-click a column header: the Columns menu, in place of the menu for the rows.</summary>
    private static void OnHeaderMenu(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGrid grid || OrderKey(grid) is not { Length: > 0 } || e.OriginalSource is not DependencyObject source) return;
        for (var at = source; at != null && at != grid; at = at is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            if (at is not DataGridColumnHeader header) continue;
            e.Handled = true;
            ShowColumnsMenu(grid, header);
            return;
        }
    }

    /// <summary>
    /// A tick for each column the page has, in the order they're shown: untick one to hide it, tick it to bring it back.
    /// It stays open while you tick, so several can change at once. The last column showing can't be hidden.
    /// </summary>
    private static void ShowColumnsMenu(DataGrid grid, DataGridColumnHeader header)
    {
        var columns = grid.Columns.Where(c => GetOffered(c) && MenuName(c) != null).OrderBy(c => c.DisplayIndex).ToList();
        if (columns.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = header, Placement = PlacementMode.MousePoint };
        if (grid.TryFindResource("MenuHeading") is Style heading)
            menu.Items.Add(new MenuItem { Header = "Columns to show", Style = heading });
        var ticks = new List<(MenuItem Item, DataGridColumn Column)>();
        var showAll = new MenuItem { Header = "Show all columns" };
        void Refresh()
        {
            int showing = ticks.Count(t => t.Column.Visibility == Visibility.Visible);
            foreach (var (item, column) in ticks)
            {
                item.IsChecked = column.Visibility == Visibility.Visible;
                item.IsEnabled = !(item.IsChecked && showing == 1);
            }
            showAll.IsEnabled = showing < ticks.Count;
        }
        foreach (var column in columns)
        {
            var item = new MenuItem { Header = MenuName(column), IsCheckable = true, StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                SetHidden(grid, column, !item.IsChecked);
                Refresh();
            };
            ticks.Add((item, column));
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        showAll.Click += (_, _) =>
        {
            if (OrderKey(grid) is { Length: > 0 } key && Settings.HiddenColumns.Remove(key)) App.Instance.Settings.Save();
            RestoreHidden(grid);
        };
        menu.Items.Add(showAll);
        Refresh();
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------------ sort

    private static void RestoreSort(DataGrid grid)
    {
        if (GetKey(grid) is not { Length: > 0 } key || grid.ItemsSource == null) return;
        var steps = new List<SortDescription>();
        if (Settings.ColumnSorts.TryGetValue(key, out var saved))
        {
            foreach (var step in saved)
                if (FindColumn(grid, step.Path) != null)
                    steps.Add(new SortDescription(step.Path, step.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending));
            if (steps.Count != saved.Count) steps.Clear(); // a column that's no longer there: the page's own order
        }
        ApplySort(grid, steps);
    }

    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        var grid = (DataGrid)sender;
        string path = e.Column.SortMemberPath;
        if (e.Handled || string.IsNullOrEmpty(path) || GetKey(grid) is not { Length: > 0 } key || grid.ItemsSource == null) return;
        e.Handled = true;

        // The columns sorted on now, first first (not the page's own tie-break, which shows no arrow)
        var steps = grid.Items.SortDescriptions.Where(s => FindColumn(grid, s.PropertyName)?.SortDirection != null).ToList();
        ListSortDirection? next = e.Column.SortDirection switch
        {
            null => ListSortDirection.Ascending,
            ListSortDirection.Ascending => ListSortDirection.Descending,
            _ => null,
        };
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            // Shift+click adds the column to the sort, turns it around, or takes it off
            int at = steps.FindIndex(s => s.PropertyName == path);
            if (at < 0) steps.Add(new SortDescription(path, next ?? ListSortDirection.Ascending));
            else if (next is { } turned) steps[at] = new SortDescription(path, turned);
            else steps.RemoveAt(at);
        }
        else
        {
            steps.Clear();
            if (next is { } direction) steps.Add(new SortDescription(path, direction));
        }

        ApplySort(grid, steps);
        if (steps.Count == 0) Settings.ColumnSorts.Remove(key);
        else Settings.ColumnSorts[key] = steps.Select(s => new ColumnSort { Path = s.PropertyName, Descending = s.Direction == ListSortDirection.Descending }).ToList();
        App.Instance.Settings.Save();
    }

    /// <summary>Sorts the grid's list by these columns (none: the page's own order) and shows their arrows.</summary>
    private static void ApplySort(DataGrid grid, List<SortDescription> steps)
    {
        var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
        if (view == null || !view.CanSort) return;

        var wanted = new List<SortDescription>(steps);
        if (steps.Count > 0 && GetTieBreak(grid) is { Length: > 0 } tie && steps.TrueForAll(s => s.PropertyName != tie))
            wanted.Add(new SortDescription(tie, ListSortDirection.Descending));

        var sorts = grid.Items.SortDescriptions;
        if (!sorts.SequenceEqual(wanted))
        {
            using (view.DeferRefresh())
            {
                sorts.Clear();
                foreach (var s in wanted) sorts.Add(s);
                // A column sort replaces the page's own order; taking it off brings that back
                if (wanted.Count == 0 && view is ListCollectionView list) list.CustomSort = GetPageOrder(grid);
            }
        }

        foreach (var column in grid.Columns)
        {
            int at = string.IsNullOrEmpty(column.SortMemberPath) ? -1 : steps.FindIndex(s => s.PropertyName == column.SortMemberPath);
            column.SortDirection = at < 0 ? null : steps[at].Direction;
        }
    }

    private static DataGridColumn? FindColumn(DataGrid grid, string path) =>
        grid.Columns.FirstOrDefault(c => c.CanUserSort && c.SortMemberPath == path);
}
