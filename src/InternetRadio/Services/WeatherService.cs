using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using Geo = global::Windows.Devices.Geolocation;

namespace InternetRadio.Services;

public enum WeatherLocality { Local, Nationwide, Country, Abroad }

/// <summary>A weather station found in the directory, with how it relates to the user's area.</summary>
public sealed class WeatherStation : ObservableObject
{
    private Station _station;
    private bool _inLibrary;

    public WeatherStation(Station source, bool dedicated)
    {
        Source = source;
        _station = source;
        IsDedicated = dedicated;
    }

    /// <summary>The copy kept in the weather cache.</summary>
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

    /// <summary>A dedicated weather service (NOAA Weather Radio, weather channels) rather than a station that also does weather.</summary>
    public bool IsDedicated { get; }

    public WeatherLocality Locality { get; internal set; }
    public double? DistanceKm { get; internal set; }
    public string LocationText { get; internal set; } = "";

    public bool InLibrary { get => _inLibrary; internal set => Set(ref _inLibrary, value); }

    public string KindText => IsDedicated ? "Weather radio" : "News & weather";
    public string Name => Station.Name;
    public string FaviconUrl => Station.FaviconUrl ?? "";
    public string TagsDisplay => Source.TagsDisplay;
    public override string ToString() => Name;
    public string Quality => Source.Quality;
}

