using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetRadio.Infrastructure;

namespace InternetRadio.Services;

/// <summary>
/// Works out the artist and title of the song that's playing from the stream's metadata (or a music file's tags) and,
/// if allowed, finds its album cover through the free iTunes Search API (Deezer as a fallback). A music file's own
/// cover comes first. Covers are cached on disk. If a cover is wrong, <see cref="FindAnother"/> steps through the
/// other covers found for the song, and the one picked is remembered for next time. When no cover is found, or the
/// station doesn't say what's playing, the user can type the band and song and pick one (<see cref="SearchByNameAsync"/>).
/// </summary>
public sealed class AlbumArtService : ObservableObject
{
    public static readonly Color DefaultAccent = Color.FromRgb(0xFF, 0x7A, 0x45);

    private static readonly string[] Separators = { " - ", " – ", " — ", " ~ " };
    private static readonly Regex NotASong = new(
        @"\b(advert|advertisement|commercial|jingle|station id|sponsor|ad break|news|weather|traffic|promo|live stream|unknown)\b|https?://|www\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Bracketed = new(@"\s*[\(\[][^\)\]]*[\)\]]", RegexOptions.CultureInvariant);
    private static readonly Regex Featuring = new(@"\s+(feat\.?|ft\.?|featuring|with)\s+.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly PlayerService _player;
    private readonly SettingsService _settings;
    private readonly HttpClient _http;
    private readonly DispatcherTimer _debounce;
    private readonly Dictionary<string, ArtInfo?> _cache = new();
    private readonly Queue<string> _cacheOrder = new();
    // Decoded covers take about 1.4 MB each, so only the latest few stay in memory; the rest reload from disk.
    private readonly Dictionary<string, ImageSource> _images = new();
    private readonly Queue<string> _imageOrder = new();
    private CancellationTokenSource? _cts;
    private string? _key;
    private string? _songKey;                      // "artist|title", normalized, when the song is known
    private string? _pickKey;                      // where a cover picked for what's playing is kept (see Update)
    private (string Artist, string Title)? _song;  // what to search for
    private string? _shownUrl;                     // the online cover showing now, if any
    private bool _named;                           // the artist and title shown were typed in by the user
    // Covers picked with "Find a different cover" or found by name: by song, by music file, or by what the station
    // sends. An empty address means "no cover, thanks" (for a music file: its own cover).
    private readonly Dictionary<string, CoverPick> _picks;
    // A cover found by name for a song the station doesn't name; it lasts until the song has had time to end
    private ManualSong? _manual;
    private readonly DispatcherTimer _manualTimer = new();
    // Every cover found for a song, for stepping through them
    private readonly Dictionary<string, List<Cover>> _options = new();
    private bool _isFinding;
    private string? _coverNote;
    // How a station names its songs, by its stream address, when it isn't "Artist - Title": learned when a cover is
    // found only by reading what it sends another way
    private readonly Dictionary<string, SongOrder> _orders;

    private ImageSource? _art;
    private string? _artist, _title, _album, _year;
    private Color _accent = DefaultAccent;
    private bool _isLooking;

    public AlbumArtService(PlayerService player, SettingsService settings, HttpClient http)
    {
        _player = player;
        _settings = settings;
        _http = http;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Update();
        };
        _player.PropertyChanged += OnPlayerChanged;
        _picks = JsonStore.Load<Dictionary<string, CoverPick>>(PicksFile) ?? new();
        _orders = JsonStore.Load<Dictionary<string, SongOrder>>(OrdersFile) ?? new();
        _manualTimer.Tick += (_, _) =>
        {
            _manualTimer.Stop();
            Reload();
        };
    }

    private static string PicksFile => Path.Combine(AppPaths.DataDir, "covers.json");
    private static string OrdersFile => Path.Combine(AppPaths.DataDir, "song-order.json");

    /// <summary>Reads a music file's own cover; null when it has none.</summary>
    public Func<Models.MusicTrack, Task<ImageSource?>>? LocalArt { get; set; }

    public ImageSource? Art
    {
        get => _art;
        private set
        {
            if (!Set(ref _art, value)) return;
            OnPropertyChanged(nameof(HasArt));
            OnPropertyChanged(nameof(NeedsCover));
        }
    }

    public bool HasArt => _art != null;
    public string? Artist { get => _artist; private set => Set(ref _artist, value); }
    public string? Title { get => _title; private set { if (Set(ref _title, value)) OnPropertyChanged(nameof(HasSong)); } }
    public string? Album { get => _album; private set { if (Set(ref _album, value)) OnPropertyChanged(nameof(AlbumLine)); } }
    public string? Year { get => _year; private set { if (Set(ref _year, value)) OnPropertyChanged(nameof(AlbumLine)); } }
    public bool HasSong => !string.IsNullOrEmpty(_title);

    public bool IsLooking
    {
        get => _isLooking;
        private set { if (Set(ref _isLooking, value)) OnPropertyChanged(nameof(NeedsCover)); }
    }

    /// <summary>The song is known, so other covers can be looked for.</summary>
    public bool CanFindAnother => _pickKey != null && _song != null && _settings.Current.AlbumArtLookup && !_isFinding;

    /// <summary>Something is playing and covers may be looked up online, so one can be found by name.</summary>
    public bool CanSearchByName => _player.CurrentStation != null && _settings.Current.AlbumArtLookup;

    /// <summary>No cover was found for what's playing: offer to find one by name.</summary>
    public bool NeedsCover => CanSearchByName && _art == null && !_isLooking;

    /// <summary>What's playing, in one line: the names typed in when a cover was found by name, else what the station sent.</summary>
    public string? SongText => !_named ? _player.NowPlaying
        : string.IsNullOrEmpty(_title) ? _artist
        : string.IsNullOrEmpty(_artist) ? _title
        : $"{_artist} – {_title}";

    /// <summary>What "Find a different cover" did last, such as "Cover 2 of 5"; cleared when the song changes.</summary>
    public string? CoverNote { get => _coverNote; private set => Set(ref _coverNote, value); }

    /// <summary>"Album · 1999", or null.</summary>
    public string? AlbumLine => string.IsNullOrEmpty(_album) ? null : _year != null ? $"{_album} · {_year}" : _album;

    /// <summary>A vivid color taken from the cover, for tinting the player.</summary>
    public Color Accent
    {
        get => _accent;
        private set { if (Set(ref _accent, value)) OnPropertyChanged(nameof(AccentBrush)); }
    }

    public Brush AccentBrush
    {
        get
        {
            var b = new SolidColorBrush(_accent);
            b.Freeze();
            return b;
        }
    }

    /// <summary>Called when the online lookup setting changes.</summary>
    public void Refresh() => Reload();

    /// <summary>Works it all out again, even for the same song (a null key would count as "nothing playing, done").</summary>
    private void Reload()
    {
        _key = Stale;
        Update();
    }

    private const string Stale = "stale:";

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.NowPlaying) or nameof(PlayerService.CurrentStation))
        {
            if (!_named) OnPropertyChanged(nameof(SongText));
            _debounce.Stop();
            _debounce.Start();
        }
    }

    private void Update()
    {
        var station = _player.CurrentStation;
        var track = station?.Track;
        var text = _player.NowPlaying?.Trim() ?? "";
        bool online = _settings.Current.AlbumArtLookup;

        // A cover found by name for a song the station doesn't name lasts until the station sends something new,
        // another station plays, or the song has had time to end
        if (_manual is { } m)
        {
            if (online && track == null && station != null && m.StationUrl == station.StreamUrl && m.Text == text
                && DateTime.UtcNow < m.Until)
            {
                ShowManual(m);
                return;
            }
            EndManual();
        }

        (string Artist, string Title)? song;
        string? artist, title;
        List<Reading> readings = [];
        if (track != null)
        {
            // A music file: its tags say what it is
            song = string.IsNullOrWhiteSpace(track.Artist) ? null : (track.Artist!, track.Title);
            artist = track.Artist;
            title = track.Title;
        }
        else
        {
            // Read the way this station is known to name its songs. "Title by Artist" shows that way only once a cover
            // has shown the station uses it ("Stand by Me" alone isn't a song by "Me").
            readings = Readings(text, station);
            song = readings.Count > 0 && (readings[0].Order != SongOrder.TitleByArtist || OrderOf(station) == SongOrder.TitleByArtist)
                ? (readings[0].Artist, readings[0].Title) : null;
            artist = song?.Artist;
            title = song?.Title ?? (text.Length == 0 ? null : text);
        }

        // Where a picked cover is kept: the song, else the music file, else (only once a cover was found by name
        // for it) the very text the station sends
        string? songKey = song != null ? Normalize(song.Value.Artist) + "|" + Normalize(song.Value.Title) : null;
        string? pickKey = songKey ?? (track != null ? "file:" + track.Path : text.Length > 0 ? TextKey(text) : null);
        var pick = online && pickKey != null && _picks.TryGetValue(pickKey, out var p) ? p : null;
        if (pick == null && songKey == null && track == null) pickKey = null;

        // Names typed in when the cover was found by name win over what the station or the file says
        bool named = pick is { Artist: not null } or { Title: not null };
        if (named)
        {
            artist = pick!.Artist;
            title = pick.Title;
            song = (pick.Artist ?? "", pick.Title ?? "");
        }
        SetSong(artist, title, named);

        // Text that might read as "Title by Artist": look it up, to find out
        bool probe = song == null && pickKey == null && readings.Count > 0 && online;
        string? key = track != null ? "file:" + track.Path : pickKey ?? (probe ? "read:" + TextKey(text) : null);
        bool lookup = (song != null || probe) && online;
        if (key == _key && (Art != null || (!lookup && track == null))) return;
        _key = key;
        _songKey = songKey;
        _pickKey = pickKey;
        _song = song;
        CoverNote = null;
        OnPropertyChanged(nameof(CanFindAnother));
        _cts?.Cancel();
        _cts = null;
        if (key == null)
        {
            Clear();
            return;
        }

        // A cover picked for this song comes first; "no cover" was a pick too
        if (pick != null)
        {
            if (pick.ImageUrl.Length == 0)
            {
                if (track == null)
                {
                    Apply(null, null);
                    return;
                }
                // For a music file, its own cover
                Clear();
                var own = new CancellationTokenSource();
                _cts = own;
                _ = ShowFileCoverAsync(key, track, null, own.Token);
                return;
            }
            Clear();
            var picked = new CancellationTokenSource();
            _cts = picked;
            _ = ShowCoverAsync(key, new Cover(pick.ImageUrl, pick.Album, pick.Year), picked.Token);
            return;
        }

        // Then a music file's own cover, and the online one if it has none
        if (track != null)
        {
            Clear();
            var local = new CancellationTokenSource();
            _cts = local;
            _ = ShowFileCoverAsync(key, track, lookup ? song : null, local.Token);
            return;
        }

        if (!lookup)
        {
            Clear();
            return;
        }
        if (_cache.TryGetValue(key!, out var cached))
        {
            if (cached == null) Apply(null, null);
            else if (_images.TryGetValue(cached.ImageUrl, out var image)) Apply(cached, image);
            else
            {
                Clear();
                var reload = new CancellationTokenSource();
                _cts = reload;
                _ = ReloadAsync(key!, cached, reload.Token);
            }
            return;
        }
        Clear();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = LookupAsync(key!, readings, cts.Token, station: station);
    }

    private async Task ReloadAsync(string key, ArtInfo info, CancellationToken ct)
    {
        IsLooking = true;
        ImageSource? image = null;
        try { image = await LoadImageAsync(info.ImageUrl, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) { Log.Info($"Album art reload failed: {ex.Message}"); }
        if (ct.IsCancellationRequested) return;
        if (image != null) RememberImage(info.ImageUrl, image);
        if (_key == key) Apply(image != null ? info : null, image);
    }

    private void RememberImage(string url, ImageSource image)
    {
        if (_images.ContainsKey(url)) return;
        _images[url] = image;
        _imageOrder.Enqueue(url);
        while (_imageOrder.Count > 16) _images.Remove(_imageOrder.Dequeue());
    }

    private void SetSong(string? artist, string? title, bool named)
    {
        Artist = artist;
        Title = title;
        _named = named;
        OnPropertyChanged(nameof(SongText));
        OnPropertyChanged(nameof(CanSearchByName));
        OnPropertyChanged(nameof(NeedsCover));
    }

    private static string TextKey(string text) => "text:" + Normalize(text);

    private void ShowManual(ManualSong m)
    {
        SetSong(m.Artist, m.Title, named: true);
        var key = "named:" + m.Cover.ImageUrl;
        if (key == _key && Art != null) return;
        _key = key;
        _songKey = null;
        _pickKey = null;
        _song = null;
        CoverNote = null;
        OnPropertyChanged(nameof(CanFindAnother));
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        Clear();
        _ = ShowCoverAsync(key, m.Cover, cts.Token);
    }

    private void EndManual()
    {
        _manual = null;
        _manualTimer.Stop();
    }

    private void Clear()
    {
        Art = null;
        Album = null;
        Year = null;
        Accent = DefaultAccent;
        IsLooking = false;
        _shownUrl = null;
        ApplyFileDetails();
    }

    private void Apply(ArtInfo? info, ImageSource? image)
    {
        Art = image;
        Album = info?.Album;
        Year = info?.Year;
        Accent = info?.Accent ?? DefaultAccent;
        IsLooking = false;
        _shownUrl = image != null && info != null && info.ImageUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? info.ImageUrl : null;
        ApplyFileDetails();
    }

    /// <summary>A music file's tags know its album and year better than a search does.</summary>
    private void ApplyFileDetails()
    {
        if (_player.CurrentStation?.Track is not { } track) return;
        if (!string.IsNullOrWhiteSpace(track.Album)) Album = track.Album;
        if (track.Year > 0) Year = track.Year.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Shows a music file's own cover, or, when it has none, the one found online (if allowed).</summary>
    private async Task ShowFileCoverAsync(string key, Models.MusicTrack track, (string Artist, string Title)? search, CancellationToken ct)
    {
        IsLooking = true;
        ImageSource? image = null;
        try { if (LocalArt != null) image = await LocalArt(track); }
        catch (Exception ex) { Log.Info($"Reading the cover of {track.Path} failed: {ex.Message}"); }
        if (ct.IsCancellationRequested || _key != key) return;
        if (image != null)
        {
            Apply(new ArtInfo("file:" + track.Path, null, null, PickAccent(image)), image);
            return;
        }
        if (search is not { } s)
        {
            Apply(null, null);
            return;
        }
        var songKey = Normalize(s.Artist) + "|" + Normalize(s.Title);
        if (_cache.TryGetValue(songKey, out var cached) && cached != null && _images.TryGetValue(cached.ImageUrl, out var known))
        {
            Apply(cached, known);
            return;
        }
        await LookupAsync(songKey, [new Reading(s.Artist, s.Title, SongOrder.ArtistTitle)], ct, showFor: key);
    }

    /// <summary>Loads one cover from its address and shows it, if the song hasn't changed meanwhile.</summary>
    private async Task<bool> ShowCoverAsync(string key, Cover cover, CancellationToken ct)
    {
        IsLooking = true;
        ImageSource? image = null;
        try { image = _images.TryGetValue(cover.ImageUrl, out var known) ? known : await LoadImageAsync(cover.ImageUrl, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
        catch (Exception ex) { Log.Info($"Loading a cover failed: {ex.Message}"); }
        if (ct.IsCancellationRequested || _key != key) return false;
        if (image == null)
        {
            IsLooking = false;
            return false;
        }
        RememberImage(cover.ImageUrl, image);
        Apply(new ArtInfo(cover.ImageUrl, cover.Album, cover.Year, PickAccent(image)), image);
        return true;
    }

    // ------------------------------------------------------------------ a different cover

    /// <summary>
    /// Shows the next of the covers found for the song that's playing: every match on iTunes and Deezer, then the
    /// artist's other albums. After the last one comes the song with no cover (a music file's own cover, or the
    /// station's logo), then round again. The pick is remembered for the song.
    /// </summary>
    public async void FindAnother()
    {
        if (!CanFindAnother || _song is not { } song || _pickKey is not { } songKey || _key is not { } key) return;
        // Names typed in when the cover was found by name stay with whichever cover is picked
        var names = _picks.TryGetValue(songKey, out var picked) && (picked.Artist != null || picked.Title != null) ? picked : null;
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var ct = cts.Token;
        _isFinding = true;
        OnPropertyChanged(nameof(CanFindAnother));
        try
        {
            if (!_options.TryGetValue(songKey, out var options))
            {
                IsLooking = true;
                CoverNote = "Looking for other covers…";
                options = await FindCoversAsync(song.Artist, song.Title, ct);
                if (ct.IsCancellationRequested) return;
                if (_options.Count > 50) _options.Clear();
                _options[songKey] = options;
                IsLooking = false;
            }
            if (_key != key) return;
            if (options.Count == 0)
            {
                CoverNote = "No other covers found";
                return;
            }

            int current = _shownUrl == null ? -1 : options.FindIndex(o => o.ImageUrl == _shownUrl);
            bool showingNone = _shownUrl == null;
            // From no cover (or the file's own) to the first; from the last back to none
            int next = showingNone ? 0 : current + 1;
            bool isFile = _player.CurrentStation?.Track != null;
            while (next < options.Count)
            {
                if (await ShowCoverAsync(key, options[next], ct))
                {
                    var c = options[next];
                    Pick(songKey, new CoverPick(c.ImageUrl, c.Album, c.Year, names?.Artist, names?.Title));
                    CoverNote = $"Cover {next + 1} of {options.Count}" + (string.IsNullOrEmpty(c.Album) ? "" : $" · {c.Album}");
                    return;
                }
                if (ct.IsCancellationRequested || _key != key) return;
                options.RemoveAt(next); // it wouldn't load; skip it from now on
            }

            if (isFile)
            {
                // Back to the file's own cover (or the online one it falls back to)
                if (names != null) Pick(songKey, new CoverPick("", null, null, names.Artist, names.Title));
                else
                {
                    _picks.Remove(songKey);
                    SavePicks();
                }
                Reload();
                CoverNote = "Back to the song's own cover";
            }
            else
            {
                Pick(songKey, new CoverPick("", null, null, names?.Artist, names?.Title));
                Apply(null, null);
                CoverNote = options.Count == 1 ? "No other covers · station logo" : "No cover · station logo";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Info($"Looking for other covers failed: {ex.Message}");
            CoverNote = "Couldn't look for other covers";
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) IsLooking = false;
            _isFinding = false;
            OnPropertyChanged(nameof(CanFindAnother));
        }
    }

    private void Pick(string songKey, CoverPick pick)
    {
        _picks[songKey] = pick;
        _cache.Remove(songKey);
        SavePicks();
    }

    private void SavePicks()
    {
        try { JsonStore.Save(PicksFile, _picks); }
        catch (Exception ex) { Log.Error("Saving cover picks failed", ex); }
    }

    /// <summary>
    /// Every cover the song might have, one per album: matches for the artist and title on iTunes, then Deezer, then
    /// the artist's other albums, then the song under another spelling of the artist. Only the artist and title are
    /// sent.
    /// </summary>
    private async Task<List<Cover>> FindCoversAsync(string artist, string title, CancellationToken ct)
    {
        var itunes = await ItunesCoversAsync(artist, title, 50, ct);
        var deezer = await DeezerCoversAsync(artist, title, 50, ct);
        var list = new List<Cover>();
        var urls = new HashSet<string>();
        var albums = new HashSet<string>();
        var ranked = new[] { BothMatch, ArtistMatch, TitleMatch }
            .SelectMany(score => itunes.Where(c => c.Score == score).Concat(deezer.Where(c => c.Score == score)));
        foreach (var (cover, _) in ranked)
        {
            if (list.Count >= 12) break;
            var album = Normalize(cover.Album ?? "") is { Length: > 0 } a ? a : cover.ImageUrl;
            if (!urls.Add(cover.ImageUrl) || !albums.Add(album)) continue;
            list.Add(cover);
        }
        return list;
    }

    /// <summary>
    /// Looks up the song's cover, trying each way of reading what the station sends in turn: the way it's known to
    /// name songs first. When another way finds the cover, the station is read that way from now on, starting with
    /// this song.
    /// </summary>
    private async Task LookupAsync(string key, IReadOnlyList<Reading> readings, CancellationToken ct, string? showFor = null,
        Models.Station? station = null)
    {
        IsLooking = true;
        ArtInfo? info = null;
        ImageSource? image = null;
        Reading? match = null;
        try
        {
            foreach (var r in readings)
            {
                var found = await SearchItunesAsync(r.Artist, r.Title, ct) ?? await SearchDeezerAsync(r.Artist, r.Title, ct);
                if (found == null) continue;
                image = await LoadImageAsync(found.Value.ImageUrl, ct);
                if (image != null)
                {
                    info = new ArtInfo(found.Value.ImageUrl, found.Value.Album, found.Value.Year, PickAccent(image));
                    RememberImage(info.ImageUrl, image);
                    match = r;
                }
                break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            var first = readings.Count > 0 ? $"{readings[0].Artist} - {readings[0].Title}" : key;
            Log.Info($"Album art lookup failed for \"{first}\": {ex.Message}");
        }
        if (ct.IsCancellationRequested) return;
        Remember(key, info);
        if (match != null && station != null && match.Order != OrderOf(station))
        {
            // The station names its songs another way: show this one that way, with its cover, and read the rest so
            if (match.Order == SongOrder.ArtistTitle) _orders.Remove(station.StreamUrl);
            else _orders[station.StreamUrl] = match.Order;
            SaveOrders();
            Log.Info($"Reading the songs on {station.Name} as {match.Order}");
            Remember(SongKey(match.Artist, match.Title), info);
            if (_key == (showFor ?? key)) Reload();
            return;
        }
        if (_key == (showFor ?? key)) Apply(info, image);
    }

    private void Remember(string key, ArtInfo? info)
    {
        if (!_cache.ContainsKey(key)) _cacheOrder.Enqueue(key);
        _cache[key] = info;
        while (_cacheOrder.Count > 300) _cache.Remove(_cacheOrder.Dequeue());
    }

    private static string SongKey(string artist, string title) => Normalize(artist) + "|" + Normalize(title);

    private void SaveOrders()
    {
        try { JsonStore.Save(OrdersFile, _orders); }
        catch (Exception ex) { Log.Error("Saving how stations name their songs failed", ex); }
    }

    // ------------------------------------------------------------------ how stations name songs

    /// <summary>How a station names the song in what it sends.</summary>
    public enum SongOrder { ArtistTitle, TitleArtist, TitleByArtist }

    /// <summary>One way of reading what a station sends as a song.</summary>
    private sealed record Reading(string Artist, string Title, SongOrder Order);

    private SongOrder OrderOf(Models.Station? station) =>
        station != null && _orders.TryGetValue(station.StreamUrl, out var order) ? order : SongOrder.ArtistTitle;

    /// <summary>
    /// The ways what the station sends might name the song: "Artist - Title", "Title - Artist", or "Title by Artist"
    /// (as in "Dreams by Fleetwood Mac - Station"), with the way the station is known to use first.
    /// </summary>
    private List<Reading> Readings(string text, Models.Station? station)
    {
        var list = new List<Reading>();
        if (Parse(text, station?.Name) is { } song)
        {
            list.Add(new Reading(song.Artist, song.Title, SongOrder.ArtistTitle));
            list.Add(new Reading(song.Title, song.Artist, SongOrder.TitleArtist));
        }
        if (ParseBy(text, station?.Name) is { } by) list.Add(new Reading(by.Artist, by.Title, SongOrder.TitleByArtist));
        var known = OrderOf(station);
        int i = list.FindIndex(r => r.Order == known);
        if (i > 0)
        {
            var first = list[i];
            list.RemoveAt(i);
            list.Insert(0, first);
        }
        return list;
    }

    private static readonly Regex TitleBy = new(@"^(.+)\s+by\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// "Title by Artist", alone or as one part of what the station sends; the last "by" splits them, so "Stand by Me
    /// by Ben E. King" is Ben E. King's. Null when no part reads that way.
    /// </summary>
    private static (string Artist, string Title)? ParseBy(string? text, string? stationName)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 4) return null;
        text = Regex.Replace(text, @"^(now playing|np|on air)\s*[:\-]\s*", "", RegexOptions.IgnoreCase);
        if (NotASong.IsMatch(text)) return null;
        foreach (var part in text.Split(Separators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!string.IsNullOrWhiteSpace(stationName) && part.Contains(stationName, StringComparison.OrdinalIgnoreCase)) continue;
            var m = TitleBy.Match(part);
            if (m.Success) return (m.Groups[2].Value.Trim(), m.Groups[1].Value.Trim());
        }
        return null;
    }

    // ------------------------------------------------------------------ parsing

    public static (string Artist, string Title)? Parse(string? text, string? stationName)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 4) return null;
        text = Regex.Replace(text, @"^(now playing|np|on air)\s*[:\-]\s*", "", RegexOptions.IgnoreCase);
        if (NotASong.IsMatch(text)) return null;
        if (!string.IsNullOrWhiteSpace(stationName) && text.Contains(stationName, StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var sep in Separators)
        {
            int i = text.IndexOf(sep, StringComparison.Ordinal);
            if (i <= 0) continue;
            var artist = text[..i].Trim();
            var title = text[(i + sep.Length)..].Trim();
            if (artist.Length == 0 || title.Length == 0) return null;
            return (artist, title);
        }
        return null;
    }

    private static string Normalize(string s)
    {
        s = Bracketed.Replace(s, "");
        s = Featuring.Replace(s, "");
        var formD = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        var result = sb.ToString().Trim();
        return result.StartsWith("the ") ? result[4..] : result;
    }

    private static string SearchText(string s) => Featuring.Replace(Bracketed.Replace(s, ""), "").Trim();

    /// <summary>
    /// The same name, or one that starts with the other ("Prince" and "Prince and the Revolution", "Song" and
    /// "Song - 2011 Remaster"). A single word inside a longer name isn't enough: "Band" isn't "Test Band".
    /// </summary>
    private static bool Matches(string wanted, string found)
    {
        var a = Normalize(wanted);
        var b = Normalize(found);
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;
        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        if (longer.StartsWith(shorter + " ", StringComparison.Ordinal)) return true;
        return shorter.Contains(' ') && $" {longer} ".Contains($" {shorter} ", StringComparison.Ordinal);
    }

    private static bool ArtistMatches(string wanted, string found)
    {
        if (Matches(wanted, found)) return true;
        // "Artist A & Artist B" or "A, B": accept a match on the first named artist.
        var first = Regex.Split(wanted, @"\s*(?:&|,|/| x | and )\s*", RegexOptions.IgnoreCase)[0];
        return first.Length >= 3 && Matches(first, found);
    }

    // ------------------------------------------------------------------ online lookups

    private async Task<(string ImageUrl, string? Album, string? Year)?> SearchItunesAsync(string artist, string title, CancellationToken ct) =>
        (await ItunesCoversAsync(artist, title, 10, ct)).Where(c => c.Score == BothMatch).Select(c => ((string, string?, string?)?)(c.Cover.ImageUrl, c.Cover.Album, c.Cover.Year)).FirstOrDefault();

    private async Task<(string ImageUrl, string? Album, string? Year)?> SearchDeezerAsync(string artist, string title, CancellationToken ct) =>
        (await DeezerCoversAsync(artist, title, 10, ct)).Where(c => c.Score == BothMatch).Select(c => ((string, string?, string?)?)(c.Cover.ImageUrl, c.Cover.Album, c.Cover.Year)).FirstOrDefault();

    // How well a search result fits the song: artist and title, the artist only (another of their albums), or the
    // title by the artist under another name (as in "OMD" and "Orchestral Manoeuvres in the Dark")
    private const int BothMatch = 2, ArtistMatch = 1, TitleMatch = 0;

    private static int? Score(string artist, string title, string foundArtist, string foundTitle)
    {
        bool a = ArtistMatches(artist, foundArtist), t = Matches(title, foundTitle);
        return a && t ? BothMatch : a ? ArtistMatch : t && SameArtistOtherName(artist, foundArtist) ? TitleMatch : null;
    }

    private static readonly HashSet<string> SmallWords = new(StringComparer.Ordinal) { "and", "of", "in", "the", "a", "n", "feat", "ft", "with" };

    /// <summary>
    /// Whether two artist names could be the same act: one is the other's initials ("OMD", "ELO"), or they share a
    /// word ("Florence + the Machine" and "Florence and the Machine"). Another act's song of the same name is not.
    /// </summary>
    private static bool SameArtistOtherName(string wanted, string found)
    {
        var a = Normalize(wanted).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var b = Normalize(found).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (a.Length == 0 || b.Length == 0) return false;
        if (a.Where(w => w.Length >= 3 && !SmallWords.Contains(w)).Intersect(b, StringComparer.Ordinal).Any()) return true;
        return IsInitials(a, b) || IsInitials(b, a);

        static bool IsInitials(string[] shortName, string[] longName)
        {
            var compact = string.Concat(shortName);
            if (compact.Length < 2 || longName.Length < 2) return false;
            var initials = string.Concat(longName.Where(w => !SmallWords.Contains(w)).Select(w => w[0]));
            var allInitials = string.Concat(longName.Select(w => w[0]));
            return compact == initials || compact == allInitials;
        }
    }

    /// <summary>iTunes results that fit the song, scored.</summary>
    private async Task<List<(Cover Cover, int Score)>> ItunesCoversAsync(string artist, string title, int limit, CancellationToken ct) =>
        Scored(await ItunesSearchAsync($"{SearchText(artist)} {SearchText(title)}", limit, ct), artist, title);

    /// <summary>Deezer results that fit the song, scored.</summary>
    private async Task<List<(Cover Cover, int Score)>> DeezerCoversAsync(string artist, string title, int limit, CancellationToken ct) =>
        Scored(await DeezerSearchAsync(limit > 10
            ? $"{SearchText(artist)} {SearchText(title)}"
            : $"artist:\"{SearchText(artist)}\" track:\"{SearchText(title)}\"", limit, ct), artist, title);

    private static List<(Cover Cover, int Score)> Scored(List<CoverChoice> found, string artist, string title)
    {
        var list = new List<(Cover, int)>();
        foreach (var c in found)
        {
            if (Score(artist, title, c.Artist, c.Title) is { } score) list.Add((new Cover(c.ImageUrl, c.Album, c.Year), score));
        }
        return list;
    }

    /// <summary>Songs found on iTunes, with their covers.</summary>
    private async Task<List<CoverChoice>> ItunesSearchAsync(string term, int limit, CancellationToken ct)
    {
        var found = new List<CoverChoice>();
        var url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&media=music&entity=song&limit={limit}";
        using var doc = await GetJsonAsync(url, ct);
        if (doc == null || !doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return found;
        foreach (var r in results.EnumerateArray())
        {
            var art = Text(r, "artworkUrl100");
            if (string.IsNullOrEmpty(art)) continue;
            var date = Text(r, "releaseDate");
            int? seconds = r.TryGetProperty("trackTimeMillis", out var ms) && ms.ValueKind == JsonValueKind.Number
                && ms.TryGetInt64(out var millis) && millis > 0 ? (int)(millis / 1000) : null;
            found.Add(new CoverChoice(Text(r, "artistName") ?? "", Text(r, "trackName") ?? "", Text(r, "collectionName"),
                date?.Length >= 4 ? date[..4] : null, art.Replace("100x100bb", "600x600bb"), art.Replace("100x100bb", "200x200bb"),
                seconds));
        }
        return found;
    }

    /// <summary>Songs found on Deezer, with their covers.</summary>
    private async Task<List<CoverChoice>> DeezerSearchAsync(string query, int limit, CancellationToken ct)
    {
        var found = new List<CoverChoice>();
        using var doc = await GetJsonAsync($"https://api.deezer.com/search?q={Uri.EscapeDataString(query)}&limit={limit}", ct);
        if (doc == null || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return found;
        foreach (var r in data.EnumerateArray())
        {
            if (!r.TryGetProperty("album", out var album) || album.ValueKind != JsonValueKind.Object) continue;
            var art = Text(album, "cover_xl");
            if (string.IsNullOrEmpty(art)) continue;
            var artist = r.TryGetProperty("artist", out var ar) && ar.ValueKind == JsonValueKind.Object ? Text(ar, "name") : null;
            int? seconds = r.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number
                && d.TryGetInt32(out var s) && s > 0 ? s : null;
            found.Add(new CoverChoice(artist ?? "", Text(r, "title") ?? "", Text(album, "title"), null, art,
                Text(album, "cover_medium") ?? art, seconds));
        }
        return found;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // ------------------------------------------------------------------ find the cover by name

    /// <summary>
    /// Starts "Find the cover by name" for what's playing now: the names to begin with, and where the pick will go.
    /// Null when nothing is playing or covers aren't looked up online.
    /// </summary>
    public CoverSearch? BeginSearch()
    {
        var station = _player.CurrentStation;
        if (station == null || !_settings.Current.AlbumArtLookup) return null;
        var text = _player.NowPlaying?.Trim() ?? "";
        var (artist, title) = _named || _song != null ? (_artist ?? "", _title ?? "") : Guess(text, station);
        return new CoverSearch(artist, title, _pickKey, station.StreamUrl, text, DateTime.UtcNow);
    }

    /// <summary>A first guess at the names from what the station sends when it isn't "Artist - Title".</summary>
    private static (string Artist, string Title) Guess(string text, Models.Station station)
    {
        if (station.Track is { } track) return ("", track.Title ?? "");
        if (!string.IsNullOrWhiteSpace(station.Name))
            text = Regex.Replace(text, Regex.Escape(station.Name), "", RegexOptions.IgnoreCase).Trim(' ', '-', '|', ':', '·', '–', '—', '~');
        if (text.Length < 2 || NotASong.IsMatch(text)) return ("", "");
        if (Parse(text, null) is { } song) return song;
        var by = Regex.Match(text, @"^(.+?)\s+by\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return by.Success ? (by.Groups[2].Value.Trim(), by.Groups[1].Value.Trim()) : ("", text);
    }

    /// <summary>
    /// Covers for a song typed in by the user, best first: the song by that artist, the artist's other albums, then
    /// the song by others; when little fits, whatever else the search found. Either name may be left out. Only what
    /// was typed is sent, to iTunes and Deezer. Throws when neither could be reached.
    /// </summary>
    public async Task<List<CoverChoice>> SearchByNameAsync(string artist, string title, CancellationToken ct)
    {
        artist = artist.Trim();
        title = title.Trim();
        var term = $"{SearchText(artist)} {SearchText(title)}".Trim();
        int failed = 0;
        Exception? error = null;
        async Task<List<CoverChoice>> Safely(Task<List<CoverChoice>> search)
        {
            try { return await search; }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                failed++;
                error = ex;
                Log.Info($"Cover search failed: {ex.Message}");
                return new();
            }
        }
        var itunes = Safely(ItunesSearchAsync(term, 50, ct));
        var deezer = Safely(DeezerSearchAsync(term, 50, ct));
        var found = (await itunes).Concat(await deezer).ToList();
        ct.ThrowIfCancellationRequested();
        if (failed == 2) throw new HttpRequestException("Couldn't reach iTunes or Deezer", error);

        int Rank(CoverChoice c)
        {
            bool a = artist.Length > 0 && ArtistMatches(artist, c.Artist);
            bool t = title.Length > 0 && Matches(title, c.Title);
            if (artist.Length > 0 && title.Length > 0) return a && t ? 0 : a ? 1 : t ? 2 : 3;
            return a || t ? 0 : 3;
        }

        var list = new List<CoverChoice>();
        var urls = new HashSet<string>();
        var albums = new HashSet<string>();
        foreach (var (c, rank) in found.Select(c => (c, Rank(c))).OrderBy(x => x.Item2)) // iTunes first within each rank
        {
            if (list.Count >= 12 || (rank == 3 && list.Count >= 6)) break;
            var album = Normalize(c.Artist) + "|" + (Normalize(c.Album ?? "") is { Length: > 0 } name ? name : c.ImageUrl);
            if (!urls.Add(c.ImageUrl) || !albums.Add(album)) continue;
            list.Add(c);
        }
        return list;
    }

    /// <summary>A small copy of a cover, to choose from. It isn't kept on disk.</summary>
    public async Task<ImageSource?> LoadThumbAsync(string url, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var data = await _http.GetByteArrayAsync(url, timeout.Token);
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(data);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 200;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Info($"Loading a cover to choose from failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Shows the cover chosen in "Find the cover by name", with the names typed (spelled as the service spells them,
    /// when they're the same). For a song the station names, a music file, or a station text that names the song, the
    /// pick is remembered for next time; otherwise it lasts until the station sends something new, another station
    /// plays, or the song has had time to end. Returns false when the cover wouldn't load.
    /// </summary>
    public async Task<bool> UseChoiceAsync(CoverSearch search, CoverChoice choice, string artist, string title)
    {
        artist = artist.Trim();
        title = title.Trim();
        ImageSource? image = null;
        try { image = _images.TryGetValue(choice.ImageUrl, out var known) ? known : await LoadImageAsync(choice.ImageUrl, CancellationToken.None); }
        catch (Exception ex) { Log.Info($"Loading the chosen cover failed: {ex.Message}"); }
        if (image == null) return false;
        RememberImage(choice.ImageUrl, image);

        string? artistName = artist.Length == 0 ? NullIfEmpty(choice.Artist)
            : Normalize(artist) == Normalize(choice.Artist) ? choice.Artist : artist;
        string? titleName = title.Length == 0 ? null
            : Normalize(title) == Normalize(choice.Title) ? SearchText(choice.Title) : title;

        // A station text that names the song (as in "Dreams by Fleetwood Mac") is as good as the song, so the pick is kept
        var pickKey = search.PickKey;
        if (pickKey == null && search.Text.Length > 0 && titleName != null && Normalize(titleName) is { Length: > 0 } t
            && $" {Normalize(search.Text)} ".Contains($" {t} ", StringComparison.Ordinal))
            pickKey = TextKey(search.Text);

        bool stillPlaying = _player.CurrentStation?.StreamUrl == search.StationUrl && (_player.NowPlaying?.Trim() ?? "") == search.Text;
        if (pickKey != null)
        {
            Pick(pickKey, new CoverPick(choice.ImageUrl, choice.Album, choice.Year, artistName, titleName));
            _options.Remove(pickKey);
        }
        else if (stillPlaying)
        {
            // The song's length when it's the song that was found, else a typical one, counted from when the search
            // began; at least another minute
            var seconds = choice.Seconds is > 30 and < 1800 && titleName != null && Matches(titleName, choice.Title) ? choice.Seconds.Value : 240;
            var until = search.Began.AddSeconds(seconds);
            if (until < DateTime.UtcNow.AddMinutes(1)) until = DateTime.UtcNow.AddMinutes(1);
            _manual = new ManualSong(search.StationUrl, search.Text, artistName, titleName,
                new Cover(choice.ImageUrl, choice.Album, choice.Year), until);
            _manualTimer.Stop();
            _manualTimer.Interval = until - DateTime.UtcNow + TimeSpan.FromSeconds(1);
            _manualTimer.Start();
        }
        if (stillPlaying) Reload();
        return true;

        static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;
    }

    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var resp = await _http.GetAsync(url, timeout.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        await using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
    }

    private async Task<ImageSource?> LoadImageAsync(string url, CancellationToken ct)
    {
        var file = Path.Combine(AppPaths.ArtDir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))) + ".jpg");
        byte[]? data = null;
        if (File.Exists(file))
        {
            data = await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false);
        }
        else
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var resp = await _http.GetAsync(url, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            data = await resp.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            if (data.Length is 0 or > 5_000_000) return null;
            try
            {
                await File.WriteAllBytesAsync(file, data, CancellationToken.None).ConfigureAwait(false);
                TrimCache();
            }
            catch { }
        }
        try
        {
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(data);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 600;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            try { File.Delete(file); } catch { }
            return null;
        }
    }

    /// <summary>Keeps the cover cache to the newest 400 images.</summary>
    private static void TrimCache()
    {
        var files = new DirectoryInfo(AppPaths.ArtDir).GetFiles("*.jpg");
        if (files.Length <= 400) return;
        foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - 400))
        {
            try { f.Delete(); } catch { }
        }
    }

    /// <summary>The most colorful of the cover's average tones, brightened enough to read as an accent.</summary>
    public static Color PickAccent(ImageSource image)
    {
        if (image is not BitmapSource src) return DefaultAccent;
        try
        {
            var small = new TransformedBitmap(src, new ScaleTransform(16.0 / src.PixelWidth, 16.0 / src.PixelHeight));
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var px = new byte[w * h * 4];
            bgra.CopyPixels(px, w * 4, 0);
            double bestScore = -1;
            Color best = DefaultAccent;
            for (int i = 0; i < px.Length; i += 4)
            {
                var c = Color.FromRgb(px[i + 2], px[i + 1], px[i]);
                var (hue, sat, light) = ToHsl(c);
                double score = sat * (1 - Math.Abs(light - 0.5) * 1.6);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = FromHsl(hue, Math.Max(sat, 0.55), Math.Clamp(light, 0.5, 0.62));
                }
            }
            return bestScore < 0.12 ? DefaultAccent : best;
        }
        catch
        {
            return DefaultAccent;
        }
    }

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min;
        if (d < 1e-6) return (0, 0, l);
        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h / 6, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        double q2 = l < 0.5 ? l * (1 + s) : l + s - l * s, p2 = 2 * l - q2;
        return Color.FromRgb((byte)(Hue(p2, q2, h + 1.0 / 3) * 255), (byte)(Hue(p2, q2, h) * 255), (byte)(Hue(p2, q2, h - 1.0 / 3) * 255));
    }

    private sealed record ArtInfo(string ImageUrl, string? Album, string? Year, Color Accent);

    private sealed record Cover(string ImageUrl, string? Album, string? Year);

    /// <summary>
    /// A cover picked for a song (saved in covers.json); an empty address means no cover. Artist and Title are the
    /// names typed in when it was found by name, shown in place of what the station sends.
    /// </summary>
    public sealed record CoverPick(string ImageUrl, string? Album, string? Year, string? Artist = null, string? Title = null);

    private sealed record ManualSong(string StationUrl, string Text, string? Artist, string? Title, Cover Cover, DateTime Until);
}

/// <summary>A song found by "Find the cover by name", with its cover.</summary>
public sealed record CoverChoice(string Artist, string Title, string? Album, string? Year, string ImageUrl, string ThumbUrl, int? Seconds);

/// <summary>"Find the cover by name" for the song playing when it began.</summary>
public sealed record CoverSearch(string Artist, string Title, string? PickKey, string StationUrl, string Text, DateTime Began)
{
    /// <summary>The pick will be remembered for the next time the song plays.</summary>
    public bool IsRemembered => PickKey != null;
}
