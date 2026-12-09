using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Threading;
using InternetRadio.Controls;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>A station on the world map: where it is, and enough about it to show and play it.</summary>
public sealed class MapStation
{
    public string Key { get; init; } = "";
    public string? DirectoryId { get; init; }
    public string Name { get; init; } = "";
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    /// <summary>Position in map units.</summary>
    public Point Position { get; init; }
    /// <summary>The directory doesn't know where the station is, so it sits on its country.</summary>
    public bool Approximate { get; init; }
    public string? Country { get; init; }
    public string? CountryCode { get; init; }
    public string? State { get; init; }
    public string? Tags { get; init; }
    public string? Codec { get; init; }
    public int Bitrate { get; init; }
    public string StreamUrl { get; init; } = "";
    public string? FaviconUrl { get; init; }
    public string? Homepage { get; init; }
    public string? Language { get; init; }
    public int Votes { get; init; }

    /// <summary>The library's copy, when the station is in the library.</summary>
    public Station? Saved { get; set; }

    private string? _markId, _markUrl;
    /// <summary>What the map's marks know the station by: its directory ID (see MapMarksService).</summary>
    internal string? MarkId => string.IsNullOrWhiteSpace(DirectoryId) ? null : _markId ??= "id:" + DirectoryId.Trim().ToLowerInvariant();
    /// <summary>…and its stream, for stations the directory doesn't know.</summary>
    internal string? MarkUrl => string.IsNullOrWhiteSpace(StreamUrl) ? null : _markUrl ??= "url:" + StreamUrl.Trim().TrimEnd('/').ToLowerInvariant();

    public bool InLibrary => Saved != null;
    public string Place => string.Join(", ", new[] { State, Country }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).Distinct());
    public string Details
    {
        get
        {
            var parts = new List<string>();
            var genres = Station.SplitTags(Tags).Take(3).ToList();
            if (genres.Count > 0) parts.Add(string.Join(", ", genres));
            string quality = Station.FormatQuality(Codec, Bitrate);
            if (!string.IsNullOrEmpty(quality)) parts.Add(quality);
            return string.Join(" · ", parts);
        }
    }

    public Station ToStation() => Saved ?? new Station
    {
        RadioBrowserId = DirectoryId,
        Name = Name,
        StreamUrl = StreamUrl,
        Homepage = Homepage,
        FaviconUrl = FaviconUrl,
        Country = Country,
        CountryCode = CountryCode,
        State = State,
        Latitude = Approximate ? null : Latitude,
        Longitude = Approximate ? null : Longitude,
        Language = Language,
        Tags = Tags,
        Codec = Codec,
        Bitrate = Bitrate,
        DateAdded = DateTime.Now,
    };

    public static MapStation FromLibrary(Station s, Point position, bool approximate) => new()
    {
        Key = "lib:" + s.Id,
        DirectoryId = s.RadioBrowserId,
        Name = s.Name,
        Latitude = s.Latitude ?? 0,
        Longitude = s.Longitude ?? 0,
        Position = position,
        Approximate = approximate,
        Country = s.Country,
        CountryCode = s.CountryCode,
        State = s.State,
        Tags = s.Tags,
        Codec = s.Codec,
        Bitrate = s.Bitrate,
        StreamUrl = s.StreamUrl,
        FaviconUrl = s.FaviconUrl,
        Homepage = s.Homepage,
        Language = s.Language,
        Saved = s,
    };
}

/// <summary>
/// Finds where stations are for the world map: the library's own stations (looked up in the directory by ID when the
/// library doesn't know yet), and every station in the directory that has a location, downloaded once and kept on
/// this PC for a week. The World map page and the radio's map share it.
/// </summary>
public sealed class StationMapService
{
    private static readonly TimeSpan DirectoryMaxAge = TimeSpan.FromDays(7);
    private static string DirectoryFile => Path.Combine(AppPaths.CacheDir, "map-stations.json.gz");

    private readonly LibraryService _library;
    private readonly RadioBrowserClient _directory;
    private readonly HashSet<string> _lookedUp = new();
    private Task? _directoryTask;
    private readonly DispatcherTimer _changeTimer;

