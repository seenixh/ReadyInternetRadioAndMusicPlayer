using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;
using InternetRadio.Views;

namespace InternetRadio.ViewModels;

/// <summary>Search the online directory, preview stations and download them into the library.</summary>
public sealed class DiscoverPageViewModel : ObservableObject
{
    private const int PageSize = 100;

    private readonly App _app;
    private readonly RadioBrowserClient _directory;
    private readonly LibraryService _library;
    private readonly PlayerService _player;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _bulkCts;
    private StationQuery _lastQuery = new();
    private int _offset;
    private bool _filtersLoaded;
    private bool _filtersLoading;
    private bool _firstShow = true;
    private int _directorySize;

    private string _nameQuery = "";
    private FilterOption? _selectedCountry;
    private string _tagText = "";
    private FilterOption? _selectedLanguage;
    private FilterOption? _selectedCodec;
    private FilterOption _selectedBitrate;
    private FilterOption _selectedSort;
    private bool _isBusy;
    private string _status = "";
    private bool _canLoadMore;
    private IList<RbStation> _selectedResults = Array.Empty<RbStation>();
    private RbStation? _selectedResult;
    private string _resultsTitle = "Popular stations";

    private bool _isBulkRunning;
    private double _bulkProgress;
    private bool _bulkIndeterminate;
    private string _bulkStatus = "";
    private FilterOption _selectedBulkLimit;
    private bool _bulkCreateList;
    private string _bulkListName = "";
    private bool _showBulk;

