using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InternetRadio.Models;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class MusicView : UserControl
{
    public MusicView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MusicPageViewModel old) old.PropertyChanged -= OnVmChanged;
            if (e.NewValue is MusicPageViewModel vm) vm.PropertyChanged += OnVmChanged;
            UpdateNoMatch();
        };
    }

    private MusicPageViewModel? Vm => DataContext as MusicPageViewModel;

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MusicPageViewModel.ItemCount) or nameof(MusicPageViewModel.IsEmpty)) UpdateNoMatch();
    }

    private void UpdateNoMatch() =>
        NoMatch.Visibility = Vm is { IsEmpty: false, ItemCount: 0 } ? Visibility.Visible : Visibility.Collapsed;

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm != null) Vm.SelectedTracks = Grid.SelectedItems.OfType<MusicTrack>().ToList();
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Controls.StarRating) return; // rating the song, not opening it
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Grid, source) is DataGridRow row &&
            row.Item is MusicTrack track)
        {
            Vm?.PlayCommand.Execute(track);
        }
    }

    private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm == null) return;
        switch (e.Key)
        {
            case Key.Enter when Grid.SelectedItem is MusicTrack t:
                Vm.PlayCommand.Execute(t);
                e.Handled = true;
                break;
            case Key.Delete:
                Vm.RemoveCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    // ---- drop folders or songs from File Explorer to add them

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Page_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) Vm?.AddDropped(paths);
        e.Handled = true;
    }
}