    public StationMapService(LibraryService library, RadioBrowserClient directory)
    {
        _library = library;
        _directory = directory;
        // Saving or removing stations changes their color on the map: tell the maps once things settle
        _changeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _changeTimer.Tick += (_, _) =>
        {
            _changeTimer.Stop();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        _library.StationsChanged += (_, _) => RaiseChanged();
    }

    /// <summary>The stations on the map changed: the library changed, locations were found or the list arrived.</summary>
    public event EventHandler? Changed;

    private void RaiseChanged()
    {
        _changeTimer.Stop();
        _changeTimer.Start();
    }

    /// <summary>
    /// The stations to draw: the library's, or every located station in the directory with the library's own marked
    /// (plus library stations the directory has no location for).
    /// </summary>
    public List<MapStation> Build(bool everyStation)
    {
        var mine = LibraryStations();
        if (!everyStation || Directory.Count == 0) return mine;
        var all = new List<MapStation>(Directory.Count + mine.Count);
        var placed = new HashSet<Station>();
        foreach (var d in Directory)
        {
            d.Saved = _library.FindExisting(d.DirectoryId, d.StreamUrl);
            if (d.Saved != null) placed.Add(d.Saved);
            all.Add(d);
        }
        foreach (var m in mine)
            if (!placed.Contains(m.Saved!)) all.Add(m);
        return all;
    }

    /// <summary>
    /// Gets what the map needs: library locations, and the directory's list when <paramref name="everyStation"/>.
    /// Raises <see cref="Changed"/> when anything new arrived.
    /// </summary>
    public async Task LoadAsync(bool everyStation, bool refresh, IProgress<string>? progress = null)
    {
        if (await LocateLibraryAsync() > 0) RaiseChanged();
        if (!everyStation) return;
        int before = Directory.Count;
        var updated = DirectoryUpdated;
        await LoadDirectoryAsync(refresh, progress);
        if (Directory.Count != before || DirectoryUpdated != updated) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The directory's located stations, once loaded.</summary>
    public IReadOnlyList<MapStation> Directory { get; private set; } = Array.Empty<MapStation>();

    /// <summary>When the copy of the directory was downloaded.</summary>
    public DateTime? DirectoryUpdated { get; private set; }

    /// <summary>The library's stations: where the directory puts them, or on their country when it doesn't know.</summary>
    public List<MapStation> LibraryStations()
    {
        var list = new List<MapStation>();
        foreach (var s in _library.Stations)
        {
            if (s.Latitude is { } lat && s.Longitude is { } lon && !(lat == 0 && lon == 0))
                list.Add(MapStation.FromLibrary(s, WorldMapData.Project(lat, lon), approximate: false));
            else if (WorldMapData.Find(s.CountryCode) is { } country)
                list.Add(MapStation.FromLibrary(s, country.Label, approximate: true));
        }
        return list;
    }

    /// <summary>
    /// Asks the directory where library stations are when the library doesn't know (stations saved before locations
    /// were kept). Only the stations' directory IDs are sent. Returns how many were found.
    /// </summary>
    public async Task<int> LocateLibraryAsync(CancellationToken ct = default)
    {
        var missing = _library.Stations
            .Where(s => s.Latitude == null && !string.IsNullOrEmpty(s.RadioBrowserId) && _lookedUp.Add(s.RadioBrowserId!))
            .ToList();
        if (missing.Count == 0) return 0;

        int found = 0;
        foreach (var chunk in missing.Chunk(100))
        {
            List<RbStation> results;
            try { results = await _directory.GetByUuidsAsync(chunk.Select(s => s.RadioBrowserId!), ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Log.Error("Looking up station locations failed", ex);
                foreach (var s in chunk) _lookedUp.Remove(s.RadioBrowserId!);
                break;
            }
            var byId = results.Where(r => r.GeoLat != null && r.GeoLong != null).ToDictionary(r => r.StationUuid);
            foreach (var s in chunk)
            {
                if (!byId.TryGetValue(s.RadioBrowserId!, out var r)) continue;
                s.Latitude = r.GeoLat;
                s.Longitude = r.GeoLong;
                found++;
            }
        }
        if (found > 0) _library.ScheduleSave();
        return found;
    }

    /// <summary>Loads the directory's located stations: from this PC when the copy is fresh, otherwise from the directory.</summary>
    public Task LoadDirectoryAsync(bool refresh, IProgress<string>? progress)
    {
        if (_directoryTask is { IsCompleted: false }) return _directoryTask;
        return _directoryTask = LoadDirectoryCoreAsync(refresh, progress);
    }

    private async Task LoadDirectoryCoreAsync(bool refresh, IProgress<string>? progress)
    {
        if (!refresh && Directory.Count > 0 && DirectoryUpdated is { } at && DateTime.Now - at < DirectoryMaxAge) return;

        var file = new FileInfo(DirectoryFile);
        if (!refresh && Directory.Count == 0 && file.Exists)
        {
            progress?.Report("Loading the station map…");
            var cached = await Task.Run(() => ReadCache(file.FullName));
            if (cached != null)
            {
                Directory = cached;
                DirectoryUpdated = file.LastWriteTime;
                if (DateTime.Now - file.LastWriteTime < DirectoryMaxAge) return;
            }
        }

        progress?.Report("Downloading every station with a location from Radio Browser (about 25,000)…");
        var stations = await _directory.GetLocatedStationsAsync();
        var compact = await Task.Run(() =>
        {
            var list = new List<CachedStation>(stations.Count);
            foreach (var r in stations)
            {
                if (r.GeoLat is not { } lat || r.GeoLong is not { } lon) continue;
                if (lat == 0 && lon == 0 || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) continue;
                if (string.IsNullOrWhiteSpace(r.StreamUrl)) continue;
                list.Add(new CachedStation
                {
                    U = r.StationUuid, N = r.DisplayName, A = Math.Round(lat, 4), O = Math.Round(lon, 4),
                    C = r.Country, CC = r.CountryCode, S = string.IsNullOrWhiteSpace(r.State) ? null : r.State.Trim(),
                    T = string.IsNullOrWhiteSpace(r.Tags) ? null : r.Tags, K = r.Codec, B = r.Bitrate, R = r.StreamUrl,
                    F = string.IsNullOrWhiteSpace(r.Favicon) ? null : r.Favicon,
                    H = string.IsNullOrWhiteSpace(r.Homepage) ? null : r.Homepage,
                    L = string.IsNullOrWhiteSpace(r.Language) ? null : r.Language, V = r.Votes,
                });
            }
            WriteCache(DirectoryFile, list);
            return list;
        });
        Directory = compact.Select(ToMapStation).ToList();
        DirectoryUpdated = DateTime.Now;
    }

    private static List<MapStation>? ReadCache(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var unzip = new GZipStream(file, CompressionMode.Decompress);
            var list = JsonSerializer.Deserialize<List<CachedStation>>(unzip);
            return list?.Select(ToMapStation).ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Reading the saved station map failed", ex);
            return null;
        }
    }

    private static void WriteCache(string path, List<CachedStation> list)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            using (var file = File.Create(temp))
            using (var zip = new GZipStream(file, CompressionLevel.Optimal))
                JsonSerializer.Serialize(zip, list);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Saving the station map failed", ex);
        }
    }

