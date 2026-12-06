using System.Windows;
using InternetRadio.Models;
using InternetRadio.Services;

namespace InternetRadio.Views;

public partial class StationEditorWindow : Window
{
    public StationEditorWindow(Station station, bool isNew)
    {
        InitializeComponent();
        Station = station;
        DataContext = station;
        Title = isNew ? "Add a station" : "Edit station";
        Heading.Text = isNew ? "Add your own station" : "Edit station";
        Loaded += (_, _) => (isNew ? UrlBox : NameBox).Focus();
    }

    public Station Station { get; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var url = Station.StreamUrl.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mms" or "mmsh" or "rtsp" or "rtmp"))
        {
            MessageBox.Show(this, "Please enter a valid stream address starting with http:// or https://.", "Station",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            UrlBox.Focus();
            return;
        }
        if (string.IsNullOrWhiteSpace(Station.Name)) Station.Name = PlaylistIO.NameFromUrl(url);
        DialogResult = true;
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        var url = Station.StreamUrl.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out _)) return;
        var temp = Station.CloneForEdit();
        temp.Id = "test-" + Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(temp.Name)) temp.Name = PlaylistIO.NameFromUrl(url);
        App.Instance.Player.Play(temp);
        TestButton.Content = "Playing…";
    }
}
