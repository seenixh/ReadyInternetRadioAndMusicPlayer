using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>A station broadcasting near the user, as found in the directory.</summary>
public sealed class LocalStation : ObservableObject
{
    private Station _station;
    private bool _inLibrary;

    public LocalStation(Station source)
    {
        Source = source;
        _station = source;
    }

    /// <summary>The copy kept in the local stations cache.</summary>
    public Station Source { get; }

    /// <summary>What to play: the library's copy when the station is saved there, so favorites and history line up.</summary>
    public Station Station
    {
        get => _station;
        internal set
        {
            if (!Set(ref _station, value)) return;
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(FaviconUrl));
        }
    }

    public bool InLibrary { get => _inLibrary; internal set => Set(ref _inLibrary, value); }

    public double? DistanceKm { get; internal set; }
    public string LocationText { get; internal set; } = "";

    /// <summary>Its place in the list: the most listened-to stations come first.</summary>
    public int Rank { get; internal set; }

    public string Name => Station.Name;
    public string FaviconUrl => Station.FaviconUrl ?? "";
    public string TagsDisplay => Source.TagsDisplay;
    public string Quality => Source.Quality;
    public override string ToString() => Name;
}

/// <summary>
/// Finds the radio stations that broadcast near the user, in the Radio Browser directory, and keeps them as the
/// "Local stations" group. It uses the same area as Local weather: the stations within the chosen distance of the
/// user's location, plus those listed in their state, province or town. The list fills itself: it's searched when the
/// app starts if it's a few days old, and again whenever the area changes.
/// </summary>
public sealed class LocalStationsService : ObservableObject
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(3);
    private const int MaxStations = 300;

    private readonly RadioBrowserClient _directory;
    private readonly LibraryService _library;
    private readonly WeatherService _weather;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _areaDelay;

    private List<Station> _found = new();
    private DateTime? _updated;
    private string? _searchedArea;
    private string? _shownArea;
    private List<LocalStation> _items = new();
    private bool _isSearching;
    private string? _error;
    private Task? _refreshTask;

    public LocalStationsService(RadioBrowserClient directory, LibraryService library, WeatherService weather, SettingsService settings)
    {
        _directory = directory;
        _library = library;
        _weather = weather;
        _settings = settings;
        _library.StationsChanged += (_, _) => MatchLibrary();
        // A new area means new local stations (wait a moment: the area is saved a field at a time)
        _areaDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _areaDelay.Tick += (_, _) =>
        {
            _areaDelay.Stop();
            if (AreaKey != _searchedArea) _ = RefreshAsync();
        };
        _weather.Changed += (_, _) =>
        {
            var area = AreaKey;
            if (area == _shownArea) return;
            // Show what's known for the new area (perhaps found before), and search if it wasn't
            Reclassify();
            if (area == _searchedArea) return;
            _areaDelay.Stop();
            _areaDelay.Start();
        };
    }

    /// <summary>The list changed.</summary>
    public event EventHandler? Changed;

    private WeatherSettings Area => _settings.Current.Weather;

    /// <summary>The user has said where they are (a location, a state or a town), so "local" means something.</summary>
    public bool HasArea => _weather.HasLocalArea;

    public IReadOnlyList<LocalStation> Items => _items;
    public IReadOnlyList<Station> BandStations => _items.Select(i => i.Station).ToList();
    public bool HasSearched => _updated != null;

    public bool IsSearching
    {
        get => _isSearching;
        private set { if (Set(ref _isSearching, value)) OnPropertyChanged(nameof(Status)); }
    }

    public string Status
    {
        get
        {
            if (_isSearching) return "Looking for stations near you…";
            if (_error != null) return _error;
            if (!HasArea) return "Set your area to find the stations near you.";
            if (_updated == null) return "Not searched yet.";
            return $"{_items.Count:N0} station{(_items.Count == 1 ? "" : "s")} {PlaceText} · updated {RelativeTimeConverter.Describe(_updated.Value)}";
        }
    }

    /// <summary>Where the stations are, for the radio: "near Portland", "near you", "in Oregon".</summary>
    public string PlaceText =>
        !string.IsNullOrWhiteSpace(Area.Town) ? "near " + Area.Town!.Trim()
        : _weather.HasCoordinates ? "near you"
        : !string.IsNullOrWhiteSpace(Area.State) ? "in " + Area.State!.Trim()
        : "in " + _weather.CountryName;

    /// <summary>What the list holds, in words.</summary>
    public string ScopeText
    {
        get
        {
            var parts = new List<string>();
            if (_weather.HasCoordinates) parts.Add($"within {WeatherService.FormatDistance(Area.RadiusKm)} of your location");
            var named = string.Join(" and ", new[] { Area.Town, Area.State }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()));
            if (named.Length > 0) parts.Add((parts.Count > 0 ? "or listed in " : "listed in ") + named);
            return parts.Count == 0 ? "" : "Stations " + string.Join(", ", parts) + ", the most listened-to first.";
        }
    }

    /// <summary>A local station by id, for resuming one that isn't in the library.</summary>
    public Station? Find(string id) => _items.FirstOrDefault(i => i.Station.Id == id || i.Source.Id == id)?.Station;

    /// <summary>The area the list was searched for, so a change of area can be noticed.</summary>
    private string AreaKey => string.Join("|", _weather.CountryCode, Area.State?.Trim().ToLowerInvariant(), Area.Town?.Trim().ToLowerInvariant(),
        Area.RadiusKm.ToString(CultureInfo.InvariantCulture),
        Area.Latitude?.ToString("0.0", CultureInfo.InvariantCulture), Area.Longitude?.ToString("0.0", CultureInfo.InvariantCulture));

    // ------------------------------------------------------------------ loading and searching

    private sealed class Cache
    {
        public DateTime? Updated { get; set; }
        public string? Area { get; set; }
        public List<Station> Stations { get; set; } = new();
    }

    public void Load()
    {
        var cache = JsonStore.Load<Cache>(AppPaths.LocalStationsFile);
        if (cache != null)
        {
            _found = cache.Stations.Where(s => !string.IsNullOrWhiteSpace(s.StreamUrl)).ToList();
            _updated = cache.Updated;
            _searchedArea = cache.Area;
        }
        Reclassify();
    }

    private void SaveCache()
    {
        var cache = new Cache { Updated = _updated, Area = _searchedArea, Stations = _found.ToList() };
        Task.Run(() =>
        {
            try { JsonStore.Save(AppPaths.LocalStationsFile, cache); }
            catch (Exception ex) { Log.Error("Saving local stations failed", ex); }
        });
    }

    /// <summary>Searches if the list is missing, a few days old, or was found for a different area.</summary>
    public Task EnsureFreshAsync()
    {
        if (!HasArea) return Task.CompletedTask;
        if (_updated != null && DateTime.Now - _updated.Value < MaxAge && AreaKey == _searchedArea) return Task.CompletedTask;
        return RefreshAsync();
    }

    public Task RefreshAsync()
    {
        if (_refreshTask is { IsCompleted: false }) return _refreshTask;
        _refreshTask = RefreshCoreAsync();
        return _refreshTask;
    }

    /// <summary>The directory searches for the user's area. Each is a separate API call.</summary>
    private List<string> Searches()
    {
        var a = Area;
        string country = Uri.EscapeDataString(_weather.CountryCode);
        const string order = "&order=clickcount&reverse=true";
        var list = new List<string>();
        if (_weather.HasCoordinates)
            list.Add(FormattableString.Invariant(
                $"geo_lat={a.Latitude!.Value:0.0}&geo_long={a.Longitude!.Value:0.0}&geo_distance={Math.Max(10, a.RadiusKm) * 1000:0}&limit=500{order}"));
        if (!string.IsNullOrWhiteSpace(a.State))
        {
            list.Add($"countrycode={country}&state={Uri.EscapeDataString(a.State!.Trim())}&limit=500{order}");
            // US, Canadian and Australian stations often give just the postal code ("Dallas, TX")
            if (Regions.Find(_weather.CountryCode, a.State) is { } sub && !sub.Code.Equals(a.State!.Trim(), StringComparison.OrdinalIgnoreCase))
                list.Add($"countrycode={country}&state={Uri.EscapeDataString(sub.Code)}&limit=500{order}");
        }
        if (!string.IsNullOrWhiteSpace(a.Town) && a.Town!.Trim().Length >= 3)
        {
            var town = Uri.EscapeDataString(a.Town.Trim());
            list.Add($"countrycode={country}&state={town}&limit=300{order}");
            list.Add($"countrycode={country}&name={town}&limit=300{order}");
        }
        return list;
    }

    private async Task RefreshCoreAsync()
    {
        var searches = Searches();
        string area = AreaKey;
        if (searches.Count == 0)
        {
            _found = new List<Station>();
            _updated = null;
            _searchedArea = area;
            SaveCache();
            Reclassify();
            return;
        }

        IsSearching = true;
        _error = null;
        RaiseAll();
        try
        {
            int failures = 0;
            var results = await Task.WhenAll(searches.Select(async q =>
            {
                try { return await _directory.SearchRawAsync(q); }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failures);
                    Log.Error("Local station search failed", ex);
                    return new List<RbStation>();
                }
            }));
            if (failures == searches.Count)
            {
                _error = "Couldn't reach the station directory. Check your internet connection and try again.";
                return;
            }

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var previous = _found.Where(s => s.RadioBrowserId != null)
                                 .GroupBy(s => s.RadioBrowserId!, StringComparer.OrdinalIgnoreCase)
                                 .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var found = new List<Station>();
            // The most listened-to first, whichever search found them
            foreach (var r in results.SelectMany(x => x).OrderByDescending(r => r.ClickCount).ThenByDescending(r => r.Votes))
            {
                if (string.IsNullOrWhiteSpace(r.StreamUrl)) continue;
                if (!seenIds.Add(r.StationUuid) || !seenUrls.Add(LibraryService.NormalizeUrl(r.StreamUrl))) continue;
                var fresh = r.ToStation();
                if (!IsLocal(fresh, out _)) continue;
                // Keep the old object (and its id) so a station that's playing stays the same instance
                if (previous.TryGetValue(r.StationUuid, out var old))
                {
                    old.Name = fresh.Name;
                    old.StreamUrl = fresh.StreamUrl;
                    old.Tags = fresh.Tags;
                    old.State = fresh.State;
                    old.Latitude = fresh.Latitude;
                    old.Longitude = fresh.Longitude;
                    old.FaviconUrl = fresh.FaviconUrl;
                    old.Homepage = fresh.Homepage;
                    old.Codec = fresh.Codec;
                    old.Bitrate = fresh.Bitrate;
                    found.Add(old);
                }
                else
                {
                    found.Add(fresh);
                }
                if (found.Count >= MaxStations) break;
            }

            _found = found;
            _updated = DateTime.Now;
            _searchedArea = area;
            SaveCache();
            Log.Info($"Local station search found {found.Count} stations");
        }
        catch (Exception ex)
        {
            Log.Error("Local station search failed", ex);
            _error = "The search for local stations failed: " + ex.Message;
        }
        finally
        {
            IsSearching = false;
            Reclassify();
        }
    }

    // ------------------------------------------------------------------ which stations are local

    /// <summary>
    /// Whether a station is in the user's area: within the distance of their location when both positions are known,
    /// otherwise listed in their state or town.
    /// </summary>
    private bool IsLocal(Station s, out double? distance)
    {
        var a = Area;
        distance = null;
        string country = _weather.CountryCode;
        if (_weather.HasCoordinates && s.Latitude is { } lat && s.Longitude is { } lon)
        {
            distance = WeatherService.DistanceKm(a.Latitude!.Value, a.Longitude!.Value, lat, lon);
            return distance <= Math.Max(10, a.RadiusKm);
        }
        if (!string.Equals(s.CountryCode, country, StringComparison.OrdinalIgnoreCase)) return false;
        string text = $"{s.Name} | {s.State}";
        if (!string.IsNullOrWhiteSpace(a.State))
        {
            if (Regions.Find(country, a.State) is { } sub ? Regions.Mentions(sub, s.State, s.Name) : WholeWord(a.State!).IsMatch(s.State ?? ""))
                return true;
        }
        return !string.IsNullOrWhiteSpace(a.Town) && a.Town!.Trim().Length >= 3 && WholeWord(a.Town!).IsMatch(text);
    }

    private void Reclassify()
    {
        _shownArea = AreaKey;
        var items = new List<LocalStation>();
        // Only what was found for the area that's set now
        if (AreaKey == _searchedArea && HasArea)
        {
            foreach (var s in _found)
            {
                if (!IsLocal(s, out var distance)) continue;
                var item = new LocalStation(s) { DistanceKm = distance, Rank = items.Count };
                string place = !string.IsNullOrWhiteSpace(s.State) ? s.State!.Trim() : "";
                item.LocationText = distance is { } d ? (place.Length > 0 ? place + " · " : "") + WeatherService.FormatDistance(d) + " away"
                    : place.Length > 0 ? place : "Your area";
                items.Add(item);
            }
        }
        _items = items;
        MatchLibrary(raise: false);
        RaiseAll();
    }

    private void MatchLibrary(bool raise = true)
    {
        foreach (var i in _items)
        {
            var saved = _library.FindExisting(i.Source.RadioBrowserId, i.Source.StreamUrl);
            i.Station = saved ?? i.Source;
            i.InLibrary = saved != null;
        }
        if (raise) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(HasArea));
        OnPropertyChanged(nameof(PlaceText));
        OnPropertyChanged(nameof(ScopeText));
        OnPropertyChanged(nameof(HasSearched));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Regex WholeWord(string text) =>
        new($@"(?<![\p{{L}}]){Regex.Escape(text.Trim())}(?![\p{{L}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
