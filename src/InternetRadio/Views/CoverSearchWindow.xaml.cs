using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InternetRadio.Infrastructure;
using InternetRadio.Services;

namespace InternetRadio.Views;

/// <summary>
/// "Find the cover by name": the user types the band and the song (it starts with what the station sent), searches
/// iTunes and Deezer, and picks a cover. Only the names typed are sent.
/// </summary>
public partial class CoverSearchWindow : Window
{
    private readonly AlbumArtService _art;
    private readonly CoverSearch _search;
    private readonly ObservableCollection<ChoiceItem> _items = new();
    private CancellationTokenSource? _cts;
    private bool _using, _closed;

    private CoverSearchWindow(AlbumArtService art, CoverSearch search)
    {
        InitializeComponent();
        _art = art;
        _search = search;
        Results.ItemsSource = _items;
        ArtistBox.Text = search.Artist;
        TitleBox.Text = search.Title;
        HintText.Text = search.IsRemembered
            ? "The cover you pick is remembered for the next time this song plays."
            : search.Text.Length == 0
                ? "This station doesn't say what's playing, so the cover you pick shows until the song ends."
                : "The radio can't tell the song from what this station sends, so the cover you pick shows until the song ends.";
        Loaded += (_, _) =>
        {
            KeepOnScreen();
            var box = search.Artist.Length == 0 ? ArtistBox : search.Title.Length == 0 ? TitleBox : ArtistBox;
            box.Focus();
            box.SelectAll();
            if (search.Artist.Length > 0 || search.Title.Length > 0) _ = SearchAsync();
            else MessageText.Text = "Covers to pick from will show here.";
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _cts?.Cancel();
        };
    }

    /// <summary>Opens the search for what's playing now, over the given window. Does nothing when it can't search.</summary>
    public static void Open(Window? owner)
    {
        var art = App.Instance.AlbumArt;
        if (art.BeginSearch() is not { } search) return;
        var window = new CoverSearchWindow(art, search);
        if (owner is { IsVisible: true }) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.ShowDialog();
    }

    /// <summary>Centered over a small radio near the screen's edge, the window could hang off it; pull it back.</summary>
    private void KeepOnScreen()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var work = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var toDips = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = toDips.Transform(new Point(work.Left, work.Top));
        var bottomRight = toDips.Transform(new Point(work.Right, work.Bottom));
        Left = Math.Max(topLeft.X, Math.Min(Left, bottomRight.X - ActualWidth));
        Top = Math.Max(topLeft.Y, Math.Min(Top, bottomRight.Y - ActualHeight));
    }

    private async Task SearchAsync()
    {
        var artist = ArtistBox.Text.Trim();
        var title = TitleBox.Text.Trim();
        if (artist.Length == 0 && title.Length == 0)
        {
            MessageText.Text = "Type the band's name, the song's title, or both.";
            ArtistBox.Focus();
            return;
        }
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _items.Clear();
        UseButton.IsEnabled = false;
        StatusText.Text = "";
        MessageText.Text = "Searching…";

        List<CoverChoice> found;
        try { found = await _art.SearchByNameAsync(artist, title, cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
        catch (Exception)
        {
            if (ReferenceEquals(_cts, cts))
                MessageText.Text = "Couldn't reach iTunes or Deezer. Check your internet connection and try again.";
            return;
        }
        if (cts.IsCancellationRequested) return;
        if (found.Count == 0)
        {
            MessageText.Text = artist.Length > 0 && title.Length > 0
                ? "No covers found. Check the spelling, or try just the band's name."
                : "No covers found. Check the spelling.";
            return;
        }
        MessageText.Text = "";
        StatusText.Text = found.Count == 1 ? "1 cover found" : $"{found.Count} covers found";
        foreach (var choice in found)
        {
            var item = new ChoiceItem(choice);
            _items.Add(item);
            _ = LoadThumbAsync(item, cts.Token);
        }
    }

    private async Task LoadThumbAsync(ChoiceItem item, CancellationToken ct)
    {
        try { item.Thumb = await _art.LoadThumbAsync(item.Choice.ThumbUrl, ct); }
        catch (OperationCanceledException) { }
    }

    private async Task UseAsync()
    {
        if (_using || Results.SelectedItem is not ChoiceItem item) return;
        _using = true;
        UseButton.IsEnabled = false;
        StatusText.Text = "Loading the cover…";
        bool ok = await _art.UseChoiceAsync(_search, item.Choice, ArtistBox.Text, TitleBox.Text);
        _using = false;
        if (_closed) return;
        if (ok)
        {
            DialogResult = true;
            return;
        }
        StatusText.Text = "That cover wouldn't load. Try another one.";
        UseButton.IsEnabled = Results.SelectedItem != null;
    }

    private void Search_Click(object sender, RoutedEventArgs e) => _ = SearchAsync();

    private void Use_Click(object sender, RoutedEventArgs e) => _ = UseAsync();

    private void Box_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _ = SearchAsync();
    }

    private void Results_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _ = UseAsync();
    }

    private void Results_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(Results, source) is ListBoxItem)
            _ = UseAsync();
    }

    private void Results_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UseButton.IsEnabled = !_using && Results.SelectedItem != null;

    /// <summary>One cover to pick: its album, artist and year, and a small picture that loads in the background.</summary>
    public sealed class ChoiceItem : ObservableObject
    {
        private ImageSource? _thumb;

        public ChoiceItem(CoverChoice choice) => Choice = choice;

        public CoverChoice Choice { get; }
        public ImageSource? Thumb { get => _thumb; set => Set(ref _thumb, value); }
        public string Heading => Choice.Album ?? Choice.Title;
        public string Detail => Choice.Year != null ? $"{Choice.Artist} · {Choice.Year}" : Choice.Artist;

        public string Tip => $"{Choice.Title} — {Choice.Artist}"
            + (Choice.Album != null ? $"\n{Choice.Album}" + (Choice.Year != null ? $" ({Choice.Year})" : "") : "");
    }
}
