using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>A station as returned by the Radio Browser directory (https://www.radio-browser.info).</summary>
public sealed class RbStation : ObservableObject
{
    private bool _inLibrary;

    [JsonPropertyName("stationuuid")] public string StationUuid { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("url_resolved")] public string? UrlResolved { get; set; }
    [JsonPropertyName("homepage")] public string? Homepage { get; set; }
    [JsonPropertyName("favicon")] public string? Favicon { get; set; }
    [JsonPropertyName("tags")] public string? Tags { get; set; }
    [JsonPropertyName("country")] public string? Country { get; set; }
    [JsonPropertyName("countrycode")] public string? CountryCode { get; set; }
    [JsonPropertyName("state")] public string? State { get; set; }
    [JsonPropertyName("geo_lat")] public double? GeoLat { get; set; }
    [JsonPropertyName("geo_long")] public double? GeoLong { get; set; }
    [JsonPropertyName("language")] public string? Language { get; set; }
    [JsonPropertyName("codec")] public string? Codec { get; set; }
    [JsonPropertyName("bitrate")] public int Bitrate { get; set; }
    [JsonPropertyName("votes")] public int Votes { get; set; }
    [JsonPropertyName("clickcount")] public int ClickCount { get; set; }
    [JsonPropertyName("clicktrend")] public int ClickTrend { get; set; }
    [JsonPropertyName("lastcheckok")] public int LastCheckOk { get; set; }

    [JsonIgnore] public bool InLibrary { get => _inLibrary; set => Set(ref _inLibrary, value); }
    [JsonIgnore] public string StreamUrl => string.IsNullOrWhiteSpace(UrlResolved) ? Url.Trim() : UrlResolved.Trim();
    [JsonIgnore] public string FaviconUrl => Favicon ?? "";
    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Name) ? StreamUrl : Name.Trim();
    [JsonIgnore] public string TagsDisplay => string.Join(", ", Station.SplitTags(Tags).Take(5));
    public override string ToString() => Name;
    [JsonIgnore] public string Quality => Station.FormatQuality(Codec, Bitrate);
    [JsonIgnore] public string Initials => Station.MakeInitials(Name);

    public Station ToStation() => new()
    {
        RadioBrowserId = StationUuid,
        Name = DisplayName,
        StreamUrl = StreamUrl,
        Homepage = Homepage,
        FaviconUrl = Favicon,
        Country = Country,
        CountryCode = CountryCode,
        State = string.IsNullOrWhiteSpace(State) ? null : State.Trim(),
        Latitude = GeoLat,
        Longitude = GeoLong,
        Language = Language,
        Tags = Tags,
        Codec = Codec,
        Bitrate = Bitrate,
        DateAdded = DateTime.Now,
    };
}

public sealed class FilterOption
{
    public FilterOption(string display, string? value, int count = 0)
    {
        Display = display;
        Value = value;
        Count = count;
    }

    public string Display { get; }
    public string? Value { get; }
    public int Count { get; }
    public override string ToString() => Display;
}

public sealed class StationQuery
{
    public string? Name { get; set; }
    public string? CountryCode { get; set; }
    public string? Tag { get; set; }
    public string? Language { get; set; }
    public string? Codec { get; set; }
    public int BitrateMin { get; set; }
    public string Order { get; set; } = "clickcount";
    public bool Reverse { get; set; } = true;

    public bool HasFilters =>
        !string.IsNullOrWhiteSpace(Name) || !string.IsNullOrWhiteSpace(CountryCode) || !string.IsNullOrWhiteSpace(Tag) ||
        !string.IsNullOrWhiteSpace(Language) || !string.IsNullOrWhiteSpace(Codec) || BitrateMin > 0;
}

/// <summary>
/// Client for the free, community-run Radio Browser API. Fails over between the public mirrors.
/// </summary>
public sealed class RadioBrowserClient
{
    private static readonly string[] FallbackServers =
    {
        "de1.api.radio-browser.info", "de2.api.radio-browser.info", "fi1.api.radio-browser.info",
    };

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _serverLock = new(1, 1);
    private List<string>? _servers;

    public RadioBrowserClient(HttpClient http) => _http = http;

