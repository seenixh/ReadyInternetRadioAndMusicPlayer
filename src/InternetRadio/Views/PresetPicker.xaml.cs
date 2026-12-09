using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using InternetRadio.Models;

namespace InternetRadio.Views;

/// <summary>A favorite in a preset button's list: its name, where it's from and what it plays, and the buttons it's on.</summary>
public sealed record PresetPickerRow(Station Station, string Name, string Detail, bool IsOnThisButton);

/// <summary>
/// A preset button's right-click window: the favorites to choose from (the one on the button ticked), a link to the
/// Favorites page, and one to empty the button. <see cref="RadioPresets"/> opens it and acts on what's chosen.
/// </summary>
public partial class PresetPicker : UserControl
{
    public PresetPicker(int number, Station? onIt, IReadOnlyList<PresetPickerRow> favorites, bool secondRow)
    {
        InitializeComponent();
        Heading.Text = $"Preset {number}";
        OnIt.Text = onIt != null ? $"On it now: {onIt.Name}" : "It's empty.";
        string key = number <= Services.StationPresetsService.RowSize ? $"{number}" : $"Shift+{number - Services.StationPresetsService.RowSize}";
        Hint.Text = onIt != null
            ? $"Click the button (or press {key}) to play it. Hold the button to put the station playing on it instead."
            : "Hold the button to put the station playing on it.";
        Favorites.ItemsSource = favorites;
        NoFavorites.Visibility = favorites.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Scroller.Visibility = favorites.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyLink.Visibility = onIt != null ? Visibility.Visible : Visibility.Collapsed;
        SecondRowCheck.Visibility = secondRow ? Visibility.Visible : Visibility.Hidden;
        AutomationProperties.SetName(this, $"Preset {number}: choose one of your favorites");
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            CloseRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        };
    }

    public event EventHandler<Station>? Picked;
    public event EventHandler? EmptyRequested;
    public event EventHandler? FavoritesRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler? SecondRowToggled;

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PresetPickerRow row) Picked?.Invoke(this, row.Station);
    }

    private void Empty_Click(object sender, RoutedEventArgs e) => EmptyRequested?.Invoke(this, EventArgs.Empty);
    private void OpenFavorites_Click(object sender, RoutedEventArgs e) => FavoritesRequested?.Invoke(this, EventArgs.Empty);
    private void SecondRow_Click(object sender, RoutedEventArgs e) => SecondRowToggled?.Invoke(this, EventArgs.Empty);
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
