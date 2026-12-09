using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// The user's collection: stations, lists and song history, and the stations played that aren't in the library. All
/// members must be used on the UI thread.
/// </summary>
public sealed class LibraryService
{
    public const int MaxHistory = 2000;

    /// <summary>How many stations that aren't in the library Recently played keeps; the ones played longest ago go first.</summary>
    public const int MaxPlayed = 200;

    private readonly Dictionary<string, Station> _byId = new();
    private readonly Dictionary<string, Station> _byUrl = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Station> _byDirectoryId = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _saveTimer;
    private readonly object _ioLock = new();
    private bool _loading;

    public LibraryService()
    {
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveInBackground();
        };
    }

    public BulkObservableCollection<Station> Stations { get; } = new();
    public ObservableCollection<StationList> Lists { get; } = new();
    public BulkObservableCollection<TrackHistoryEntry> History { get; } = new();

    /// <summary>
    /// Stations played that aren't in the library, with when they were last played and how often, for Recently played
    /// and Most played. A station that joins the library takes its plays with it; one removed from it comes back here.
    /// </summary>
    public BulkObservableCollection<Station> Played { get; } = new();

    /// <summary>A play was counted, or plays were forgotten: Recently played and Most played change.</summary>
    public event EventHandler? PlaysChanged;

    /// <summary>
    /// Whether to keep the play of a station that isn't in the library, and the songs heard on a station (the app leaves
    /// out the weather band's).
    /// </summary>
    public Func<Station, bool>? KeepsPlayOf { get; set; }

    /// <summary>Stations were added, removed or edited.</summary>
    public event EventHandler? StationsChanged;

    /// <summary>Lists were created, renamed, deleted or their contents changed.</summary>
    public event EventHandler? ListsChanged;

    public event EventHandler<Station>? FavoriteChanged;

    public int FavoriteCount => Stations.Count(s => s.IsFavorite);

    // ------------------------------------------------------------------ loading / saving

    public void Load()
    {
        _loading = true;
        try
        {
            var data = JsonStore.Load<LibraryData>(AppPaths.LibraryFile) ?? new LibraryData();
            var stations = new List<Station>();
            foreach (var s in data.Stations)
            {
                if (string.IsNullOrWhiteSpace(s.StreamUrl)) continue;
                if (string.IsNullOrWhiteSpace(s.Id) || _byId.ContainsKey(s.Id)) s.Id = Guid.NewGuid().ToString("N");
                if (_byUrl.ContainsKey(NormalizeUrl(s.StreamUrl))) continue;
                Index(s);
                s.InLibrary = true;
                s.PropertyChanged += OnStationPropertyChanged;
                stations.Add(s);
            }
            Stations.ReplaceAll(stations);

            var played = new List<Station>();
            foreach (var s in data.Played)
            {
                if (string.IsNullOrWhiteSpace(s.StreamUrl) || (s.LastPlayed == null && s.PlayCount == 0)) continue;
                if (FindExisting(s.RadioBrowserId, s.StreamUrl) != null || played.Any(p => SameStation(p, s))) continue;
                if (string.IsNullOrWhiteSpace(s.Id) || _byId.ContainsKey(s.Id) || played.Any(p => p.Id == s.Id)) s.Id = Guid.NewGuid().ToString("N");
                s.IsFavorite = false;
                s.PropertyChanged += OnStationPropertyChanged;
                played.Add(s);
            }
            Played.ReplaceAll(played.OrderByDescending(s => s.LastPlayed).Take(MaxPlayed));

            foreach (var list in data.Lists)
            {
                list.StationIds = list.StationIds.Where(_byId.ContainsKey).Distinct().ToList();
                list.Count = list.StationIds.Count;
                Lists.Add(list);
            }

            History.ReplaceAll(data.History.OrderByDescending(h => h.Time).Take(MaxHistory));
            MarkHistory();
        }
        finally
        {
            _loading = false;
        }
    }

    public void ScheduleSave()
    {
        if (_loading) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public LibraryData Snapshot() => new()
    {
        Stations = Stations.ToList(),
        Lists = Lists.Select(l => new StationList { Id = l.Id, Name = l.Name, StationIds = l.StationIds.ToList() }).ToList(),
        History = History.ToList(),
        Played = Played.ToList(),
    };

    private void SaveInBackground()
    {
        var snapshot = Snapshot();
        Task.Run(() => Write(snapshot));
    }

    /// <summary>Synchronous save, used on exit.</summary>
    public void SaveNow()
    {
        _saveTimer.Stop();
        Write(Snapshot());
    }

    private void Write(LibraryData snapshot)
    {
        lock (_ioLock)
        {
            try { JsonStore.Save(AppPaths.LibraryFile, snapshot); }
            catch (Exception ex) { Log.Error("Saving library failed", ex); }
        }
    }

    // ------------------------------------------------------------------ lookup

    public static string NormalizeUrl(string url) => url.Trim().TrimEnd('/').ToLowerInvariant();

    public Station? Get(string? id) => id != null && _byId.TryGetValue(id, out var s) ? s : null;

    public bool IsInLibrary(Station? station) => station != null && _byId.TryGetValue(station.Id, out var s) && ReferenceEquals(s, station);

    public Station? FindExisting(string? directoryId, string? url)
    {
        if (!string.IsNullOrEmpty(directoryId) && _byDirectoryId.TryGetValue(directoryId, out var s)) return s;
        if (!string.IsNullOrWhiteSpace(url) && _byUrl.TryGetValue(NormalizeUrl(url), out s)) return s;
        return null;
    }

    private void Index(Station s)
    {
        _byId[s.Id] = s;
        _byUrl[NormalizeUrl(s.StreamUrl)] = s;
        if (!string.IsNullOrEmpty(s.RadioBrowserId)) _byDirectoryId[s.RadioBrowserId] = s;
    }

    private void Unindex(Station s)
    {
        _byId.Remove(s.Id);
        var key = NormalizeUrl(s.StreamUrl);
        if (_byUrl.TryGetValue(key, out var u) && ReferenceEquals(u, s)) _byUrl.Remove(key);
        if (!string.IsNullOrEmpty(s.RadioBrowserId) && _byDirectoryId.TryGetValue(s.RadioBrowserId, out var d) && ReferenceEquals(d, s))
            _byDirectoryId.Remove(s.RadioBrowserId);
    }

    private void OnStationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Station.IsCurrent):
            case nameof(Station.InLibrary):
            case nameof(Station.Initials):
            case nameof(Station.TagsDisplay):
            case nameof(Station.PrimaryGenre):
            case nameof(Station.Quality):
            case nameof(Station.Details):
                return;
            case nameof(Station.IsFavorite):
                if (sender is Station s) FavoriteChanged?.Invoke(this, s);
                break;
        }
        ScheduleSave();
    }

    // ------------------------------------------------------------------ stations

    /// <summary>Adds stations, skipping ones already in the library. Returns how many were new.</summary>
    public int AddStations(IEnumerable<Station> stations, StationList? alsoAddToList = null)
    {
        var added = new List<Station>();
        var forList = new List<Station>();
        bool tookPlays = false;
        foreach (var s in stations)
        {
            if (string.IsNullOrWhiteSpace(s.StreamUrl)) continue;
            var existing = FindExisting(s.RadioBrowserId, s.StreamUrl);
            if (existing != null)
            {
                forList.Add(existing);
                continue;
            }
            if (string.IsNullOrWhiteSpace(s.Id) || _byId.ContainsKey(s.Id)) s.Id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(s.Name)) s.Name = s.StreamUrl;
            tookPlays |= TakePlays(s);
            Index(s);
            s.InLibrary = true;
            s.PropertyChanged += OnStationPropertyChanged;
            added.Add(s);
            forList.Add(s);
        }

        if (added.Count == 1) Stations.Add(added[0]);
        else if (added.Count > 1) Stations.AddRange(added);

        if (alsoAddToList != null && forList.Count > 0) AddToList(alsoAddToList, forList);

        if (added.Count > 0)
        {
            MarkHistory();
            StationsChanged?.Invoke(this, EventArgs.Empty);
            if (tookPlays) PlaysChanged?.Invoke(this, EventArgs.Empty);
            ScheduleSave();
        }
        return added.Count;
    }

    /// <summary>
    /// The library's copies of these stations, adding the ones that aren't in it first (they keep their plays): for
    /// what only a station in the library can have, such as a place in a list, a preset button or a favorite's star.
    /// </summary>
    public List<Station> Adopt(IEnumerable<Station> stations)
    {
        var list = stations.Where(s => !s.IsLocal).ToList();
        AddStations(list.Where(s => !IsInLibrary(s)).ToList());
        return list.Select(s => IsInLibrary(s) ? s : FindExisting(s.RadioBrowserId, s.StreamUrl)).OfType<Station>().Distinct().ToList();
    }

    /// <summary>Returns the library's copy of the station, adding it first if needed.</summary>
    public Station AddOrGet(Station station)
    {
        var existing = FindExisting(station.RadioBrowserId, station.StreamUrl);
        if (existing != null) return existing;
        AddStations(new[] { station });
        return station;
    }

    public void UpdateStation(Station target, Station edited)
    {
        Unindex(target);
        target.CopyEditableFrom(edited);
        Index(target);
        // Given the address of a station played while it wasn't in the library, it takes over that one's plays
        if (TakePlays(target)) PlaysChanged?.Invoke(this, EventArgs.Empty);
        MarkHistory();
        StationsChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    public void RemoveStations(IEnumerable<Station> stations)
    {
        var set = stations.Where(IsInLibrary).ToHashSet();
        if (set.Count == 0) return;
        foreach (var s in set)
        {
            Unindex(s);
            s.PropertyChanged -= OnStationPropertyChanged;
            s.InLibrary = false;
        }
        if (set.Count == 1) Stations.Remove(set.First());
        else Stations.RemoveRange(set);

        // The ones played stay in Recently played and Most played, as not in the library
        var played = set.Where(s => !s.IsLocal && (s.LastPlayed != null || s.PlayCount > 0))
                        .OrderByDescending(s => s.LastPlayed ?? DateTime.MinValue).Take(MaxPlayed).ToList();
        foreach (var s in played)
        {
            s.IsFavorite = false;
            AddPlayed(s);
        }
        TrimPlayed();

        foreach (var list in Lists)
        {
            if (list.StationIds.RemoveAll(id => !_byId.ContainsKey(id)) > 0)
                list.Count = list.StationIds.Count;
        }
        MarkHistory();
        StationsChanged?.Invoke(this, EventArgs.Empty);
        ListsChanged?.Invoke(this, EventArgs.Empty);
        if (played.Count > 0) PlaysChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    // ------------------------------------------------------------------ plays

    /// <summary>
    /// Counts a play of a station that has started playing. A station in the library keeps it; one that isn't is kept
    /// in <see cref="Played"/>, unless it's a song from My music or <see cref="KeepsPlayOf"/> leaves it out.
    /// </summary>
    public void RecordPlay(Station station)
    {
        if (station.IsLocal || string.IsNullOrWhiteSpace(station.StreamUrl)) return;
        var counted = IsInLibrary(station) ? station : FindExisting(station.RadioBrowserId, station.StreamUrl);
        if (counted == null)
        {
            if (KeepsPlayOf?.Invoke(station) == false) return;
            var record = FindPlayed(station);
            if (record != null && !ReferenceEquals(record, station))
            {
                // The same station as a new copy (from Discover, say): the copy playing takes over the record's plays,
                // so the row in Recently played is the station playing
                station.PlayCount += record.PlayCount;
                RemovePlayed(record);
                record = null;
            }
            if (record == null) AddPlayed(station);
            counted = station;
        }
        counted.LastPlayed = DateTime.Now;
        counted.PlayCount++;
        TrimPlayed();
        PlaysChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    /// <summary>A station that isn't in the library, played before, by its id.</summary>
    public Station? GetPlayed(string? id) => id == null ? null : Played.FirstOrDefault(s => s.Id == id);

    /// <summary>
    /// Forgets that these stations were played, so they leave Recently played and Most played. Ones in the library
    /// stay in it.
    /// </summary>
    public void ForgetPlays(IEnumerable<Station> stations)
    {
        bool changed = false;
        foreach (var s in stations.ToList())
        {
            if (IsInLibrary(s))
            {
                if (s.LastPlayed == null && s.PlayCount == 0) continue;
                s.LastPlayed = null;
                s.PlayCount = 0;
                changed = true;
            }
            else if (Played.Contains(s))
            {
                RemovePlayed(s);
                changed = true;
            }
        }
        if (!changed) return;
        PlaysChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    /// <summary>Forgets every play: Recently played and Most played start again empty.</summary>
    public void ClearPlays() => ForgetPlays(Stations.Concat(Played));

    private static bool SameStation(Station a, Station b) =>
        (!string.IsNullOrEmpty(a.RadioBrowserId) && string.Equals(a.RadioBrowserId, b.RadioBrowserId, StringComparison.OrdinalIgnoreCase))
        || NormalizeUrl(a.StreamUrl) == NormalizeUrl(b.StreamUrl);

    private Station? FindPlayed(Station station) =>
        Played.FirstOrDefault(s => ReferenceEquals(s, station)) ?? Played.FirstOrDefault(s => SameStation(s, station));

    /// <summary>A station joining the library takes over the plays kept while it wasn't in it. Returns whether there were any.</summary>
    private bool TakePlays(Station station)
    {
        var record = FindPlayed(station);
        if (record == null) return false;
        RemovePlayed(record);
        if (!ReferenceEquals(record, station))
        {
            station.PlayCount += record.PlayCount;
            if (Nullable.Compare(record.LastPlayed, station.LastPlayed) > 0) station.LastPlayed = record.LastPlayed;
        }
        return true;
    }

    private void AddPlayed(Station station)
    {
        station.InLibrary = false;
        station.PropertyChanged -= OnStationPropertyChanged;
        station.PropertyChanged += OnStationPropertyChanged;
        Played.Add(station);
    }

    private void RemovePlayed(Station station)
    {
        station.PropertyChanged -= OnStationPropertyChanged;
        Played.Remove(station);
    }

    /// <summary>Keeps <see cref="MaxPlayed"/> stations that aren't in the library, dropping the ones played longest ago.</summary>
    private void TrimPlayed()
    {
        if (Played.Count <= MaxPlayed) return;
        var oldest = Played.Where(s => !s.IsCurrent).OrderBy(s => s.LastPlayed ?? DateTime.MinValue)
                           .Take(Played.Count - MaxPlayed).ToList();
        foreach (var s in oldest) s.PropertyChanged -= OnStationPropertyChanged;
        Played.RemoveRange(oldest);
    }

    // ------------------------------------------------------------------ lists

    public StationList CreateList(string name)
    {
        var list = new StationList { Name = string.IsNullOrWhiteSpace(name) ? "New list" : name.Trim() };
        Lists.Add(list);
        ListsChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
        return list;
    }

    public StationList GetOrCreateList(string name) =>
        Lists.FirstOrDefault(l => l.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? CreateList(name);

    public void RenameList(StationList list, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        list.Name = name.Trim();
        ListsChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    public void DeleteList(StationList list)
    {
        Lists.Remove(list);
        ListsChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    public int AddToList(StationList list, IEnumerable<Station> stations)
    {
        var existing = list.StationIds.ToHashSet();
        int n = 0;
        foreach (var s in stations)
        {
            if (!_byId.ContainsKey(s.Id)) continue;
            if (existing.Add(s.Id))
            {
                list.StationIds.Add(s.Id);
                n++;
            }
        }
        if (n > 0)
        {
            list.Count = list.StationIds.Count;
            ListsChanged?.Invoke(this, EventArgs.Empty);
            ScheduleSave();
        }
        return n;
    }

    public void RemoveFromList(StationList list, IEnumerable<Station> stations)
    {
        var ids = stations.Select(s => s.Id).ToHashSet();
        if (list.StationIds.RemoveAll(ids.Contains) == 0) return;
        list.Count = list.StationIds.Count;
        ListsChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    public void MoveInList(StationList list, Station station, int delta)
    {
        int i = list.StationIds.IndexOf(station.Id);
        int j = i + delta;
        if (i < 0 || j < 0 || j >= list.StationIds.Count) return;
        (list.StationIds[i], list.StationIds[j]) = (list.StationIds[j], list.StationIds[i]);
        ListsChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    public List<Station> GetListStations(StationList list) =>
        list.StationIds.Select(Get).OfType<Station>().ToList();

    // ------------------------------------------------------------------ history

    /// <summary>
    /// Keeps a song heard: a title a station announced, or a song played from My music. Every station counts, in the
    /// library or not, except the weather band's.
    /// </summary>
    public void AddHistory(Station station, string title)
    {
        if (KeepsPlayOf?.Invoke(station) == false) return;
        var last = History.FirstOrDefault();
        if (last != null && last.StationId == station.Id && last.Title == title) return;
        var entry = new TrackHistoryEntry
        {
            Time = DateTime.Now,
            StationId = station.Id,
            StationName = station.IsLocal ? "My music" : station.Name,
            Title = title,
            StationUrl = station.IsLocal ? null : station.StreamUrl,
            SongKey = station.Track is { } track ? Services.SongKey.For(track) : null,
        };
        entry.InLibrary = HasStationOf(entry);
        History.Insert(0, entry);
        while (History.Count > MaxHistory) History.RemoveAt(History.Count - 1);
        ScheduleSave();
    }

    /// <summary>The song's station is in the library (found by its stream once added under another id), or it's from My music.</summary>
    private bool HasStationOf(TrackHistoryEntry entry) =>
        entry.IsMusic || Get(entry.StationId) != null || FindExisting(null, entry.StationUrl) != null;

    /// <summary>Brings the Library column of the song history up to date after stations were added or removed.</summary>
    private void MarkHistory()
    {
        foreach (var entry in History) entry.InLibrary = HasStationOf(entry);
    }

    public void ClearHistory()
    {
        History.ReplaceAll(Array.Empty<TrackHistoryEntry>());
        ScheduleSave();
    }

    // ------------------------------------------------------------------ backup

    /// <summary>Merges a backup into the library. Returns (new stations, lists touched).</summary>
    /// <summary>
    /// Brings a library backup in without removing anything: its stations, favorites and lists, the stations it had
    /// played that aren't in the library, and its song history. Ones already here are left as they are.
    /// </summary>
    public BackupMerge MergeBackup(LibraryData data)
    {
        var originalIds = data.Stations.Select(s => (Station: s, Id: s.Id)).ToList();
        var favorites = data.Stations.Where(s => s.IsFavorite).ToList();
        int added = AddStations(data.Stations);

        var idMap = new Dictionary<string, Station>();
        foreach (var (station, id) in originalIds)
        {
            var real = FindExisting(station.RadioBrowserId, station.StreamUrl);
            if (real != null && id != null) idMap[id] = real;
        }
        foreach (var fav in favorites)
        {
            var real = FindExisting(fav.RadioBrowserId, fav.StreamUrl);
            if (real != null) real.IsFavorite = true;
        }

        int lists = 0;
        foreach (var list in data.Lists)
        {
            var target = GetOrCreateList(list.Name);
            AddToList(target, list.StationIds.Select(id => idMap.TryGetValue(id, out var s) ? s : null).OfType<Station>());
            lists++;
        }

        // What the backup's ids are now, for its song history
        var ids = idMap.ToDictionary(kv => kv.Key, kv => kv.Value.Id);

        // Stations played that weren't in the library (ones in it, or here already, keep their own plays)
        int played = 0;
        foreach (var s in data.Played ?? new List<Station>())
        {
            if (string.IsNullOrWhiteSpace(s.StreamUrl) || (s.LastPlayed == null && s.PlayCount == 0)) continue;
            if (FindExisting(s.RadioBrowserId, s.StreamUrl) != null || FindPlayed(s) != null) continue;
            string backupId = s.Id;
            if (string.IsNullOrWhiteSpace(s.Id) || _byId.ContainsKey(s.Id) || Played.Any(p => p.Id == s.Id)) s.Id = Guid.NewGuid().ToString("N");
            if (!string.IsNullOrEmpty(backupId)) ids[backupId] = s.Id;
            s.IsFavorite = false;
            AddPlayed(s);
            played++;
        }
        if (played > 0)
        {
            TrimPlayed();
            PlaysChanged?.Invoke(this, EventArgs.Empty);
        }

        // The song history: the songs not here yet, in time order, the newest MaxHistory kept
        var known = new HashSet<(DateTime, string)>(History.Select(h => (h.Time, h.Title)));
        var songs = new List<TrackHistoryEntry>();
        foreach (var h in data.History ?? new List<TrackHistoryEntry>())
        {
            if (string.IsNullOrWhiteSpace(h.Title) || !known.Add((h.Time, h.Title))) continue;
            if (h.StationId != null && ids.TryGetValue(h.StationId, out var now)) h.StationId = now;
            songs.Add(h);
        }
        if (songs.Count > 0)
        {
            History.ReplaceAll(History.Concat(songs).OrderByDescending(h => h.Time).Take(MaxHistory).ToList());
            MarkHistory();
        }
        if (played > 0 || songs.Count > 0) ScheduleSave();
        return new BackupMerge(added, lists, played, songs.Count);
    }
}

/// <summary>What a library backup brought in: new stations, lists, stations played that aren't in the library, and songs of the song history.</summary>
public sealed record BackupMerge(int Stations, int Lists, int Played, int Songs)
{
    public string Summary
    {
        get
        {
            static string Count(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";
            var parts = new List<string> { Count(Stations, "new station", "new stations"), Count(Lists, "list", "lists") };
            if (Played > 0) parts.Add(Count(Played, "played station that isn't in your library", "played stations that aren't in your library"));
            if (Songs > 0) parts.Add(Count(Songs, "song of the song history", "songs of the song history"));
            return "Restored " + string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1] + ".";
        }
    }
}
