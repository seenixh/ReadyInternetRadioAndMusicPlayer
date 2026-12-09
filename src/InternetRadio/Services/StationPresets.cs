using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// The radio's six preset buttons, like a car radio's: each holds a station (put there by holding the button while it
/// plays, from the button's own list of favorites, or from the Favorites page) and plays it when pressed. A station on
/// a button is a favorite too. Settings keep them as station ids, in button order.
/// </summary>
public sealed class StationPresetsService
{
    /// <summary>All the buttons there can be: two rows of six.</summary>
    public const int Count = 12;
    /// <summary>The buttons in a row.</summary>
    public const int RowSize = 6;

    private readonly SettingsService _settings;
    private readonly LibraryService _library;

    public StationPresetsService(SettingsService settings, LibraryService library)
    {
        _settings = settings;
        _library = library;
        // A station removed from the library leaves its button empty; one renamed shows its new name
        library.StationsChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A button's station changed, or the second row was shown or hidden.</summary>
    public event EventHandler? Changed;

    /// <summary>The second row of buttons (7 to 12) is shown. Hidden, its buttons keep their stations.</summary>
    public bool SecondRow
    {
        get => _settings.Current.SecondPresetRow;
        set
        {
            if (_settings.Current.SecondPresetRow == value) return;
            _settings.Current.SecondPresetRow = value;
            _settings.Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>How many buttons the radio shows: 6, or 12 with the second row.</summary>
    public int ShownCount => SecondRow ? Count : RowSize;

    /// <summary>The station on a button (1 to 6): null when it has none, or its station is no longer in the library.</summary>
    public Station? StationAt(int number)
    {
        var ids = _settings.Current.StationPresets;
        return number >= 1 && number <= Math.Min(Count, ids.Count) ? _library.Get(ids[number - 1]) : null;
    }

    /// <summary>
    /// Puts a station of the library on a button, in place of the one there before, and makes it a favorite; or
    /// empties the button (null).
    /// </summary>
    public void Set(int number, Station? station)
    {
        if (number < 1 || number > Count) return;
        if (station is { IsFavorite: false }) station.IsFavorite = true;
        var ids = _settings.Current.StationPresets;
        while (ids.Count < Count) ids.Add(null);
        if (ids[number - 1] == station?.Id) return;
        ids[number - 1] = station?.Id;
        _settings.Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
