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
    // The Library box, here and on Song history
    internal const string AnyLibrary = "Added or not";
    internal const string AddedOption = "Added";
    internal const string NotAddedOption = "Not added";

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
    private string _selectedLibrary = AnyLibrary;
    // Behind Recently played and Most played: the library's stations that were played, and the ones played that aren't in it
    private readonly ObservableCollection<Station> _played = new();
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
                if (ShowsLibrary)
                {
                    // Changed in place, not rebuilt, so a column sort and the filters stay as they are
                    SyncPlayed();
                    BuildFilterOptions(_played, keepFilters: true);
                }
                _view?.Refresh();
                UpdateCount();
            }
        };

        _library.ListsChanged += (_, _) => { if (_section == SectionKind.List) ScheduleRefresh(); };
        _library.FavoriteChanged += (_, _) => { if (_section == SectionKind.Favorites) ScheduleRefresh(); };
        _library.StationsChanged += (_, _) => { if (_section != SectionKind.AllStations) ScheduleRefresh(); else UpdateCount(); };
        _player.StationChanged += (_, _) => { if (ShowsLibrary) ScheduleRefresh(); };
        _library.PlaysChanged += (_, _) => { if (ShowsLibrary) ScheduleRefresh(); };
        app.Presets.Changed += (_, _) => RaisePresets();

        PlayCommand = new RelayCommand(p => Play(p as Station ?? SelectedStation));
        PlayAllCommand = RelayCommand.From(() => PlayFirst(shuffle: false), () => ItemCount > 0);
        ShuffleCommand = RelayCommand.From(() => PlayFirst(shuffle: true), () => ItemCount > 0);
        ToggleFavoriteCommand = new RelayCommand(p => ToggleFavorite(Targets(p)));
        AddToListCommand = new RelayCommand(p => { if (p is StationList l) AddToList(l, Targets(null)); });
        AddToNewListCommand = RelayCommand.From(() => AddToNewList(Targets(null)), () => HasSelection);
        RemoveFromListCommand = RelayCommand.From(RemoveFromList, () => IsListSection && HasSelection);
        DeleteCommand = new RelayCommand(p => Delete(Targets(p)), p => Targets(p).Any(s => s.InLibrary));
        AddToLibraryCommand = new RelayCommand(p => _library.Adopt(Targets(p).Where(s => !s.InLibrary)), p => Targets(p).Any(s => !s.InLibrary));
        ForgetPlaysCommand = new RelayCommand(p => _library.ForgetPlays(Targets(p)), p => ShowsLibrary && Targets(p).Count > 0);
        ClearPlaysCommand = RelayCommand.From(ClearPlays, () => ShowsLibrary && _played.Count > 0);
        EditCommand = new RelayCommand(p => Edit(p as Station ?? SelectedStation), p => p is Station || SelectedStation != null);
        AddStationCommand = RelayCommand.From(AddStation);
        ImportCommand = RelayCommand.From(Import);
        ExportCommand = RelayCommand.From(Export, () => ItemCount > 0);
        CheckStatusCommand = new AsyncRelayCommand(_ => CheckStatusAsync(), _ => !Health.IsRunning && ItemCount > 0);
        CancelCheckCommand = RelayCommand.From(() => Health.Cancel());
        RemoveOfflineCommand = RelayCommand.From(RemoveOffline, () => ItemCount > 0);
        CopyUrlCommand = new RelayCommand(p => CopyUrl(p as Station ?? SelectedStation));
        OpenHomepageCommand = new RelayCommand(p => Shell.Open((p as Station ?? SelectedStation)?.Homepage));
        // Not while a column sort or a search changes what's shown next to what
        MoveUpCommand = RelayCommand.From(() => Move(-1), () => IsListSection && SelectedStation != null && !HasSearch && !IsColumnSorted);
        MoveDownCommand = RelayCommand.From(() => Move(+1), () => IsListSection && SelectedStation != null && !HasSearch && !IsColumnSorted);
        ClearFiltersCommand = RelayCommand.From(ClearFilters);
        GoDiscoverCommand = RelayCommand.From(() => _app.MainViewModel?.Navigate(SectionKind.Discover));
        SetPresetCommand = new RelayCommand(p => { if (p is int number) SetPreset(number); });
    }

    // ------------------------------------------------------------------ bindable state

    public HealthCheckService Health { get; }
    public ObservableCollection<StationList> Lists => _library.Lists;
    public ICollectionView? View => _view;
    public ObservableCollection<string> CountryOptions { get; } = new();
    public ObservableCollection<string> GenreOptions { get; } = new();
    public IReadOnlyList<string> LibraryOptions { get; } = new[] { AnyLibrary, AddedOption, NotAddedOption };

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
    public bool IsFavoritesSection => _section == SectionKind.Favorites;

    /// <summary>Recently played or Most played: they also show stations that aren't in the library, with a Library column.</summary>
    public bool ShowsLibrary => _section is SectionKind.Recent or SectionKind.MostPlayed;

    /// <summary>The pages whose stations can go on the radio's preset buttons.</summary>
    public bool ShowsPresets => IsFavoritesSection || ShowsLibrary;

    /// <summary>On Recently played and Most played, what a column sort falls back on: the page's own order.</summary>
    public string? SortTieBreak => _section switch
    {
        SectionKind.Recent => nameof(Station.LastPlayed),
        SectionKind.MostPlayed => nameof(Station.PlayCount),
        _ => null,
    };

    /// <summary>The page's name, for remembering how its list is sorted (lists each have their own).</summary>
    public string SortKey => _section switch
    {
        SectionKind.Favorites => "favorites",
        SectionKind.Recent => "recently-played",
        SectionKind.MostPlayed => "most-played",
        SectionKind.List => ListSortKey(_list?.Id ?? ""),
        _ => "all-stations",
    };

    public static string ListSortKey(string listId) => "list:" + listId;

    /// <summary>The page's own order, before any column sort, and when one is taken off (lists: the order the user gave them).</summary>
    public IComparer? PageOrder => _section switch
    {
        SectionKind.Recent => ByLastPlayed,
        SectionKind.MostPlayed => ByPlays,
        SectionKind.AllStations or SectionKind.Favorites => ByName,
        _ => null,
    };

    private static readonly IComparer ByLastPlayed =
        Comparer<Station>.Create((a, b) => Nullable.Compare(b.LastPlayed, a.LastPlayed)).AsNonGeneric();
    private static readonly IComparer ByPlays = Comparer<Station>.Create((a, b) =>
        b.PlayCount != a.PlayCount ? b.PlayCount.CompareTo(a.PlayCount) : Nullable.Compare(b.LastPlayed, a.LastPlayed)).AsNonGeneric();
    private static readonly IComparer ByName =
        Comparer<Station>.Create((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase)).AsNonGeneric();

    /// <summary>A column header was clicked to sort the page: its own order isn't what's shown.</summary>
    private bool IsColumnSorted => _view?.SortDescriptions.Count > 0;

    public string ForgetHeader => _section == SectionKind.MostPlayed ? "Remove from Most played" : "Remove from Recently played";
    public string ClearPlaysHeader => _section == SectionKind.MostPlayed ? "Clear Most played…" : "Clear Recently played…";

    /// <summary>
    /// The radio's preset buttons, for the menu of the station picked on the Favorites page: the station on each, and
    /// a tick on the ones that hold this station.
    /// </summary>
    public IReadOnlyList<PresetChoice> PresetChoices => Enumerable.Range(1, _app.Presets.ShownCount).Select(n =>
    {
        var on = _app.Presets.StationAt(n);
        return new PresetChoice(n, n < 10 ? $"Button _{n}" : $"Button {n}", on?.Name ?? "Empty", on != null && on.Id == _selectedStation?.Id);
    }).ToList();

    /// <summary>The preset buttons the station picked is on, for its menu: "2", "1, 4", or nothing.</summary>
    public string PresetSummary => string.Join(", ", PresetChoices.Where(c => c.IsChecked).Select(c => c.Number));

    private void RaisePresets()
    {
        OnPropertyChanged(nameof(PresetChoices));
        OnPropertyChanged(nameof(PresetSummary));
    }
    public bool CanDiscover => _section == SectionKind.AllStations && !HasSearch && !HasFilters;
    public int ItemCount { get => _itemCount; private set { if (Set(ref _itemCount, value)) RaiseHeader(); } }
    public bool HasSearch => _terms.Length > 0;
    public bool HasFilters => _selectedCountry != AnyCountry || _selectedGenre != AnyGenre || _selectedLibrary != AnyLibrary;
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

    /// <summary>Recently played and Most played: the stations in the library, the ones that aren't, or both.</summary>
    public string SelectedLibrary
    {
        get => _selectedLibrary;
        set
        {
            if (!Set(ref _selectedLibrary, value ?? AnyLibrary) || _suppressFilter) return;
            _view?.Refresh();
            UpdateCount();
        }
    }

    public Station? SelectedStation
    {
        get => _selectedStation;
        set
        {
            if (Set(ref _selectedStation, value)) RaisePresets();
        }
    }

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
    public ICommand AddToLibraryCommand { get; }
    public ICommand ForgetPlaysCommand { get; }
    public ICommand ClearPlaysCommand { get; }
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
    public ICommand SetPresetCommand { get; }

    // ------------------------------------------------------------------ view building

    public void Show(SectionKind section, StationList? list)
    {
        _section = section;
        _list = list;
        _suppressFilter = true;
        SearchText = "";
        SelectedCountry = AnyCountry;
        SelectedGenre = AnyGenre;
        SelectedLibrary = AnyLibrary;
        _suppressFilter = false;
        OnPropertyChanged(nameof(SortKey));
        OnPropertyChanged(nameof(PageOrder));
        BuildView(keepSelection: false);
        OnPropertyChanged(nameof(IsListSection));
        OnPropertyChanged(nameof(IsFavoritesSection));
        OnPropertyChanged(nameof(ShowsLibrary));
        OnPropertyChanged(nameof(ShowsPresets));
        OnPropertyChanged(nameof(SortTieBreak));
        OnPropertyChanged(nameof(ForgetHeader));
        OnPropertyChanged(nameof(ClearPlaysHeader));
    }

    private void BuildView(bool keepSelection)
    {
        var selected = keepSelection ? SelectedStation : null;
        IList source = _section == SectionKind.List && _list != null
            ? new List<Station>(_library.GetListStations(_list))
            : ShowsLibrary ? SyncPlayed() : _library.Stations;

        // The page's own order; a column sort the user chose goes back on in the view (ColumnMemory)
        var view = new ListCollectionView(source) { Filter = Filter, CustomSort = PageOrder };
        _view = view;
        OnPropertyChanged(nameof(View));
        BuildFilterOptions(source.Cast<Station>(), keepFilters: false);
        UpdateCount();
        RaiseHeader();
        if (selected != null && view.Contains(selected)) SelectedStation = selected;
    }

    /// <summary>
    /// Brings the list behind Recently played and Most played up to date: the library's stations that were played and
    /// the ones played that aren't in it. Changed in place, so the view keeps its sort.
    /// </summary>
    private ObservableCollection<Station> SyncPlayed()
    {
        var wanted = new HashSet<Station>(_library.Stations.Where(s => s.LastPlayed != null || s.PlayCount > 0));
        wanted.UnionWith(_library.Played);
        for (int i = _played.Count - 1; i >= 0; i--)
            if (!wanted.Remove(_played[i])) _played.RemoveAt(i);
        foreach (var s in wanted) _played.Add(s);
        return _played;
    }

    /// <summary>Fills the country and genre boxes. Kept filters stay chosen while they still have stations.</summary>
    private void BuildFilterOptions(IEnumerable<Station> stations, bool keepFilters)
    {
        var relevant = stations.Where(s => _section switch
        {
            SectionKind.Favorites => s.IsFavorite,
            SectionKind.Recent => s.LastPlayed != null,
            SectionKind.MostPlayed => s.PlayCount > 0,
            _ => true,
        }).ToList();

        _suppressFilter = true;
        var countries = relevant.Select(s => s.Country ?? "").Where(c => !string.IsNullOrWhiteSpace(c))
                                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
        var genres = relevant.SelectMany(s => Station.SplitTags(s.Tags))
                             .GroupBy(t => t.ToLowerInvariant())
                             .OrderByDescending(g => g.Count()).Take(80)
                             .Select(g => g.Key).OrderBy(g => g).ToList();
        // Back to "All countries" and "All genres" first: they stay in the lists, so the filter boxes keep showing them
        if (!keepFilters || !countries.Contains(_selectedCountry)) SelectedCountry = AnyCountry;
        if (!keepFilters || !genres.Contains(_selectedGenre)) SelectedGenre = AnyGenre;
        Fill(CountryOptions, new[] { AnyCountry }.Concat(countries).ToList());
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
        if ((_selectedLibrary == AddedOption && !s.InLibrary) || (_selectedLibrary == NotAddedOption && s.InLibrary))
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
        // A station that isn't in the library joins it to be a favorite
        foreach (var s in makeFavorite ? _library.Adopt(stations) : stations) s.IsFavorite = makeFavorite;
    }

    private void AddToList(StationList list, IList<Station> stations)
    {
        if (stations.Count == 0) return;
        _library.AddToList(list, _library.Adopt(stations));
    }

    private void AddToNewList(IList<Station> stations)
    {
        if (stations.Count == 0) return;
        var name = Dialogs.Prompt("New list", "Name for the new list:", "My stations");
        if (string.IsNullOrWhiteSpace(name)) return;
        var list = _library.CreateList(name);
        _library.AddToList(list, _library.Adopt(stations));
    }

    /// <summary>
    /// Puts the station picked on a preset button, in place of the one there before. On a button that holds it
    /// already, it takes it off.
    /// </summary>
    private void SetPreset(int number)
    {
        var station = SelectedStation;
        if (station == null) return;
        bool holdsIt = _app.Presets.StationAt(number)?.Id == station.Id;
        if (holdsIt)
        {
            _app.Presets.Set(number, null);
            return;
        }
        // One that isn't in the library joins it, as a preset button holds a station of the library
        if (_library.Adopt(new[] { station }).FirstOrDefault() is { } saved) _app.Presets.Set(number, saved);
    }

    private void RemoveFromList()
    {
        if (_list == null) return;
        _library.RemoveFromList(_list, Targets(null).ToList());
    }

    private void Delete(IList<Station> stations)
    {
        var saved = stations.Where(s => s.InLibrary).ToList();
        if (saved.Count == 0) return;
        var what = saved.Count == 1 ? $"\"{saved[0].Name}\"" : $"{saved.Count:N0} stations";
        string played = saved.Any(s => s.LastPlayed != null || s.PlayCount > 0) ? " The ones you've played stay in Recently played." : "";
        if (!Dialogs.Confirm($"Remove {what} from your library?\n\nThey will also be removed from your lists.{played}", "Remove stations")) return;
        _library.RemoveStations(saved);
    }

    private void ClearPlays()
    {
        if (!Dialogs.Confirm("Forget every station you've played?\n\nRecently played and Most played will both be empty. The stations in your library stay in it.",
                ClearPlaysHeader.TrimEnd('…'))) return;
        _library.ClearPlays();
    }

    private void Edit(Station? station)
    {
        if (station == null) return;
        var edited = Dialogs.EditStation(station.CloneForEdit(), isNew: false);
        if (edited == null) return;
        // One that isn't in the library joins it, with the changes
        if (!station.InLibrary && _library.Adopt(new[] { station }).FirstOrDefault() is { } saved) station = saved;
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
                Dialogs.Info(_library.MergeBackup(result.Backup).Summary);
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
        var offline = VisibleStations().Where(s => s.IsOnline == false && s.InLibrary).ToList();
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
        SelectedLibrary = AnyLibrary;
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

/// <summary>
/// A preset button in the Favorites page's menu: its number, its text, the name of the station on it (or "Empty"), and
/// whether it holds the station picked.
/// </summary>
public sealed record PresetChoice(int Number, string Header, string Station, bool IsChecked);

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
