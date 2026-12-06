using System.Windows.Controls;
using System.Windows.Input;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class LocalStationsView : UserControl
{
    public LocalStationsView()
    {
        InitializeComponent();
    }

    private LocalStationsPageViewModel? Vm => DataContext as LocalStationsPageViewModel;

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Controls.StarRating) return; // rating the station, not playing it
        if (e.OriginalSource is System.Windows.DependencyObject d && ItemsControl.ContainerFromElement(Grid, d) is DataGridRow)
            Vm?.PlayCommand.Execute(null);
    }

    private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Vm?.PlayCommand.Execute(null);
        e.Handled = true;
    }
}