    private sealed class ServerEntry
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
    }

    private sealed class NamedCount
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("iso_3166_1")] public string? Iso { get; set; }
        [JsonPropertyName("stationcount")] public int StationCount { get; set; }
    }

    private sealed class Stats
    {
        [JsonPropertyName("stations")] public int Stations { get; set; }
        [JsonPropertyName("stations_broken")] public int StationsBroken { get; set; }
    }

    private async Task<List<string>> GetServersAsync(CancellationToken ct)
    {
        if (_servers != null) return _servers;
        await _serverLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_servers != null) return _servers;
            var discovered = new List<string>();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                using var resp = await _http.GetAsync("https://all.api.radio-browser.info/json/servers", cts.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                var servers = await JsonSerializer.DeserializeAsync<List<ServerEntry>>(stream, JsonStore.Options, cts.Token).ConfigureAwait(false);
                if (servers != null)
                    discovered.AddRange(servers.Select(s => s.Name).OfType<string>()
                        .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Log.Error("Radio Browser server discovery failed", ex);
            }

            var shuffled = discovered.OrderBy(_ => Random.Shared.Next()).ToList();
            shuffled.AddRange(FallbackServers.Where(f => !shuffled.Contains(f, StringComparer.OrdinalIgnoreCase)));
            _servers = shuffled;
            return _servers;
        }
        finally
        {
            _serverLock.Release();
        }
    }

    private async Task<T> GetAsync<T>(string pathAndQuery, TimeSpan timeout, CancellationToken ct) where T : class
    {
        var servers = await GetServersAsync(ct).ConfigureAwait(false);
        Exception? last = null;
        foreach (var server in servers.ToList())
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                using var resp = await _http.GetAsync($"https://{server}{pathAndQuery}", HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                var result = await JsonSerializer.DeserializeAsync<T>(stream, JsonStore.Options, cts.Token).ConfigureAwait(false)
                             ?? throw new InvalidDataException("Empty response");
                if (!string.Equals(servers[0], server, StringComparison.OrdinalIgnoreCase))
                    _servers = new[] { server }.Concat(servers.Where(s => s != server)).ToList();
                return result;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                last = ex;
                Log.Error($"Radio Browser request failed on {server}", ex);
            }
        }
        throw new HttpRequestException("Couldn't reach the station directory. Check your internet connection and try again.", last);
    }

    public Task<List<RbStation>> SearchAsync(StationQuery q, int offset, int limit, CancellationToken ct = default)
    {
        var qs = new List<string>
        {
            "hidebroken=true",
            $"offset={offset}",
            $"limit={limit}",
            $"order={Uri.EscapeDataString(q.Order)}",
            $"reverse={(q.Reverse ? "true" : "false")}",
        };

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) qs.Add($"{key}={Uri.EscapeDataString(value.Trim())}");
        }

        Add("name", q.Name);
        Add("countrycode", q.CountryCode);
        Add("tag", q.Tag);
        Add("language", q.Language);
        Add("codec", q.Codec);
        if (q.BitrateMin > 0) qs.Add($"bitrateMin={q.BitrateMin}");

        var timeout = TimeSpan.FromSeconds(limit > 1000 ? 120 : 30);
        return GetAsync<List<RbStation>>("/json/stations/search?" + string.Join("&", qs), timeout, ct);
    }

    /// <summary>Runs a station search with hand-built parameters, e.g. "tag=noaa&amp;tagExact=true".</summary>
    public Task<List<RbStation>> SearchRawAsync(string parameters, CancellationToken ct = default, TimeSpan? timeout = null) =>
        GetAsync<List<RbStation>>("/json/stations/search?hidebroken=true&" + parameters, timeout ?? TimeSpan.FromSeconds(30), ct);

    /// <summary>Working stations within a radius of a point (coordinates should already be rounded for privacy).</summary>
    public Task<List<RbStation>> NearbyAsync(double lat, double lon, double radiusKm, int limit, CancellationToken ct = default) =>
        SearchRawAsync(FormattableString.Invariant($"geo_lat={lat:0.0}&geo_long={lon:0.0}&geo_distance={radiusKm * 1000:0}&limit={limit}"), ct);

    private Dictionary<string, string>? _countryNames;

    /// <summary>States or regions the directory knows for a country, most stations first.</summary>
    public async Task<List<string>> GetStatesAsync(string countryCode, CancellationToken ct = default)
    {
        if (_countryNames == null)
        {
            var countries = await GetAsync<List<NamedCount>>("/json/countries", TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            _countryNames = countries.Where(c => !string.IsNullOrWhiteSpace(c.Iso) && !string.IsNullOrWhiteSpace(c.Name))
                                     .GroupBy(c => c.Iso!.ToUpperInvariant())
                                     .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.StationCount).First().Name!);
        }
        if (!_countryNames.TryGetValue(countryCode.ToUpperInvariant(), out var name)) return new List<string>();
        var states = await GetAsync<List<NamedCount>>($"/json/states/{Uri.EscapeDataString(name)}/?order=stationcount&reverse=true&limit=120&hidebroken=true",
            TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return states.Select(s => s.Name?.Trim()).OfType<string>()
                     .Where(s => s.Length > 1 && !s.Equals(name, StringComparison.OrdinalIgnoreCase))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Take(80)
                     .OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase)
                     .ToList();
    }

    public async Task<List<FilterOption>> GetCountriesAsync(CancellationToken ct = default)
    {
        var items = await GetAsync<List<NamedCount>>("/json/countries?hidebroken=true&order=name", TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return items.Where(i => i.StationCount > 0 && !string.IsNullOrWhiteSpace(i.Iso) && !string.IsNullOrWhiteSpace(i.Name))
                    .GroupBy(i => i.Iso!.ToUpperInvariant())
                    .Select(g => new FilterOption($"{g.First().Name} ({g.Sum(x => x.StationCount):N0})", g.Key, g.Sum(x => x.StationCount)))
                    .OrderBy(o => o.Display, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
    }

    public async Task<List<FilterOption>> GetTagsAsync(CancellationToken ct = default)
    {
        var items = await GetAsync<List<NamedCount>>("/json/tags?order=stationcount&reverse=true&limit=400&hidebroken=true", TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return items.Where(i => !string.IsNullOrWhiteSpace(i.Name) && i.StationCount > 1)
                    .Select(i => new FilterOption($"{i.Name} ({i.StationCount:N0})", i.Name, i.StationCount))
                    .ToList();
    }

    public async Task<List<FilterOption>> GetLanguagesAsync(CancellationToken ct = default)
    {
        var items = await GetAsync<List<NamedCount>>("/json/languages?order=stationcount&reverse=true&limit=200&hidebroken=true", TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return items.Where(i => !string.IsNullOrWhiteSpace(i.Name) && i.StationCount > 0)
                    .Select(i => new FilterOption($"{Capitalize(i.Name!)} ({i.StationCount:N0})", i.Name, i.StationCount))
                    .ToList();
    }

    public async Task<List<FilterOption>> GetCodecsAsync(CancellationToken ct = default)
    {
        var items = await GetAsync<List<NamedCount>>("/json/codecs?order=stationcount&reverse=true", TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return items.Where(i => !string.IsNullOrWhiteSpace(i.Name) && i.StationCount > 0 && !i.Name!.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase))
                    .Select(i => new FilterOption($"{i.Name} ({i.StationCount:N0})", i.Name, i.StationCount))
                    .ToList();
    }

    /// <summary>Approximate number of working stations in the directory.</summary>
    public async Task<int> GetWorkingStationCountAsync(CancellationToken ct = default)
    {
        var stats = await GetAsync<Stats>("/json/stats", TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        return Math.Max(0, stats.Stations - stats.StationsBroken);
    }

    /// <summary>Tells the directory a station was played; this keeps its popularity ranking useful.</summary>
    /// <summary>Looks up stations by their directory IDs (at most about 100 at a time).</summary>
    public Task<List<RbStation>> GetByUuidsAsync(IEnumerable<string> uuids, CancellationToken ct = default) =>
        GetAsync<List<RbStation>>("/json/stations/byuuid?uuids=" + string.Join(",", uuids.Select(Uri.EscapeDataString)),
            TimeSpan.FromSeconds(30), ct);

    /// <summary>
    /// Every working station that the directory knows the location of (about 25,000). Takes a few seconds; the answer
    /// is around 30 MB, so the map keeps a compact copy of it on disk.
    /// </summary>
    public Task<List<RbStation>> GetLocatedStationsAsync(CancellationToken ct = default) =>
        GetAsync<List<RbStation>>("/json/stations/search?hidebroken=true&has_geo_info=true&limit=100000",
            TimeSpan.FromMinutes(4), ct);

    public async Task CountClickAsync(string stationUuid)
    {
        try
        {
            using var _ = await GetAsync<JsonDocument>($"/json/url/{Uri.EscapeDataString(stationUuid)}", TimeSpan.FromSeconds(15), CancellationToken.None).ConfigureAwait(false);
        }
        catch { /* best effort */ }
    }

    public async Task<bool> VoteAsync(string stationUuid)
    {
        using var doc = await GetAsync<JsonDocument>($"/json/vote/{Uri.EscapeDataString(stationUuid)}", TimeSpan.FromSeconds(15), CancellationToken.None).ConfigureAwait(false);
        return doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];
}
