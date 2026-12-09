using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>
/// The random key's right-click window: whether it picks from your stations or every station in the world, and the
/// countries of those stations, to tick the ones it picks from, with "Every country" ticked while none is. A box finds
/// a country among many. Each choice takes effect at once, and the window stays open for more.
/// </summary>
public partial class RandomPicker : UserControl
{
    private readonly WidgetViewModel _vm;
    private List<RandomCountry> _countries = new();
    private bool _loadingWorld;

    public RandomPicker(WidgetViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        AutomationProperties.SetName(this, "Random station: choose what it picks from");
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            CloseRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        };
        LoadCountries();
        if (_vm.RandomFromWorld && !_vm.WorldLoaded) _ = LoadWorldAsync();
    }

    public event EventHandler? CloseRequested;
    public event EventHandler? PlayRequested;

    /// <summary>The countries of the stations it picks from now (yours, or the world's).</summary>
    private void LoadCountries()
    {
        _countries = _loadingWorld ? new List<RandomCountry>() : _vm.RandomCountryChoices();
        ShowCountries();
        Refresh();
    }

    /// <summary>The countries whose name has what's typed in the find box (all of them, with nothing typed).</summary>
    private void ShowCountries()
    {
        string find = Find.Text.Trim();
        FindHint.Visibility = find.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var shown = find.Length == 0
            ? _countries
            : _countries.Where(c => c.Name.Contains(find, StringComparison.CurrentCultureIgnoreCase) || c.Code.Equals(find, StringComparison.OrdinalIgnoreCase)).ToList();
        Countries.ItemsSource = shown;
        string? none = _loadingWorld ? "Getting the world's stations…"
            : _countries.Count == 0 ? (_vm.RandomFromWorld
                ? "The world's stations aren't here yet."
                : "None of your stations say what country they're from, so it picks from all of them.")
            : shown.Count == 0 ? $"No country has “{find}” in its name."
            : null;
        NoCountries.Text = none ?? "";
        NoCountries.Visibility = none != null ? Visibility.Visible : Visibility.Collapsed;
        Scroller.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Refresh()
    {
        bool world = _vm.RandomFromWorld;
        MineDot.Visibility = world ? Visibility.Hidden : Visibility.Visible;
        WorldDot.Visibility = world ? Visibility.Visible : Visibility.Hidden;
        MineName.FontWeight = world ? FontWeights.Normal : FontWeights.SemiBold;
        WorldName.FontWeight = world ? FontWeights.SemiBold : FontWeights.Normal;
        var (mine, everywhere) = _vm.RandomSourceSizes;
        MineDetail.Text = mine == 1 ? "1 station" : $"{mine:N0} stations";
        WorldDetail.Text = _loadingWorld ? "Getting them…"
            : everywhere > 0 ? $"{everywhere:N0} stations, the world map's and yours"
            : "The world map's stations and yours";

        bool every = !_countries.Any(c => c.IsChosen) && !_loadingWorld;
        EveryCheck.Visibility = every ? Visibility.Visible : Visibility.Hidden;
        EveryName.FontWeight = every ? FontWeights.SemiBold : FontWeights.Normal;
        PlayLink.IsEnabled = !_loadingWorld;
        if (_loadingWorld)
        {
            Reach.Text = "";
            return;
        }
        var (from, all) = _vm.RandomReach;
        Reach.Text = every ? $"Picks from all {all:N0}" : $"Picks from {from:N0} of {all:N0}";
    }

    /// <summary>The world's stations, the first time they're asked for: the window says so while they come.</summary>
    private async Task LoadWorldAsync()
    {
        _loadingWorld = true;
        LoadCountries();
        await _vm.LoadWorldAsync();
        _loadingWorld = false;
        LoadCountries();
    }

    private void Mine_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.RandomFromWorld) return;
        _vm.RandomFromWorld = false;
        LoadCountries();
    }

    private void World_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.RandomFromWorld) return;
        _vm.RandomFromWorld = true;
        if (!_vm.WorldLoaded) _ = LoadWorldAsync();
        else LoadCountries();
    }

    private void Find_TextChanged(object sender, TextChangedEventArgs e) => ShowCountries();

    private void Country_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RandomCountry country) return;
        country.IsChosen = !country.IsChosen;
        _vm.SetRandomCountry(country.Code, country.IsChosen);
        Refresh();
    }

    private void Every_Click(object sender, RoutedEventArgs e)
    {
        foreach (var c in _countries) c.IsChosen = false;
        _vm.RandomFromEveryCountry();
        Refresh();
    }

    private void Play_Click(object sender, RoutedEventArgs e) => PlayRequested?.Invoke(this, EventArgs.Empty);
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