    private static MapStation ToMapStation(CachedStation c) => new()
    {
        Key = "dir:" + c.U,
        DirectoryId = c.U,
        Name = c.N,
        Latitude = c.A,
        Longitude = c.O,
        Position = WorldMapData.Project(c.A, c.O),
        Country = c.C,
        CountryCode = c.CC,
        State = c.S,
        Tags = c.T,
        Codec = c.K,
        Bitrate = c.B,
        StreamUrl = c.R,
        FaviconUrl = c.F,
        Homepage = c.H,
        Language = c.L,
        Votes = c.V,
    };

    /// <summary>A directory station as kept on disk: short names keep the file small.</summary>
    private sealed class CachedStation
    {
        [JsonPropertyName("u")] public string U { get; set; } = "";
        [JsonPropertyName("n")] public string N { get; set; } = "";
        [JsonPropertyName("a")] public double A { get; set; }
        [JsonPropertyName("o")] public double O { get; set; }
        [JsonPropertyName("c")] public string? C { get; set; }
        [JsonPropertyName("cc")] public string? CC { get; set; }
        [JsonPropertyName("s")] public string? S { get; set; }
        [JsonPropertyName("t")] public string? T { get; set; }
        [JsonPropertyName("k")] public string? K { get; set; }
        [JsonPropertyName("b")] public int B { get; set; }
        [JsonPropertyName("r")] public string R { get; set; } = "";
        [JsonPropertyName("f")] public string? F { get; set; }
        [JsonPropertyName("h")] public string? H { get; set; }
        [JsonPropertyName("l")] public string? L { get; set; }
        [JsonPropertyName("v")] public int V { get; set; }
    }
}
