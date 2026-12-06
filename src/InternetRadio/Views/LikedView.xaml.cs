using System.Windows.Controls;
using System.Windows.Input;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class LikedView : UserControl
{
    public LikedView()
    {
        InitializeComponent();
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Controls.StarRating) return; // rating the song, not opening it
        if (DataContext is LikedPageViewModel vm && vm.Selected != null) vm.SearchWebCommand.Execute("youtube");
    }

    private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || DataContext is not LikedPageViewModel vm || vm.Selected == null) return;
        vm.RemoveCommand.Execute(null);
        e.Handled = true;
    }
}
