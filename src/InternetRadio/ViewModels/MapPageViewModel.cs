using System.Windows.Input;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Services;

namespace InternetRadio.ViewModels;

/// <summary>
/// The "World map" page: your stations, or every station in the directory that has a location, as dots on a world
/// map. Hover over a dot to see the station and what it's playing; click it to play.
/// </summary>
public sealed class MapPageViewModel : ObservableObject
{
    public const string LibrarySource = "Library";
    public const string DirectorySource = "Directory";

    private readonly LibraryService _library;
    private readonly SettingsService _settings;
    private readonly StationMapService _map;
    private readonly MapMarksService _marks;
    private readonly DispatcherTimer _filterTimer;
    private string _markCounts = "";

    private List<MapStation> _all = new();
    private IReadOnlyList<MapStation> _stations = Array.Empty<MapStation>();
    private string _filter = "";
    private string _status = "";
    private string? _problem;
    private bool _isBusy;
    private bool _shown;

    public MapPageViewModel(App app)
    {
        _library = app.Library;
        _settings = app.Settings;
        _map = app.StationMap;
        _marks = app.MapMarks;

        _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _filterTimer.Tick += (_, _) =>
        {
            _filterTimer.Stop();
            ApplyFilter(frame: true);
        };

        RefreshCommand = new AsyncRelayCommand(_ => LoadAsync(refresh: true), _ => !IsBusy && ShowsDirectory);
        ClearFilterCommand = RelayCommand.From(() => Filter = "");

        _map.Changed += (_, _) => { if (_shown) Rebuild(); };

        ToggleKeyCommand = RelayCommand.From(() => KeyOpen = !KeyOpen);
        ClearMarksCommand = RelayCommand.From(MapActions.ClearMarks, () => _marks.HasAny);
        _marks.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(MarkClicked));
            OnPropertyChanged(nameof(MarkWithLine));
            OnPropertyChanged(nameof(MarkWithColor));
            OnPropertyChanged(nameof(MarksHidden));
            CountMarks();
            CommandManager.InvalidateRequerySuggested();
        };
    }

    /// <summary>Asks the page to frame these stations on the map (after a search).</summary>
    public event EventHandler<IReadOnlyList<MapStation>>? FrameRequested;

    public ICommand RefreshCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand ToggleKeyCommand { get; }
    public ICommand ClearMarksCommand { get; }

    // ------------------------------------------------------------------ the key, and marking the dots clicked

    /// <summary>The key is open. It stays open (even after the app restarts) until it's closed.</summary>
    public bool KeyOpen
    {
        get => _settings.Current.MapKeyOpen;
        set
        {
            if (value == KeyOpen) return;
            _settings.Current.MapKeyOpen = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Clicking a dot marks it.</summary>
    public bool MarkClicked
    {
        get => _marks.Enabled;
        set => _marks.Enabled = value;
    }

    /// <summary>A clicked dot gets a line through it (the default)…</summary>
    public bool MarkWithLine
    {
        get => !_marks.UsesColor;
        set { if (value) _marks.UsesColor = false; }
    }

    /// <summary>…or changes color.</summary>
    public bool MarkWithColor
    {
        get => _marks.UsesColor;
        set { if (value) _marks.UsesColor = true; }
    }

    /// <summary>The marks are kept but not shown.</summary>
    public bool MarksHidden
    {
        get => _marks.Hidden;
        set => _marks.Hidden = value;
    }

    /// <summary>"12 clicked · 98 not clicked yet · 110 of your stations on the map" (the whole map, whatever a search shows).</summary>
    public string MarkCounts
    {
        get => _markCounts;
        private set => Set(ref _markCounts, value);
    }

    private void CountMarks() => MarkCounts = _marks.CountText(_all, ShowsDirectory);

    /// <summary>The dots on the map (after the search filter).</summary>
    public IReadOnlyList<MapStation> Stations
    {
        get => _stations;
        private set => Set(ref _stations, value);
    }

    public bool ShowsDirectory
    {
        get => _settings.Current.MapSource == DirectorySource;
        set
        {
            if (value == ShowsDirectory) return;
            _settings.Current.MapSource = value ? DirectorySource : LibrarySource;
            _settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowsLibrary));
            CommandManager.InvalidateRequerySuggested();
            _ = LoadAsync(refresh: false);
        }
    }

    public bool ShowsLibrary
    {
        get => !ShowsDirectory;
        set => ShowsDirectory = !value;
    }

    public string Filter
    {
        get => _filter;
        set
        {
            if (!Set(ref _filter, value ?? "")) return;
            _filterTimer.Stop();
            _filterTimer.Start();
        }
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    // ------------------------------------------------------------------ loading

    public void OnShown()
    {
        if (!_shown)
        {
            _shown = true;
            _ = LoadAsync(refresh: false);
        }
        else Rebuild();
    }

    private async Task LoadAsync(bool refresh)
    {
        if (IsBusy && !refresh) { Rebuild(); return; }
        IsBusy = true;
        _problem = null;
        try
        {
            Rebuild();
            await _map.LoadAsync(ShowsDirectory, refresh, new Progress<string>(s => Status = s));
            Rebuild();
        }
        catch (Exception ex)
        {
            Log.Error("Loading the station map failed", ex);
            _problem = _map.Directory.Count > 0
                ? "Couldn't update the station list, so the map shows the copy saved earlier."
                : "Couldn't download the station list. Check your internet connection and try again.";
        }
        finally
        {
            IsBusy = false;
            UpdateStatus();
        }
    }

    private void Rebuild()
    {
        _all = _map.Build(ShowsDirectory);
        CountMarks();
        ApplyFilter(frame: false);
    }

    private void ApplyFilter(bool frame)
    {
        string f = _filter.Trim();
        if (f.Length == 0) Stations = _all;
        else
        {
            bool Has(string? s) => s != null && s.Contains(f, StringComparison.CurrentCultureIgnoreCase);
            Stations = _all.Where(s => Has(s.Name) || Has(s.Tags) || Has(s.Country) || Has(s.State) || Has(s.Language)).ToList();
        }
        UpdateStatus();
        if (frame && f.Length > 0 && Stations.Count > 0) FrameRequested?.Invoke(this, Stations);
    }

    private void UpdateStatus()
    {
        if (IsBusy && ShowsDirectory && _map.Directory.Count == 0) return; // the download reports its own progress
        var parts = new List<string>();
        int total = _all.Count, shown = Stations.Count;
        if (ShowsDirectory && _map.Directory.Count == 0)
            parts.Add(_problem ?? "Getting the station list…");
        else
        {
            string what = ShowsDirectory ? "stations" : "of your stations";
            parts.Add(_filter.Trim().Length > 0 ? $"{shown:N0} of {total:N0} {what} match \"{_filter.Trim()}\"" : $"{total:N0} {what}");
            int approximate = _all.Count(s => s.Approximate && s.InLibrary);
            if (approximate > 0) parts.Add($"{approximate:N0} of yours shown on their country (the directory doesn't know where)");
            int unplaced = _library.Stations.Count - _all.Count(s => s.InLibrary);
            if (!ShowsDirectory && unplaced > 0) parts.Add($"{unplaced:N0} not on the map (no country)");
            if (ShowsDirectory && _map.DirectoryUpdated is { } at) parts.Add($"list from Radio Browser, {Ago(at)}");
            if (_problem != null) parts.Add(_problem);
        }
        Status = string.Join(" · ", parts);
    }

    private static string Ago(DateTime at)
    {
        var age = DateTime.Now - at;
        if (age.TotalMinutes < 2) return "just updated";
        if (age.TotalHours < 1) return $"updated {(int)age.TotalMinutes} minutes ago";
        if (age.TotalDays < 1) return $"updated {(int)age.TotalHours} hour{((int)age.TotalHours == 1 ? "" : "s")} ago";
        return $"updated {(int)age.TotalDays} day{((int)age.TotalDays == 1 ? "" : "s")} ago";
    }
}
