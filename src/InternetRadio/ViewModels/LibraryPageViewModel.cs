using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;
using InternetRadio.Views;
using Microsoft.Win32;

namespace InternetRadio.ViewModels;

/// <summary>Library views: all stations, favorites, recent, most played and user lists.</summary>
public sealed class LibraryPageViewModel : ObservableObject
{
    private const string AnyCountry = "All countries";
    private const string AnyGenre = "All genres";

    private readonly App _app;
    private readonly LibraryService _library;
    private readonly PlayerService _player;
    private readonly DispatcherTimer _searchTimer;
    private readonly DispatcherTimer _refreshTimer;
    private ListCollectionView? _view;
    private SectionKind _section = SectionKind.AllStations;
    private StationList? _list;
    private string _searchText = "";
    private string[] _terms = Array.Empty<string>();
    private string _selectedCountry = AnyCountry;
    private string _selectedGenre = AnyGenre;
    private Station? _selectedStation;
    private IList<Station> _selectedStations = Array.Empty<Station>();
    private int _itemCount;
    private bool _suppressFilter;

    public LibraryPageViewModel(App app)
    {
        _app = app;
        _library = app.Library;
        _player = app.Player;
        Health = app.Health;

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            _view?.Refresh();
            UpdateCount();
        };
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            if (_section == SectionKind.List) BuildView(keepSelection: true);
            else
            {
                _view?.Refresh();
                UpdateCount();
            }
        };

        _library.ListsChanged += (_, _) => { if (_section == SectionKind.List) ScheduleRefresh(); };
        _library.FavoriteChanged += (_, _) => { if (_section == SectionKind.Favorites) ScheduleRefresh(); };
        _library.StationsChanged += (_, _) => { if (_section != SectionKind.AllStations) ScheduleRefresh(); else UpdateCount(); };
        _player.StationChanged += (_, _) => { if (_section is SectionKind.Recent or SectionKind.MostPlayed) ScheduleRefresh(); };

        PlayCommand = new RelayCommand(p => Play(p as Station ?? SelectedStation));
        PlayAllCommand = RelayCommand.From(() => PlayFirst(shuffle: false), () => ItemCount > 0);
        ShuffleCommand = RelayCommand.From(() => PlayFirst(shuffle: true), () => ItemCount > 0);
        ToggleFavoriteCommand = new RelayCommand(p => ToggleFavorite(Targets(p)));
        AddToListCommand = new RelayCommand(p => { if (p is StationList l) AddToList(l, Targets(null)); });
        AddToNewListCommand = RelayCommand.From(() => AddToNewList(Targets(null)), () => HasSelection);
        RemoveFromListCommand = RelayCommand.From(RemoveFromList, () => IsListSection && HasSelection);
        DeleteCommand = new RelayCommand(p => Delete(Targets(p)), p => p is Station || HasSelection);
        EditCommand = new RelayCommand(p => Edit(p as Station ?? SelectedStation), p => p is Station || SelectedStation != null);
        AddStationCommand = RelayCommand.From(AddStation);
        ImportCommand = RelayCommand.From(Import);
        ExportCommand = RelayCommand.From(Export, () => ItemCount > 0);
        CheckStatusCommand = new AsyncRelayCommand(_ => CheckStatusAsync(), _ => !Health.IsRunning && ItemCount > 0);
        CancelCheckCommand = RelayCommand.From(() => Health.Cancel());
        RemoveOfflineCommand = RelayCommand.From(RemoveOffline, () => ItemCount > 0);
        CopyUrlCommand = new RelayCommand(p => CopyUrl(p as Station ?? SelectedStation));
        OpenHomepageCommand = new RelayCommand(p => Shell.Open((p as Station ?? SelectedStation)?.Homepage));
        MoveUpCommand = RelayCommand.From(() => Move(-1), () => IsListSection && SelectedStation != null && !HasSearch);
        MoveDownCommand = RelayCommand.From(() => Move(+1), () => IsListSection && SelectedStation != null && !HasSearch);
        ClearFiltersCommand = RelayCommand.From(ClearFilters);
        GoDiscoverCommand = RelayCommand.From(() => _app.MainViewModel?.Navigate(SectionKind.Discover));
    }

    // ------------------------------------------------------------------ bindable state

    public HealthCheckService Health { get; }
    public ObservableCollection<StationList> Lists => _library.Lists;
    public ICollectionView? View => _view;
    public ObservableCollection<string> CountryOptions { get; } = new();
    public ObservableCollection<string> GenreOptions { get; } = new();

    public string Title => _section switch
    {
        SectionKind.Favorites => "Favorites",
        SectionKind.Recent => "Recently played",
        SectionKind.MostPlayed => "Most played",
        SectionKind.List => _list?.Name ?? "List",
        _ => "All stations",
    };

    public string Subtitle
    {
        get
        {
            string count = _itemCount == 1 ? "1 station" : $"{_itemCount:N0} stations";
            if (HasSearch || HasFilters) count += " match";
            return _section switch
            {
                SectionKind.List => $"{count} · double-click to play, use ↑ ↓ to reorder",
                SectionKind.Favorites => $"{count} · tap ☆ on any station to add it here",
                _ => $"{count} · double-click a station to play it",
            };
        }
    }

    public string EmptyTitle => HasSearch || HasFilters ? "No stations match" : _section switch
    {
        SectionKind.Favorites => "No favorites yet",
        SectionKind.Recent or SectionKind.MostPlayed => "Nothing played yet",
        SectionKind.List => "This list is empty",
        _ => "Your library is empty",
    };

    public string EmptyText => HasSearch || HasFilters ? "Try a different search or clear the filters." : _section switch
    {
        SectionKind.Favorites => "Click the star next to a station to make it a favorite.",
        SectionKind.Recent or SectionKind.MostPlayed => "Stations you listen to will appear here.",
        SectionKind.List => "Drag stations onto this list in the sidebar, or right-click a station and choose \"Add to list\".",
        _ => "Find stations in Discover and add them here — or import a playlist.",
    };

    public bool IsListSection => _section == SectionKind.List;
    public bool CanDiscover => _section == SectionKind.AllStations && !HasSearch && !HasFilters;
    public int ItemCount { get => _itemCount; private set { if (Set(ref _itemCount, value)) RaiseHeader(); } }
    public bool HasSearch => _terms.Length > 0;
    public bool HasFilters => _selectedCountry != AnyCountry || _selectedGenre != AnyGenre;
    public bool HasSelection => _selectedStations.Count > 0 || _selectedStation != null;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value ?? "")) return;
            _terms = _searchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (_suppressFilter) return;
            _searchTimer.Stop();
            _searchTimer.Start();
        }
    }

    public string SelectedCountry
    {
        get => _selectedCountry;
        set
        {
            if (!Set(ref _selectedCountry, value ?? AnyCountry) || _suppressFilter) return;
            _view?.Refresh();
            UpdateCount();
        }
    }

    public string SelectedGenre
    {
        get => _selectedGenre;
        set
        {
            if (!Set(ref _selectedGenre, value ?? AnyGenre) || _suppressFilter) return;
            _view?.Refresh();
            UpdateCount();
        }
    }

    public Station? SelectedStation { get => _selectedStation; set => Set(ref _selectedStation, value); }

    /// <summary>Set by the view from the grid's multi-selection.</summary>
    public IList<Station> SelectedStations
    {
        get => _selectedStations;
        set
        {
            _selectedStations = value;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public ICommand PlayCommand { get; }
    public ICommand PlayAllCommand { get; }
    public ICommand ShuffleCommand { get; }
    public ICommand ToggleFavoriteCommand { get; }
    public ICommand AddToListCommand { get; }
    public ICommand AddToNewListCommand { get; }
    public ICommand RemoveFromListCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand AddStationCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand CheckStatusCommand { get; }
    public ICommand CancelCheckCommand { get; }
    public ICommand RemoveOfflineCommand { get; }
    public ICommand CopyUrlCommand { get; }
    public ICommand OpenHomepageCommand { get; }
    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public ICommand ClearFiltersCommand { get; }
    public ICommand GoDiscoverCommand { get; }

    // ------------------------------------------------------------------ view building

    public void Show(SectionKind section, StationList? list)
    {
        _section = section;
        _list = list;
        _suppressFilter = true;
        SearchText = "";
        SelectedCountry = AnyCountry;
        SelectedGenre = AnyGenre;
        _suppressFilter = false;
        BuildView(keepSelection: false);
        OnPropertyChanged(nameof(IsListSection));
    }

    private void BuildView(bool keepSelection)
    {
        var selected = keepSelection ? SelectedStation : null;
        IList source = _section == SectionKind.List && _list != null
            ? new List<Station>(_library.GetListStations(_list))
            : _library.Stations;

        var view = new ListCollectionView(source) { Filter = Filter };
        switch (_section)
        {
            case SectionKind.Recent:
                view.CustomSort = Comparer<Station>.Create((a, b) => Nullable.Compare(b.LastPlayed, a.LastPlayed)).AsNonGeneric();
                break;
            case SectionKind.MostPlayed:
                view.CustomSort = Comparer<Station>.Create((a, b) => b.PlayCount.CompareTo(a.PlayCount)).AsNonGeneric();
                break;
            case SectionKind.AllStations:
            case SectionKind.Favorites:
                view.CustomSort = Comparer<Station>.Create((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase)).AsNonGeneric();
                break;
        }
        _view = view;
        OnPropertyChanged(nameof(View));
        BuildFilterOptions(source.Cast<Station>());
        UpdateCount();
        RaiseHeader();
        if (selected != null && view.Contains(selected)) SelectedStation = selected;
    }

    private void BuildFilterOptions(IEnumerable<Station> stations)
    {
        var relevant = stations.Where(s => _section switch
        {
            SectionKind.Favorites => s.IsFavorite,
            SectionKind.Recent => s.LastPlayed != null,
            SectionKind.MostPlayed => s.PlayCount > 0,
            _ => true,
        }).ToList();

        _suppressFilter = true;
        // Back to "All countries" and "All genres" first: they stay in the lists, so the filter boxes keep showing them
        SelectedCountry = AnyCountry;
        SelectedGenre = AnyGenre;
        var countries = relevant.Select(s => s.Country ?? "").Where(c => !string.IsNullOrWhiteSpace(c))
                                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase);
        Fill(CountryOptions, new[] { AnyCountry }.Concat(countries).ToList());
        var genres = relevant.SelectMany(s => Station.SplitTags(s.Tags))
                             .GroupBy(t => t.ToLowerInvariant())
                             .OrderByDescending(g => g.Count()).Take(80)
                             .Select(g => g.Key).OrderBy(g => g);
        Fill(GenreOptions, new[] { AnyGenre }.Concat(genres).ToList());
        _suppressFilter = false;
    }

    /// <summary>
    /// Changes a filter box's list in place to the given items. Clearing it instead would take away the item the box
    /// shows, and the box would go blank.
    /// </summary>
    private static void Fill(ObservableCollection<string> list, IReadOnlyList<string> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (i < list.Count && list[i] == items[i]) continue;
            int at = -1;
            for (int j = i + 1; j < list.Count; j++)
                if (list[j] == items[i]) { at = j; break; }
            if (at >= 0) list.Move(at, i);
            else list.Insert(i, items[i]);
        }
        while (list.Count > items.Count) list.RemoveAt(list.Count - 1);
    }

    private bool Filter(object o)
    {
        var s = (Station)o;
        switch (_section)
        {
            case SectionKind.Favorites when !s.IsFavorite:
            case SectionKind.Recent when s.LastPlayed == null:
            case SectionKind.MostPlayed when s.PlayCount == 0:
                return false;
        }
        if (_selectedCountry != AnyCountry && !string.Equals(s.Country, _selectedCountry, StringComparison.OrdinalIgnoreCase))
            return false;
        if (_selectedGenre != AnyGenre && !Station.SplitTags(s.Tags).Any(t => t.Equals(_selectedGenre, StringComparison.OrdinalIgnoreCase)))
            return false;
        foreach (var term in _terms)
        {
            if (s.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
            if (s.Tags?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) continue;
            if (s.Country?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) continue;
            if (s.Language?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) continue;
            if (s.Notes?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) continue;
            return false;
        }
        return true;
    }

    private void ScheduleRefresh()
    {
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void UpdateCount() => ItemCount = _view?.Count ?? 0;

    private void RaiseHeader()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(HasSearch));
        OnPropertyChanged(nameof(HasFilters));
        OnPropertyChanged(nameof(CanDiscover));
    }

    private List<Station> VisibleStations() => _view?.Cast<Station>().ToList() ?? new List<Station>();

    private IList<Station> Targets(object? parameter)
    {
        if (parameter is Station s)
            return _selectedStations.Count > 1 && _selectedStations.Contains(s) ? _selectedStations : new[] { s };
        if (_selectedStations.Count > 0) return _selectedStations;
        return _selectedStation != null ? new[] { _selectedStation } : Array.Empty<Station>();
    }

    // ------------------------------------------------------------------ actions

    private void Play(Station? station)
    {
        if (station == null) return;
        _player.Play(station, VisibleStations());
    }

    private void PlayFirst(bool shuffle)
    {
        var stations = VisibleStations();
        if (stations.Count == 0) return;
        if (shuffle) stations = stations.OrderBy(_ => Random.Shared.Next()).ToList();
        _player.Play(stations[0], stations);
    }

    private void ToggleFavorite(IList<Station> stations)
    {
        if (stations.Count == 0) return;
        bool makeFavorite = stations.Any(s => !s.IsFavorite);
        foreach (var s in stations) s.IsFavorite = makeFavorite;
    }

    private void AddToList(StationList list, IList<Station> stations)
    {
        if (stations.Count == 0) return;
        _library.AddToList(list, stations);
    }

    private void AddToNewList(IList<Station> stations)
    {
        if (stations.Count == 0) return;
        var name = Dialogs.Prompt("New list", "Name for the new list:", "My stations");
        if (string.IsNullOrWhiteSpace(name)) return;
        var list = _library.CreateList(name);
        _library.AddToList(list, stations);
    }

    private void RemoveFromList()
    {
        if (_list == null) return;
        _library.RemoveFromList(_list, Targets(null).ToList());
    }

    private void Delete(IList<Station> stations)
    {
        if (stations.Count == 0) return;
        var what = stations.Count == 1 ? $"\"{stations[0].Name}\"" : $"{stations.Count:N0} stations";
        if (!Dialogs.Confirm($"Remove {what} from your library?\n\nThey will also be removed from your lists.", "Remove stations")) return;
        _library.RemoveStations(stations.ToList());
    }

    private void Edit(Station? station)
    {
        if (station == null) return;
        var edited = Dialogs.EditStation(station.CloneForEdit(), isNew: false);
        if (edited == null) return;
        _library.UpdateStation(station, edited);
    }

    private void AddStation()
    {
        var created = Dialogs.EditStation(new Station(), isNew: true);
        if (created == null) return;
        var existing = _library.FindExisting(null, created.StreamUrl);
        if (existing != null)
        {
            Dialogs.Info($"That stream is already in your library as \"{existing.Name}\".");
            return;
        }
        _library.AddStations(new[] { created }, _section == SectionKind.List ? _list : null);
    }

    private void Import()
    {
        var dialog = new OpenFileDialog { Filter = PlaylistIO.ImportFilter, Title = "Import stations" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var result = PlaylistIO.Import(dialog.FileName);
            if (result.Backup != null)
            {
                var (stations, lists) = _library.MergeBackup(result.Backup);
                Dialogs.Info($"Restored {stations:N0} new stations and {lists:N0} lists.");
                return;
            }
            if (result.Stations.Count == 0)
            {
                Dialogs.Info("No stations were found in that file.");
                return;
            }
            var target = _section == SectionKind.List ? _list : null;
            int added = _library.AddStations(result.Stations, target);
            Dialogs.Info($"Imported {added:N0} new stations" + (added < result.Stations.Count ? $" ({result.Stations.Count - added:N0} were already in your library)." : "."));
        }
        catch (Exception ex)
        {
            App.ReportError("Couldn't import that file", ex);
        }
    }

    private void Export()
    {
        var stations = _selectedStations.Count > 1 ? _selectedStations.ToList() : VisibleStations();
        if (stations.Count == 0) return;
        var dialog = new SaveFileDialog
        {
            Filter = PlaylistIO.ExportFilter,
            FileName = MakeFileName(Title),
            Title = stations.Count == 1 ? "Export station" : $"Export {stations.Count:N0} stations",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            PlaylistIO.Export(dialog.FileName, stations);
            Dialogs.Info($"Exported {stations.Count:N0} stations to {Path.GetFileName(dialog.FileName)}.");
        }
        catch (Exception ex)
        {
            App.ReportError("Couldn't export", ex);
        }
    }

    private async Task CheckStatusAsync()
    {
        var stations = _selectedStations.Count > 1 ? _selectedStations.ToList() : VisibleStations();
        if (stations.Count == 0) return;
        if (stations.Count > 500 && !Dialogs.Confirm(
                $"Checking {stations.Count:N0} stations will take a while (about {Math.Max(1, stations.Count / 60)} min). Continue?", "Check stations"))
            return;
        await Health.CheckAsync(stations);
    }

    private void RemoveOffline()
    {
        var offline = VisibleStations().Where(s => s.IsOnline == false).ToList();
        if (offline.Count == 0)
        {
            Dialogs.Info("No offline stations here. Use \"Check which stations work\" first.");
            return;
        }
        if (!Dialogs.Confirm($"Remove {offline.Count:N0} stations that didn't respond during the last check?", "Remove offline stations")) return;
        _library.RemoveStations(offline);
    }

    private static void CopyUrl(Station? station)
    {
        if (station == null) return;
        try { Clipboard.SetText(station.StreamUrl); } catch { }
    }

    private void Move(int delta)
    {
        if (_list == null || SelectedStation == null) return;
        _library.MoveInList(_list, SelectedStation, delta);
    }

    private void ClearFilters()
    {
        _suppressFilter = true;
        SearchText = "";
        SelectedCountry = AnyCountry;
        SelectedGenre = AnyGenre;
        _suppressFilter = false;
        _view?.Refresh();
        UpdateCount();
    }

    private static string MakeFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(title.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}

internal static class ComparerExtensions
{
    public static IComparer AsNonGeneric<T>(this IComparer<T> comparer) => new Wrapper<T>(comparer);

    private sealed class Wrapper<T> : IComparer
    {
        private readonly IComparer<T> _inner;
        public Wrapper(IComparer<T> inner) => _inner = inner;
        public int Compare(object? x, object? y) => _inner.Compare((T)x!, (T)y!);
    }
}
