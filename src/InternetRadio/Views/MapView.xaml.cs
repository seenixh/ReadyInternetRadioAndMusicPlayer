using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class MapView : UserControl
{
    private MapPageViewModel? _vm;

    public MapView()
    {
        InitializeComponent();
        MapActions.Attach(Map, () => _vm?.Stations);
        DataContextChanged += (_, _) => Attach(DataContext as MapPageViewModel);
        Unloaded += (_, _) => Attach(null);
        Loaded += (_, _) => Attach(DataContext as MapPageViewModel);
    }

    private void Attach(MapPageViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm != null) _vm.FrameRequested -= Vm_FrameRequested;
        _vm = vm;
        if (_vm != null) _vm.FrameRequested += Vm_FrameRequested;
    }

    private void Vm_FrameRequested(object? sender, IReadOnlyList<MapStation> stations) => Map.Show(stations);

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Map.ZoomBy(1.8);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Map.ZoomBy(1 / 1.8);
    private void Fit_Click(object sender, RoutedEventArgs e) => Map.FitWorld();

    private void FilterBox_KeyDown(object sender, KeyEventArgs e)
    {
        // Enter frames what matches straight away; Escape clears the search
        if (e.Key == Key.Escape) _vm?.ClearFilterCommand.Execute(null);
        else if (e.Key == Key.Enter && _vm?.Stations is { Count: > 0 } found && !string.IsNullOrWhiteSpace(_vm.Filter)) Map.Show(found);
    }
}