/// <summary>
/// Finds weather stations (NOAA Weather Radio and similar services, plus stations that carry local weather)
/// in the Radio Browser directory and sorts them by how close they are to the user.
/// The directory has few enough of them that one set of keyword searches covers the whole world, so changing
/// the area only re-sorts what's already known; the search itself is repeated every few days.
/// </summary>
public sealed class WeatherService : ObservableObject
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(3);

    /// <summary>Directory searches that together find the weather stations. Each is a separate API call.</summary>
    private static readonly string[] Searches =
    {
        "tag=weather", "tag=noaa", "tag=nws", "tag=skywarn", "tag=wx&tagExact=true", "tag=meteo", "tag=wetter", "tag=weer",
        "tag=" + Uri.EscapeDataString("väder"), "tag=" + Uri.EscapeDataString("météo"),
        "name=weather", "name=noaa", "name=nws", "name=nwr", "name=skywarn", "name=meteo", "name=wetter",
        "name=" + Uri.EscapeDataString("météo"),
    };

    private static readonly Regex NameKeyword = new(
        @"(?<![\p{L}])(weather|noaa)|(?<![\p{L}])(skywarn|meteo|météo|wetter|väder|weer)(?![\p{L}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TagKeyword = new(
        @"(?<![\p{L}])(weather|noaa)|(?<![\p{L}])(skywarn|meteo|météo|wetter|väder|weer)(?![\p{L}])|^wx$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// National Weather Service abbreviations. Only trusted for US stations: elsewhere "NWS" usually means news
    /// (VRT NWS in Belgium, for example).
    /// </summary>
    private static readonly Regex UsKeyword = new(@"(?<![\p{L}])(nws|nwr)(?![\p{L}])", RegexOptions.IgnoreCase);

    private static readonly HashSet<string> UsCountries = new(StringComparer.OrdinalIgnoreCase) { "US", "PR", "GU", "VI", "AS", "MP" };

    /// <summary>Songs and bands with "weather" in the name, not weather services.</summary>
    private static readonly Regex NotWeather = new(
        @"weather report|stormy weather|weather girls|under the weather|whatever the weather|weather channel tribute",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex LocalTransmitter = new(@"(?<![\p{L}])(noaa|nwr|nws)(?![\p{L}])", RegexOptions.IgnoreCase);

    private static readonly HashSet<string> DedicatedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "noaa", "noaa weather radio", "weather radio", "weatherradio", "nws", "nwr", "skywarn", "wx", "weather alerts", "weather alert",
        "national weather service", "weather service",
    };

    private readonly RadioBrowserClient _directory;
    private readonly LibraryService _library;
    private readonly SettingsService _settings;
    private readonly HttpClient _http;

    private List<Station> _found = new();
    private DateTime? _updated;
    private List<WeatherStation> _all = new();
    private List<WeatherStation> _visible = new();
    private bool _isSearching;
    private bool _isLocating;
    private string? _error;
    private Task? _refreshTask;

    public WeatherService(RadioBrowserClient directory, LibraryService library, SettingsService settings, HttpClient http)
    {
        _directory = directory;
        _library = library;
        _settings = settings;
        _http = http;
        // 160 km was the old default: in miles that's 99, so make it the 100 miles it was meant to be
        if (UsesMiles && Area.RadiusKm == 160) Area.RadiusKm = 161;
        _library.StationsChanged += (_, _) => MatchLibrary();
    }

    /// <summary>The list or the area changed.</summary>
    public event EventHandler? Changed;

    public WeatherSettings Area => _settings.Current.Weather;

    public string CountryCode => string.IsNullOrWhiteSpace(Area.CountryCode)
        ? RegionInfo.CurrentRegion.TwoLetterISORegionName
        : Area.CountryCode!.ToUpperInvariant();

    public string CountryName => Regions.CountryName(CountryCode);
    public bool HasCoordinates => Area.Latitude != null && Area.Longitude != null;

    /// <summary>The shortest and longest distance the user can choose: 20 and 150 miles.</summary>
    public const int MinRadiusKm = 32, MaxRadiusKm = 241;

    /// <summary>How far to look for local stations, within the limits.</summary>
    public int RadiusKm => Math.Clamp(Area.RadiusKm, MinRadiusKm, MaxRadiusKm);

    /// <summary>What the distance is measured from: "ZIP code 07666" or "your location".</summary>
    public string CenterText => HasCoordinates && !string.IsNullOrWhiteSpace(Area.PostalCode)
        ? $"{PostalLabel(CountryCode)} {Area.PostalCode}"
        : "your location";
    public bool HasLocalArea => HasCoordinates || !string.IsNullOrWhiteSpace(Area.State) || !string.IsNullOrWhiteSpace(Area.Town);
    public static bool UsesMiles => !RegionInfo.CurrentRegion.IsMetric;

    public IReadOnlyList<WeatherStation> All => _all;

    /// <summary>The stations for the chosen scope (what the WX band plays).</summary>
    public IReadOnlyList<WeatherStation> Visible => _visible;

    public int LocalCount { get; private set; }
    public int CountryCount { get; private set; }
    public int AllCount => _all.Count;

    /// <summary>The scope actually shown: "Near me" falls back to the whole country when nothing local is known.</summary>
    public string EffectiveScope { get; private set; } = "local";

    public bool IsFallback => Area.Scope == "local" && EffectiveScope != "local";
    public bool HasSearched => _updated != null;

    public bool IsSearching
    {
        get => _isSearching;
        private set { if (Set(ref _isSearching, value)) OnPropertyChanged(nameof(Status)); }
    }

    public bool IsLocating { get => _isLocating; private set => Set(ref _isLocating, value); }

    public string Status
    {
        get
        {
            if (_isSearching) return "Searching the directory for weather stations…";
            if (_error != null) return _error;
            if (_updated == null) return "Not searched yet.";
            string when = RelativeTimeConverter.Describe(_updated.Value);
            return $"{_all.Count:N0} weather stations known worldwide · updated {when}";
        }
    }

    public string AreaText
    {
        get
        {
            var place = string.Join(", ", new[] { Area.Town, Area.State, CountryName }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (HasCoordinates) return $"{place} · within {FormatDistance(RadiusKm)} of {CenterText}";
            if (!string.IsNullOrWhiteSpace(Area.State) || !string.IsNullOrWhiteSpace(Area.Town)) return place;
            return $"{CountryName} (choose your state or use your location for local stations)";
        }
    }

    public IReadOnlyList<Station> BandStations => _visible.Select(w => w.Station).ToList();

    /// <summary>A weather station by id, for resuming one that isn't in the library.</summary>
    public Station? Find(string id) =>
        _all.FirstOrDefault(w => w.Station.Id == id || w.Source.Id == id)?.Station;

    public static string FormatDistance(double km) => UsesMiles
        ? $"{Math.Round(km / 1.609344):N0} mi"
        : $"{Math.Round(km):N0} km";

    // ------------------------------------------------------------------ loading and searching

    private sealed class Cache
    {
        public DateTime? Updated { get; set; }
        public List<Station> Stations { get; set; } = new();
    }

    public void Load()
    {
        var cache = JsonStore.Load<Cache>(AppPaths.WeatherFile);
        if (cache != null)
        {
            _found = cache.Stations.Where(s => !string.IsNullOrWhiteSpace(s.StreamUrl) &&
                                               IsWeatherRelated(s.Name, s.Tags, s.CountryCode, out _)).ToList();
            _updated = cache.Updated;
        }
        Reclassify();
    }

    private void SaveCache()
    {
        var cache = new Cache { Updated = _updated, Stations = _found.ToList() };
        Task.Run(() =>
        {
            try { JsonStore.Save(AppPaths.WeatherFile, cache); }
            catch (Exception ex) { Log.Error("Saving weather stations failed", ex); }
        });
    }

    /// <summary>Searches if the list is missing or a few days old.</summary>
    public Task EnsureFreshAsync()
    {
        if (_updated != null && DateTime.Now - _updated.Value < MaxAge && _found.Count > 0) return Task.CompletedTask;
        return RefreshAsync();
    }

    public Task RefreshAsync()
    {
        if (_refreshTask is { IsCompleted: false }) return _refreshTask;
        _refreshTask = RefreshCoreAsync();
        return _refreshTask;
    }

    private async Task RefreshCoreAsync()
    {
        IsSearching = true;
        _error = null;
        RaiseAll();
        try
        {
            var gate = new SemaphoreSlim(4);
            int failures = 0;
            var tasks = Searches.Select(async q =>
            {
                await gate.WaitAsync();
                try { return await _directory.SearchRawAsync(q + "&limit=500&order=clickcount&reverse=true"); }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failures);
                    Log.Error($"Weather search '{q}' failed", ex);
                    return new List<RbStation>();
                }
                finally { gate.Release(); }
            }).ToList();
            var results = await Task.WhenAll(tasks);

            if (failures == Searches.Length)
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
            foreach (var r in results.SelectMany(x => x))
            {
                if (string.IsNullOrWhiteSpace(r.StreamUrl) || !IsWeatherRelated(r.Name, r.Tags, r.CountryCode, out _)) continue;
                if (!seenIds.Add(r.StationUuid) || !seenUrls.Add(LibraryService.NormalizeUrl(r.StreamUrl))) continue;
                var fresh = r.ToStation();
                // Keep the old object (and its id) so a station that's playing stays the same instance.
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
            }

            _found = found;
            _updated = DateTime.Now;
            SaveCache();
            Log.Info($"Weather search found {found.Count} stations");
        }
        catch (Exception ex)
        {
            Log.Error("Weather search failed", ex);
            _error = "The weather station search failed: " + ex.Message;
        }
        finally
        {
            IsSearching = false;
            Reclassify();
        }
    }

    // ------------------------------------------------------------------ area

    public void SetArea(string? countryCode, string? state, string? town, int radiusKm, bool keepCoordinates)
    {
        var a = Area;
        var newCountry = string.IsNullOrWhiteSpace(countryCode) ? null : countryCode.Trim().ToUpperInvariant();
        bool countryChanged = !string.Equals(newCountry ?? RegionInfo.CurrentRegion.TwoLetterISORegionName, CountryCode, StringComparison.OrdinalIgnoreCase);
        a.CountryCode = newCountry;
        a.State = string.IsNullOrWhiteSpace(state) ? null : state.Trim();
        a.Town = string.IsNullOrWhiteSpace(town) ? null : town.Trim();
        a.RadiusKm = Math.Clamp(radiusKm, MinRadiusKm, MaxRadiusKm);
        if (!keepCoordinates || countryChanged)
        {
            a.Latitude = null;
            a.Longitude = null;
            a.PostalCode = null;
        }
        _settings.Save();
        Reclassify();
    }

    public void SetScope(string scope)
    {
        if (scope is not ("local" or "country" or "all") || Area.Scope == scope) return;
        Area.Scope = scope;
        _settings.Save();
        Reclassify();
    }

    /// <summary>
    /// Asks Windows where this PC is, keeps it rounded to about 10 km, and works out the country and state from
    /// the stations that broadcast nearby. Returns a message for the user when it can't.
    /// </summary>
    public async Task<string?> UseDeviceLocationAsync()
    {
        if (IsLocating) return null;
        IsLocating = true;
        try
        {
            var access = await Geo.Geolocator.RequestAccessAsync().AsTask();
            if (access != Geo.GeolocationAccessStatus.Allowed)
                return "Windows isn't sharing your location with apps. Turn on Location and \"Let desktop apps access your location\" in Windows Settings, or choose your area by hand.";

            var locator = new Geo.Geolocator { DesiredAccuracy = Geo.PositionAccuracy.Default };
            var position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(20)).AsTask();
            double lat = Math.Round(position.Coordinate.Point.Position.Latitude, 1);
            double lon = Math.Round(position.Coordinate.Point.Position.Longitude, 1);

            var (country, state) = await GuessRegionAsync(lat, lon);
            var a = Area;
            a.Latitude = lat;
            a.Longitude = lon;
            a.PostalCode = null;
            if (country != null) a.CountryCode = country;
            if (state != null) a.State = state;
            if (country != null || state != null) a.Town = null;
            _settings.Save();
            Reclassify();
            _ = EnsureFreshAsync();
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return "Windows didn't allow access to your location. You can turn it on in Windows Settings, or choose your area by hand.";
        }
        catch (Exception ex)
        {
            Log.Error("Getting the device location failed", ex);
            return "Couldn't get your location (" + ex.Message.Trim() + "). Choose your area by hand instead.";
        }
        finally
        {
            IsLocating = false;
        }
    }

    public void ForgetCoordinates()
    {
        Area.Latitude = null;
        Area.Longitude = null;
        Area.PostalCode = null;
        _settings.Save();
        Reclassify();
    }

    // ------------------------------------------------------------------ ZIP and postal codes

    /// <summary>A place found from a ZIP or postal code.</summary>
    public sealed record PostalPlace(string Code, double Latitude, double Longitude, string? State, string? Town);

    /// <summary>The countries whose postal codes the lookup service knows.</summary>
    private static readonly HashSet<string> PostalCountries = new(StringComparer.OrdinalIgnoreCase)
    {
        "AD", "AR", "AS", "AT", "AU", "BD", "BE", "BG", "BR", "CA", "CH", "CZ", "DE", "DK", "DO", "ES", "FI", "FO", "FR", "GB",
        "GF", "GG", "GL", "GP", "GT", "GU", "GY", "HR", "HU", "IM", "IN", "IS", "IT", "JE", "JP", "LI", "LK", "LT", "LU", "MC",
        "MD", "MH", "MK", "MP", "MQ", "MX", "MY", "NL", "NO", "NZ", "PH", "PK", "PL", "PM", "PR", "PT", "RE", "RU", "SE", "SI",
        "SJ", "SK", "SM", "TH", "TR", "US", "VA", "VI", "YT", "ZA",
    };

    public static bool HasPostalCodes(string? countryCode) => countryCode != null && PostalCountries.Contains(countryCode);

    /// <summary>"ZIP code" in the US, "postal code" elsewhere.</summary>
    public static string PostalLabel(string? countryCode) =>
        string.Equals(countryCode, "US", StringComparison.OrdinalIgnoreCase) ? "ZIP code" : "postal code";

    /// <summary>
    /// Finds where a ZIP or postal code is, with the free Zippopotam.us service (only the code and country are sent).
    /// Returns the place, or a message for the user when it can't be found.
    /// </summary>
    public async Task<(PostalPlace? Place, string? Problem)> LookUpPostalCodeAsync(string countryCode, string code)
    {
        string label = PostalLabel(countryCode);
        code = Regex.Replace(code.Trim().ToUpperInvariant(), @"\s+", " ");
        if (string.Equals(countryCode, "US", StringComparison.OrdinalIgnoreCase))
        {
            var m = Regex.Match(code, @"^(\d{5})(?:\s*-?\s*\d{4})?$");
            if (!m.Success) return (null, "A ZIP code has 5 digits, like 10001.");
            code = m.Groups[1].Value;
        }
        if (code.Length == 0) return (null, $"Type a {label}.");

        // The service knows only the first part of some codes: "SW1A" of "SW1A 1AA", "M5V" of "M5V 3L9"
        var tries = new List<string> { code };
        if (code.Contains(' ')) tries.Add(code[..code.IndexOf(' ')]);
        else if (string.Equals(countryCode, "CA", StringComparison.OrdinalIgnoreCase) && code.Length > 3) tries.Add(code[..3]);

        foreach (var attempt in tries.Distinct())
        {
            string url = $"https://api.zippopotam.us/{Uri.EscapeDataString(countryCode.ToLowerInvariant())}/{Uri.EscapeDataString(attempt)}";
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var response = await _http.GetAsync(url, cts.Token);
                if (response.StatusCode == HttpStatusCode.NotFound) continue;
                if (!response.IsSuccessStatusCode)
                    return (null, $"Couldn't look up the {label}: the lookup service answered {(int)response.StatusCode}. Try again later, or choose your state and town instead.");
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cts.Token));
                var places = doc.RootElement.TryGetProperty("places", out var p) && p.ValueKind == JsonValueKind.Array
                    ? p.EnumerateArray().ToList() : new List<JsonElement>();
                var points = places.Select(pl => (Lat: Number(pl, "latitude"), Lon: Number(pl, "longitude")))
                                   .Where(x => x.Lat != null && x.Lon != null).ToList();
                if (points.Count == 0) continue;
                string? state = places.Select(pl => Text(pl, "state")).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                string? town = places.Select(pl => Text(pl, "place name")).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                // "Downtown Toronto (CN Tower / King and Spadina / …)" is just Downtown Toronto
                if (town != null && town.IndexOf(" (", StringComparison.Ordinal) is > 0 and var cut) town = town[..cut];
                // A code that covers several places: the middle of them
                return (new PostalPlace(code, points.Average(x => x.Lat!.Value), points.Average(x => x.Lon!.Value),
                    Regions.Normalize(countryCode, state) ?? state?.Trim(), town?.Trim()), null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                Log.Error("Looking up a postal code failed", ex);
                return (null, $"Couldn't look up the {label}. Check your internet connection, or choose your state and town instead.");
            }
        }
        return (null, $"Couldn't find {label} {code} in {Regions.CountryName(countryCode)}. Check it, or choose your state and town instead.");

        static double? Number(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && double.TryParse(v.ValueKind == JsonValueKind.Number ? v.GetRawText() : v.GetString(),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

        static string? Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    /// <summary>
    /// Sets the area from a ZIP or postal code: its position (rounded to about 10 km, like a location from Windows) and
    /// its state, and its town unless the user gave one.
    /// </summary>
    public void SetPostalArea(string countryCode, PostalPlace place, string? town, int radiusKm)
    {
        var a = Area;
        a.CountryCode = countryCode.ToUpperInvariant();
        a.PostalCode = place.Code;
        a.Latitude = Math.Round(place.Latitude, 1);
        a.Longitude = Math.Round(place.Longitude, 1);
        if (!string.IsNullOrWhiteSpace(place.State)) a.State = place.State;
        a.Town = !string.IsNullOrWhiteSpace(town) ? town.Trim() : place.Town;
        a.RadiusKm = Math.Clamp(radiusKm, MinRadiusKm, MaxRadiusKm);
        _settings.Save();
        Reclassify();
    }

    /// <summary>Country and state of the stations closest to a point: no separate map service needed.</summary>
    private async Task<(string? Country, string? State)> GuessRegionAsync(double lat, double lon)
    {
        foreach (var radius in new[] { 60.0, 200.0 })
        {
            List<RbStation> nearby;
            try { nearby = await _directory.NearbyAsync(lat, lon, radius, 300); }
            catch (Exception ex)
            {
                Log.Error("Nearby station lookup failed", ex);
                return (null, null);
            }
            var located = nearby.Where(r => r.GeoLat != null && r.GeoLong != null && !string.IsNullOrWhiteSpace(r.CountryCode))
                                .OrderBy(r => DistanceKm(lat, lon, r.GeoLat!.Value, r.GeoLong!.Value))
                                .Take(60)
                                .ToList();
            if (located.Count == 0) continue;

            string country = located.GroupBy(r => r.CountryCode!.ToUpperInvariant())
                                    .OrderByDescending(g => g.Count()).First().Key;
            string? state = located.Where(r => string.Equals(r.CountryCode, country, StringComparison.OrdinalIgnoreCase))
                                   .Take(25)
                                   .Select(r => Regions.Normalize(country, r.State))
                                   .OfType<string>()
                                   .GroupBy(s => s, StringComparer.OrdinalIgnoreCase)
                                   .OrderByDescending(g => g.Count())
                                   .Select(g => g.Key)
                                   .FirstOrDefault();
            return (country, state);
        }
        return (null, null);
    }

    // ------------------------------------------------------------------ classification

    /// <summary>Whether a station is about weather, and whether it's a dedicated weather service.</summary>
    public static bool IsWeatherRelated(string? name, string? tags, string? countryCode, out bool dedicated)
    {
        dedicated = false;
        name ??= "";
        bool us = string.IsNullOrEmpty(countryCode) || UsCountries.Contains(countryCode);
        var tagList = Station.SplitTags(tags).Where(t => us || !UsKeyword.IsMatch(t)).ToList();
        if (NotWeather.IsMatch(name) || tagList.Any(t => NotWeather.IsMatch(t))) return false;

        bool nameHit = NameKeyword.IsMatch(name) || (us && UsKeyword.IsMatch(name));
        bool tagHit = tagList.Any(t => TagKeyword.IsMatch(t) || UsKeyword.IsMatch(t));
        if (!nameHit && !tagHit) return false;

        dedicated = nameHit
                    || tagList.Any(t => DedicatedTags.Contains(t) || t.Contains("noaa", StringComparison.OrdinalIgnoreCase))
                    || (tagList.Count <= 2 && tagList.Any(t => t.Equals("weather", StringComparison.OrdinalIgnoreCase)));
        return true;
    }

    private void Reclassify()
    {
        var a = Area;
        string country = CountryCode;
        double radius = RadiusKm;
        var userState = Regions.Find(country, a.State);
        Regex? stateText = userState == null && !string.IsNullOrWhiteSpace(a.State) ? WholeWord(a.State!) : null;
        Regex? townText = !string.IsNullOrWhiteSpace(a.Town) && a.Town!.Trim().Length >= 3 ? WholeWord(a.Town!) : null;

        var items = new List<WeatherStation>();
        foreach (var s in _found)
        {
            IsWeatherRelated(s.Name, s.Tags, s.CountryCode, out bool dedicated);
            var w = new WeatherStation(s, dedicated);
            bool sameCountry = string.Equals(s.CountryCode, country, StringComparison.OrdinalIgnoreCase);
            string text = $"{s.Name} | {s.State}";

            double? distance = null;
            if (HasCoordinates && s.Latitude is { } slat && s.Longitude is { } slon)
                distance = DistanceKm(a.Latitude!.Value, a.Longitude!.Value, slat, slon);

            bool inUserArea = sameCountry && (
                (userState != null && Regions.Mentions(userState, s.State, s.Name)) ||
                (stateText != null && stateText.IsMatch(text)) ||
                (townText != null && townText.IsMatch(text)));

            if (distance != null)
                w.Locality = distance <= radius ? WeatherLocality.Local : sameCountry ? WeatherLocality.Country : WeatherLocality.Abroad;
            else if (inUserArea)
                w.Locality = WeatherLocality.Local;
            else if (!sameCountry)
                w.Locality = WeatherLocality.Abroad;
            else if (IsNationwide(s, country))
                w.Locality = WeatherLocality.Nationwide;
            else
                w.Locality = WeatherLocality.Country;

            w.DistanceKm = distance;
            w.LocationText = DescribeLocation(w, s);
            items.Add(w);
        }

        _all = items.OrderBy(w => w.Locality)
                    .ThenByDescending(w => w.IsDedicated)
                    .ThenBy(w => w.DistanceKm ?? double.MaxValue)
                    .ThenBy(w => w.Source.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

        LocalCount = _all.Count(w => w.Locality is WeatherLocality.Local or WeatherLocality.Nationwide);
        CountryCount = _all.Count(w => w.Locality != WeatherLocality.Abroad);
        EffectiveScope = a.Scope switch
        {
            "all" => "all",
            "country" => "country",
            _ => LocalCount > 0 || !HasSearched ? "local" : "country",
        };
        _visible = EffectiveScope switch
        {
            "all" => _all,
            "country" => _all.Where(w => w.Locality != WeatherLocality.Abroad).ToList(),
            _ => _all.Where(w => w.Locality is WeatherLocality.Local or WeatherLocality.Nationwide).ToList(),
        };
        MatchLibrary(raise: false);
        RaiseAll();
    }

    /// <summary>A same-country station with no location at all that isn't a local transmitter, e.g. a national weather channel.</summary>
    private static bool IsNationwide(Station s, string country)
    {
        if (!string.IsNullOrWhiteSpace(s.State) || s.Latitude != null) return false;
        if (LocalTransmitter.IsMatch(s.Name)) return false;
        if (Station.SplitTags(s.Tags).Any(t => t.Contains("local", StringComparison.OrdinalIgnoreCase))) return false;
        return !Regions.MentionsAny(country, s.Name);
    }

    private static string DescribeLocation(WeatherStation w, Station s)
    {
        string place = !string.IsNullOrWhiteSpace(s.State) ? s.State!.Trim() : "";
        switch (w.Locality)
        {
            case WeatherLocality.Nationwide:
                return "Nationwide";
            case WeatherLocality.Abroad:
                place = string.Join(", ", new[] { place, s.Country }.Where(p => !string.IsNullOrWhiteSpace(p)));
                break;
        }
        if (w.DistanceKm is { } d)
            return (place.Length > 0 ? place + " · " : "") + FormatDistance(d) + " away";
        if (place.Length > 0) return place;
        return w.Locality == WeatherLocality.Local ? "Your area" : "Location not listed";
    }

    private void MatchLibrary(bool raise = true)
    {
        foreach (var w in _all)
        {
            var saved = _library.FindExisting(w.Source.RadioBrowserId, w.Source.StreamUrl);
            w.Station = saved ?? w.Source;
            w.InLibrary = saved != null;
        }
        if (raise) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(All));
        OnPropertyChanged(nameof(Visible));
        OnPropertyChanged(nameof(LocalCount));
        OnPropertyChanged(nameof(CountryCount));
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(EffectiveScope));
        OnPropertyChanged(nameof(IsFallback));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(AreaText));
        OnPropertyChanged(nameof(CountryName));
        OnPropertyChanged(nameof(HasLocalArea));
        OnPropertyChanged(nameof(HasCoordinates));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Regex WholeWord(string text) =>
        new($@"(?<![\p{{L}}]){Regex.Escape(text.Trim())}(?![\p{{L}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371;
        double dLat = (lat2 - lat1) * Math.PI / 180, dLon = (lon2 - lon1) * Math.PI / 180;
        double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }
}