    public DiscoverPageViewModel(App app)
    {
        _app = app;
        _directory = app.Directory;
        _library = app.Library;
        _player = app.Player;

        BitrateOptions = new[]
        {
            new FilterOption("Any quality", "0"), new FilterOption("64 kbps +", "64"), new FilterOption("128 kbps +", "128"),
            new FilterOption("192 kbps +", "192"), new FilterOption("256 kbps +", "256"), new FilterOption("320 kbps", "320"),
        };
        SortOptions = new[]
        {
            new FilterOption("Most popular", "clickcount"), new FilterOption("Most voted", "votes"),
            new FilterOption("Trending now", "clicktrend"), new FilterOption("Name (A–Z)", "name"),
            new FilterOption("Highest bitrate", "bitrate"), new FilterOption("Recently updated", "changetimestamp"),
            new FilterOption("Random", "random"),
        };
        BulkLimits = new[]
        {
            new FilterOption("100 stations", "100"), new FilterOption("500 stations", "500"), new FilterOption("1,000 stations", "1000"),
            new FilterOption("5,000 stations", "5000"), new FilterOption("10,000 stations", "10000"),
            new FilterOption("Everything that matches", "0"),
        };
        _selectedBitrate = BitrateOptions[0];
        _selectedSort = SortOptions[0];
        _selectedBulkLimit = BulkLimits[2];

        Countries.Add(new FilterOption("Any country", null));
        Languages.Add(new FilterOption("Any language", null));
        Codecs.Add(new FilterOption("Any format", null));
        _selectedCountry = Countries[0];
        _selectedLanguage = Languages[0];
        _selectedCodec = Codecs[0];

        LocalCountryCode = RegionInfo.CurrentRegion.TwoLetterISORegionName;
        LocalCountryName = RegionInfo.CurrentRegion.EnglishName;

        SearchCommand = new AsyncRelayCommand(_ => SearchAsync(append: false, "Search results"));
        LoadMoreCommand = new AsyncRelayCommand(_ => SearchAsync(append: true, null), _ => CanLoadMore && !IsBusy);
        QuickCommand = new AsyncRelayCommand(p => QuickAsync(p?.ToString() ?? ""));
        GenreCommand = new AsyncRelayCommand(p => GenreAsync(p?.ToString() ?? ""));
        ClearFiltersCommand = new AsyncRelayCommand(_ => ClearAndSearchAsync());
        PreviewCommand = new RelayCommand(p => Preview(p as RbStation ?? SelectedResult));
        AddCommand = new RelayCommand(p => AddStations(p is RbStation r ? Targets(r) : Targets(null)), p => p is RbStation || HasSelection);
        AddAllCommand = RelayCommand.From(() => AddStations(Results.ToList()), () => Results.Count > 0);
        AddToListCommand = new RelayCommand(p => { if (p is StationList l) AddStations(Targets(null), l); });
        VoteCommand = new AsyncRelayCommand(p => VoteAsync(p as RbStation ?? SelectedResult));
        BulkDownloadCommand = new AsyncRelayCommand(_ => BulkDownloadAsync(), _ => !IsBulkRunning);
        CancelBulkCommand = RelayCommand.From(() => _bulkCts?.Cancel());
        AddTopCommand = new AsyncRelayCommand(_ => AddTopAsync());
        CopyUrlCommand = new RelayCommand(p =>
        {
            if ((p as RbStation ?? SelectedResult) is { } r) try { Clipboard.SetText(r.StreamUrl); } catch { }
        });
        OpenHomepageCommand = new RelayCommand(p => Shell.Open((p as RbStation ?? SelectedResult)?.Homepage));
        ToggleBulkCommand = RelayCommand.From(() => ShowBulk = !ShowBulk);

        _library.StationsChanged += (_, _) => RefreshLibraryMarks();
        _library.Stations.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsLibraryEmpty));
    }

    // ------------------------------------------------------------------ bindable state

    public BulkObservableCollection<RbStation> Results { get; } = new();
    public ObservableCollection<FilterOption> Countries { get; } = new();
    public ObservableCollection<FilterOption> Tags { get; } = new();
    public ObservableCollection<FilterOption> Languages { get; } = new();
    public ObservableCollection<FilterOption> Codecs { get; } = new();
    public IReadOnlyList<FilterOption> BitrateOptions { get; }
    public IReadOnlyList<FilterOption> SortOptions { get; }
    public IReadOnlyList<FilterOption> BulkLimits { get; }
    public ObservableCollection<StationList> Lists => _library.Lists;

    public string[] PopularGenres { get; } =
    {
        "pop", "rock", "jazz", "classical", "news", "dance", "electronic", "hits", "80s", "90s",
        "chillout", "lounge", "ambient", "country", "hip-hop", "talk", "oldies", "soul", "blues", "reggae",
    };

    public string LocalCountryCode { get; }
    public string LocalCountryName { get; }
    public string LocalButtonText => $"Stations in {LocalCountryName}";
    public bool IsLibraryEmpty => _library.Stations.Count == 0;

    public string Subtitle => _directorySize > 0
        ? $"Search {_directorySize:N0} working stations from the community-run Radio Browser directory."
        : "Search tens of thousands of stations from the community-run Radio Browser directory.";

    public string NameQuery { get => _nameQuery; set => Set(ref _nameQuery, value ?? ""); }
    public FilterOption? SelectedCountry { get => _selectedCountry; set { if (Set(ref _selectedCountry, value)) UpdateBulkName(); } }
    public string TagText { get => _tagText; set { if (Set(ref _tagText, value ?? "")) UpdateBulkName(); } }
    public FilterOption? SelectedLanguage { get => _selectedLanguage; set { if (Set(ref _selectedLanguage, value)) UpdateBulkName(); } }
    public FilterOption? SelectedCodec { get => _selectedCodec; set => Set(ref _selectedCodec, value); }
    public FilterOption SelectedBitrate { get => _selectedBitrate; set => Set(ref _selectedBitrate, value ?? BitrateOptions[0]); }
    public FilterOption SelectedSort { get => _selectedSort; set => Set(ref _selectedSort, value ?? SortOptions[0]); }

    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string ResultsTitle { get => _resultsTitle; private set => Set(ref _resultsTitle, value); }
    public bool CanLoadMore { get => _canLoadMore; private set => Set(ref _canLoadMore, value); }
    public RbStation? SelectedResult { get => _selectedResult; set => Set(ref _selectedResult, value); }

    public IList<RbStation> SelectedResults
    {
        get => _selectedResults;
        set
        {
            _selectedResults = value;
            OnPropertyChanged(nameof(SelectionText));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasSelection => _selectedResults.Count > 0 || _selectedResult != null;
    public string SelectionText => _selectedResults.Count > 1 ? $"Add {_selectedResults.Count} selected" : "Add selected";

    public bool ShowBulk { get => _showBulk; set => Set(ref _showBulk, value); }
    public bool IsBulkRunning { get => _isBulkRunning; private set => Set(ref _isBulkRunning, value); }
    public double BulkProgress { get => _bulkProgress; private set => Set(ref _bulkProgress, value); }
    public bool BulkIndeterminate { get => _bulkIndeterminate; private set => Set(ref _bulkIndeterminate, value); }
    public string BulkStatus { get => _bulkStatus; private set => Set(ref _bulkStatus, value); }
    public FilterOption SelectedBulkLimit { get => _selectedBulkLimit; set => Set(ref _selectedBulkLimit, value ?? BulkLimits[2]); }
    public bool BulkCreateList { get => _bulkCreateList; set => Set(ref _bulkCreateList, value); }
    public string BulkListName { get => _bulkListName; set => Set(ref _bulkListName, value ?? ""); }

    public ICommand SearchCommand { get; }
    public ICommand LoadMoreCommand { get; }
    public ICommand QuickCommand { get; }
    public ICommand GenreCommand { get; }
    public ICommand ClearFiltersCommand { get; }
    public ICommand PreviewCommand { get; }
    public ICommand AddCommand { get; }
    public ICommand AddAllCommand { get; }
    public ICommand AddToListCommand { get; }
    public ICommand VoteCommand { get; }
    public ICommand BulkDownloadCommand { get; }
    public ICommand CancelBulkCommand { get; }
    public ICommand AddTopCommand { get; }
    public ICommand CopyUrlCommand { get; }
    public ICommand OpenHomepageCommand { get; }
    public ICommand ToggleBulkCommand { get; }

    // ------------------------------------------------------------------ lifecycle

    public async void OnShown()
    {
        if (_firstShow)
        {
            _firstShow = false;
            UpdateBulkName();
            _ = LoadFiltersAsync();
            try { await SearchAsync(append: false, "Popular stations"); } catch { }
        }
        else
        {
            RefreshLibraryMarks();
        }
    }

    private async Task LoadFiltersAsync()
    {
        if (_filtersLoaded || _filtersLoading) return;
        _filtersLoading = true;
        try
        {
            var countries = _directory.GetCountriesAsync();
            var tags = _directory.GetTagsAsync();
            var languages = _directory.GetLanguagesAsync();
            var codecs = _directory.GetCodecsAsync();
            var size = _directory.GetWorkingStationCountAsync();

            foreach (var c in await countries) Countries.Add(c);
            foreach (var t in await tags) Tags.Add(t);
            foreach (var l in await languages) Languages.Add(l);
            foreach (var c in await codecs) Codecs.Add(c);
            _directorySize = await size;
            OnPropertyChanged(nameof(Subtitle));
            _filtersLoaded = true;
        }
        catch (Exception ex)
        {
            Log.Error("Loading directory filters failed", ex);
        }
        finally
        {
            _filtersLoading = false;
        }
    }

    // ------------------------------------------------------------------ searching

    private StationQuery BuildQuery()
    {
        var tag = _tagText.Trim();
        int paren = tag.LastIndexOf(" (", StringComparison.Ordinal);
        if (paren > 0 && tag.EndsWith(')')) tag = tag[..paren];
        return new StationQuery
        {
            Name = _nameQuery,
            CountryCode = _selectedCountry?.Value,
            Tag = tag,
            Language = _selectedLanguage?.Value,
            Codec = _selectedCodec?.Value,
            BitrateMin = int.TryParse(_selectedBitrate.Value, out var b) ? b : 0,
            Order = _selectedSort.Value ?? "clickcount",
            Reverse = _selectedSort.Value != "name",
        };
    }

    private async Task SearchAsync(bool append, string? title)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        if (!append)
        {
            _offset = 0;
            _lastQuery = BuildQuery();
            if (title != null) ResultsTitle = title;
        }
        if (_lastQuery.Order == "random" && append) _lastQuery = BuildQuery();

        IsBusy = true;
        Status = append ? "Loading more…" : "Searching the directory…";
        try
        {
            var items = await _directory.SearchAsync(_lastQuery, _offset, PageSize, cts.Token);
            if (cts.IsCancellationRequested) return;
            MarkInLibrary(items);
            if (append) Results.AddRange(items);
            else Results.ReplaceAll(items);
            _offset += items.Count;
            CanLoadMore = items.Count == PageSize;
            Status = Results.Count == 0
                ? "No stations found. Try fewer filters or a different spelling."
                : $"Showing {Results.Count:N0} stations" + (CanLoadMore ? " · more available" : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) Status = ex.Message;
            Log.Error("Search failed", ex);
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts)) IsBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void ResetFilters()
    {
        NameQuery = "";
        SelectedCountry = Countries.FirstOrDefault();
        TagText = "";
        SelectedLanguage = Languages.FirstOrDefault();
        SelectedCodec = Codecs.FirstOrDefault();
        SelectedBitrate = BitrateOptions[0];
        SelectedSort = SortOptions[0];
    }

    private Task ClearAndSearchAsync()
    {
        ResetFilters();
        return SearchAsync(append: false, "Popular stations");
    }

    private Task QuickAsync(string kind)
    {
        ResetFilters();
        string title;
        switch (kind)
        {
            case "votes":
                SelectedSort = SortOptions.First(o => o.Value == "votes");
                title = "Most voted";
                break;
            case "trending":
                SelectedSort = SortOptions.First(o => o.Value == "clicktrend");
                title = "Trending now";
                break;
            case "random":
                SelectedSort = SortOptions.First(o => o.Value == "random");
                title = "Surprise me";
                break;
            case "hq":
                SelectedBitrate = BitrateOptions.First(o => o.Value == "256");
                title = "High quality (256 kbps +)";
                break;
            case "local":
                SelectedCountry = Countries.FirstOrDefault(c => c.Value == LocalCountryCode)
                                  ?? new FilterOption(LocalCountryName, LocalCountryCode);
                if (!Countries.Contains(SelectedCountry)) Countries.Insert(1, SelectedCountry!);
                title = LocalButtonText;
                break;
            default:
                title = "Popular stations";
                break;
        }
        return SearchAsync(append: false, title);
    }

    private Task GenreAsync(string genre)
    {
        ResetFilters();
        TagText = genre;
        return SearchAsync(append: false, $"Genre: {genre}");
    }

    public void RefreshLibraryMarks() => MarkInLibrary(Results);

    private void MarkInLibrary(IEnumerable<RbStation> items)
    {
        foreach (var r in items)
            r.InLibrary = _library.FindExisting(r.StationUuid, r.StreamUrl) != null;
    }

    private IList<RbStation> Targets(RbStation? row)
    {
        if (row != null)
            return _selectedResults.Count > 1 && _selectedResults.Contains(row) ? _selectedResults : new[] { row };
        if (_selectedResults.Count > 0) return _selectedResults;
        return _selectedResult != null ? new[] { _selectedResult } : Array.Empty<RbStation>();
    }

    // ------------------------------------------------------------------ actions

    private void Preview(RbStation? result)
    {
        if (result == null) return;
        Station Resolve(RbStation r) => _library.FindExisting(r.StationUuid, r.StreamUrl) ?? r.ToStation();
        var queue = Results.Select(Resolve).ToList();
        var station = queue.FirstOrDefault(s => s.RadioBrowserId == result.StationUuid) ?? Resolve(result);
        _player.Play(station, queue);
    }

    private void AddStations(IList<RbStation> items, StationList? list = null)
    {
        if (items.Count == 0) return;
        var toAdd = items.Select(r => r.ToStation()).ToList();
        int added = _library.AddStations(toAdd, list);

        // If the playing preview was just saved, point the player at the library copy.
        if (_player.CurrentStation is { } current && !_library.IsInLibrary(current))
        {
            var saved = _library.FindExisting(current.RadioBrowserId, current.StreamUrl);
            if (saved != null) _player.ReplaceCurrentStation(saved);
        }
        MarkInLibrary(Results);
        Status = added == 0
            ? (items.Count == 1 ? "That station is already in your library." : "Those stations are already in your library.")
            : $"Added {added:N0} station{(added == 1 ? "" : "s")} to your library" + (list != null ? $" and to \"{list.Name}\"." : ".");
    }

    private async Task VoteAsync(RbStation? result)
    {
        if (result == null) return;
        try
        {
            bool ok = await _directory.VoteAsync(result.StationUuid);
            Status = ok ? $"Thanks! Your vote for {result.DisplayName} was counted." : "The directory only accepts one vote per station every few minutes.";
        }
        catch (Exception ex)
        {
            Status = "Voting failed: " + ex.Message;
        }
    }

    private async Task AddTopAsync()
    {
        IsBusy = true;
        Status = "Downloading the 100 most popular stations…";
        try
        {
            var items = await _directory.SearchAsync(new StationQuery(), 0, 100);
            int added = _library.AddStations(items.Select(i => i.ToStation()));
            var local = await _directory.SearchAsync(new StationQuery { CountryCode = LocalCountryCode }, 0, 25);
            added += _library.AddStations(local.Select(i => i.ToStation()));
            MarkInLibrary(Results);
            Status = $"Added {added:N0} popular stations to your library. Open \"All stations\" to see them.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateBulkName()
    {
        var parts = new List<string>();
        var tag = _tagText.Trim();
        int paren = tag.LastIndexOf(" (", StringComparison.Ordinal);
        if (paren > 0) tag = tag[..paren];
        if (tag.Length > 0) parts.Add(CultureInfo.CurrentCulture.TextInfo.ToTitleCase(tag));
        if (_selectedCountry?.Value != null) parts.Add(StripCount(_selectedCountry.Display));
        if (_selectedLanguage?.Value != null) parts.Add(StripCount(_selectedLanguage.Display));
        BulkListName = parts.Count == 0 ? "Downloaded stations" : string.Join(" · ", parts);
    }

    private static string StripCount(string display)
    {
        int paren = display.LastIndexOf(" (", StringComparison.Ordinal);
        return paren > 0 ? display[..paren] : display;
    }

    private async Task BulkDownloadAsync()
    {
        var query = BuildQuery();
        int max = int.TryParse(SelectedBulkLimit.Value, out var m) ? m : 0;
        int expected = max;
        if (max == 0 && !query.HasFilters && _directorySize > 0) expected = _directorySize;

        if (max == 0 || max >= 5000)
        {
            var what = max == 0
                ? (query.HasFilters ? "every station matching your filters" : $"the entire directory (about {(_directorySize > 0 ? _directorySize.ToString("N0") : "50,000")} stations)")
                : $"up to {max:N0} stations";
            if (!Dialogs.Confirm($"Download {what} into your library?\n\nThis can take a minute. Stations you already have are skipped.", "Bulk download"))
                return;
        }

        var cts = new CancellationTokenSource();
        _bulkCts = cts;
        IsBulkRunning = true;
        BulkProgress = 0;
        BulkIndeterminate = expected == 0;
        BulkStatus = "Starting download…";
        StationList? target = BulkCreateList && !string.IsNullOrWhiteSpace(BulkListName) ? _library.GetOrCreateList(BulkListName) : null;

        int fetched = 0, added = 0, offset = 0;
        const int page = 2500;
        try
        {
            while (true)
            {
                int want = max == 0 ? page : Math.Min(page, max - fetched);
                if (want <= 0) break;
                var items = await _directory.SearchAsync(query, offset, want, cts.Token);
                if (items.Count == 0) break;
                offset += items.Count;
                fetched += items.Count;
                added += _library.AddStations(items.Select(i => i.ToStation()), target);
                if (expected > 0) BulkProgress = Math.Min(100, 100.0 * fetched / expected);
                BulkStatus = $"Downloaded {fetched:N0} stations · {added:N0} new";
                if (items.Count < want) break;
            }
            BulkProgress = 100;
            BulkIndeterminate = false;
            BulkStatus = $"Done! {added:N0} new stations added" +
                         (fetched > added ? $" ({fetched - added:N0} you already had)." : ".") +
                         (target != null ? $" They're also in the list \"{target.Name}\"." : "");
            MarkInLibrary(Results);
        }
        catch (OperationCanceledException)
        {
            BulkStatus = $"Stopped. {added:N0} new stations were added.";
        }
        catch (Exception ex)
        {
            BulkStatus = $"Download stopped: {ex.Message} ({added:N0} stations were added before that.)";
        }
        finally
        {
            BulkIndeterminate = false;
            IsBulkRunning = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
