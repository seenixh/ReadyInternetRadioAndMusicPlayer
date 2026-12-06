using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// The user's collection: stations, lists and song history. All members must be used on the UI thread.
/// </summary>
public sealed class LibraryService
{
    public const int MaxHistory = 2000;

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
                s.PropertyChanged += OnStationPropertyChanged;
                stations.Add(s);
            }
            Stations.ReplaceAll(stations);

            foreach (var list in data.Lists)
            {
                list.StationIds = list.StationIds.Where(_byId.ContainsKey).Distinct().ToList();
                list.Count = list.StationIds.Count;
                Lists.Add(list);
            }

            History.ReplaceAll(data.History.OrderByDescending(h => h.Time).Take(MaxHistory));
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
            Index(s);
            s.PropertyChanged += OnStationPropertyChanged;
            added.Add(s);
            forList.Add(s);
        }

        if (added.Count == 1) Stations.Add(added[0]);
        else if (added.Count > 1) Stations.AddRange(added);

        if (alsoAddToList != null && forList.Count > 0) AddToList(alsoAddToList, forList);

        if (added.Count > 0)
        {
            StationsChanged?.Invoke(this, EventArgs.Empty);
            ScheduleSave();
        }
        return added.Count;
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
        StationsChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    public void RemoveStations(IEnumerable<Station> stations)
    {
        var set = stations.ToHashSet();
        if (set.Count == 0) return;
        foreach (var s in set)
        {
            Unindex(s);
            s.PropertyChanged -= OnStationPropertyChanged;
        }
        if (set.Count == 1) Stations.Remove(set.First());
        else Stations.RemoveRange(set);

        foreach (var list in Lists)
        {
            if (list.StationIds.RemoveAll(id => !_byId.ContainsKey(id)) > 0)
                list.Count = list.StationIds.Count;
        }
        StationsChanged?.Invoke(this, EventArgs.Empty);
        ListsChanged?.Invoke(this, EventArgs.Empty);
        ScheduleSave();
    }

    public void RecordPlay(Station station)
    {
        if (!IsInLibrary(station)) return;
        station.LastPlayed = DateTime.Now;
        station.PlayCount++;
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

    public void AddHistory(Station station, string title)
    {
        var last = History.FirstOrDefault();
        if (last != null && last.StationId == station.Id && last.Title == title) return;
        History.Insert(0, new TrackHistoryEntry
        {
            Time = DateTime.Now,
            StationId = station.Id,
            StationName = station.Name,
            Title = title,
        });
        while (History.Count > MaxHistory) History.RemoveAt(History.Count - 1);
        ScheduleSave();
    }

    public void ClearHistory()
    {
        History.ReplaceAll(Array.Empty<TrackHistoryEntry>());
        ScheduleSave();
    }

    // ------------------------------------------------------------------ backup

    /// <summary>Merges a backup into the library. Returns (new stations, lists touched).</summary>
    public (int Stations, int Lists) MergeBackup(LibraryData data)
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
        return (added, lists);
    }
}