/// <summary>Countries, and states/provinces for the countries whose station data mixes names and postal codes.</summary>
public static class Regions
{
    public sealed record Subdivision(string Name, string Code);

    public sealed record CountryOption(string Code, string Name)
    {
        public override string ToString() => Name;
    }

    private static readonly Dictionary<string, Subdivision[]> Subdivisions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["US"] = Parse("Alabama:AL,Alaska:AK,Arizona:AZ,Arkansas:AR,California:CA,Colorado:CO,Connecticut:CT,Delaware:DE,District of Columbia:DC," +
                       "Florida:FL,Georgia:GA,Hawaii:HI,Idaho:ID,Illinois:IL,Indiana:IN,Iowa:IA,Kansas:KS,Kentucky:KY,Louisiana:LA,Maine:ME," +
                       "Maryland:MD,Massachusetts:MA,Michigan:MI,Minnesota:MN,Mississippi:MS,Missouri:MO,Montana:MT,Nebraska:NE,Nevada:NV," +
                       "New Hampshire:NH,New Jersey:NJ,New Mexico:NM,New York:NY,North Carolina:NC,North Dakota:ND,Ohio:OH,Oklahoma:OK,Oregon:OR," +
                       "Pennsylvania:PA,Puerto Rico:PR,Rhode Island:RI,South Carolina:SC,South Dakota:SD,Tennessee:TN,Texas:TX,Utah:UT,Vermont:VT," +
                       "Virginia:VA,Washington:WA,West Virginia:WV,Wisconsin:WI,Wyoming:WY"),
        ["CA"] = Parse("Alberta:AB,British Columbia:BC,Manitoba:MB,New Brunswick:NB,Newfoundland and Labrador:NL,Nova Scotia:NS,Ontario:ON," +
                       "Prince Edward Island:PE,Quebec:QC,Saskatchewan:SK,Northwest Territories:NT,Nunavut:NU,Yukon:YT"),
        ["AU"] = Parse("New South Wales:NSW,Victoria:VIC,Queensland:QLD,South Australia:SA,Western Australia:WA,Tasmania:TAS," +
                       "Australian Capital Territory:ACT,Northern Territory:NT"),
    };

    private static readonly Lazy<List<CountryOption>> CountryList = new(() =>
        CultureInfo.GetCultures(CultureTypes.SpecificCultures)
                   .Select(c => { try { return new RegionInfo(c.Name); } catch { return null; } })
                   .OfType<RegionInfo>()
                   .Where(r => r.TwoLetterISORegionName.Length == 2 && char.IsLetter(r.TwoLetterISORegionName[0]))
                   .GroupBy(r => r.TwoLetterISORegionName.ToUpperInvariant())
                   .Select(g => new CountryOption(g.Key, g.First().EnglishName))
                   .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                   .ToList());

    public static IReadOnlyList<CountryOption> Countries => CountryList.Value;

    public static string CountryName(string code) =>
        CountryList.Value.FirstOrDefault(c => c.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.Name ?? code;

    public static IReadOnlyList<Subdivision> For(string? countryCode) =>
        countryCode != null && Subdivisions.TryGetValue(countryCode, out var list) ? list : Array.Empty<Subdivision>();

    /// <summary>Looks up a state by name or postal code.</summary>
    public static Subdivision? Find(string? countryCode, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        return For(countryCode).FirstOrDefault(s => s.Name.Equals(t, StringComparison.OrdinalIgnoreCase) || s.Code.Equals(t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Turns directory text like "Dallas, Texas", "Indianapolis IN" or "TX" into a state name where possible.</summary>
    public static string? Normalize(string? countryCode, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var list = For(countryCode);
        if (list.Count == 0) return raw.Trim();
        if (Find(countryCode, raw) is { } exact) return exact.Name;
        return list.FirstOrDefault(s => Mentions(s, raw, null))?.Name;
    }

    /// <summary>Whether a station's state field or name points at this state.</summary>
    public static bool Mentions(Subdivision sub, string? stateField, string? name)
    {
        if (MentionsName(sub, stateField) || MentionsName(sub, name)) return true;
        // Postal codes only count in the state field, or after a comma in the name ("Peoria, IL"),
        // so words like "IN" or "OR" in a station name don't match.
        if (!string.IsNullOrEmpty(stateField) && Regex.IsMatch(stateField, $@"(?<![A-Za-z]){sub.Code}(?![A-Za-z])")) return true;
        return !string.IsNullOrEmpty(name) && Regex.IsMatch(name, $@",\s*{sub.Code}(?![A-Za-z])");
    }

    /// <summary>Whether a name mentions any state of the country (used to tell regional stations from national ones).</summary>
    public static bool MentionsAny(string countryCode, string? name) =>
        !string.IsNullOrEmpty(name) && For(countryCode).Any(s => Mentions(s, null, name));

    private static bool MentionsName(Subdivision sub, string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        // "Virginia" shouldn't match "West Virginia".
        string guard = sub.Name.Equals("Virginia", StringComparison.OrdinalIgnoreCase) ? @"(?<!west\s)" : "";
        return Regex.IsMatch(text, $@"{guard}(?<![\p{{L}}]){Regex.Escape(sub.Name)}(?![\p{{L}}])", RegexOptions.IgnoreCase);
    }

    private static Subdivision[] Parse(string spec) =>
        spec.Split(',').Select(p => p.Split(':')).Select(p => new Subdivision(p[0], p[1])).ToArray();
}
