using System.Windows.Controls;
using System.Windows.Input;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class HistoryView : UserControl
{
    public HistoryView()
    {
        InitializeComponent();
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Controls.StarRating) return; // rating the song, not opening it
        if (DataContext is HistoryPageViewModel vm && vm.Selected != null) vm.SearchWebCommand.Execute("youtube");
    }
}
