using System.Windows.Threading;
using InternetRadio.Controls;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>A song's rating, as kept in ratings.json.</summary>
public sealed class SongRating
{
    public string? Artist { get; set; }
    public string? Title { get; set; }
    /// <summary>0.25 to 5, in quarter stars.</summary>
    public double Stars { get; set; }
    public DateTime Rated { get; set; } = DateTime.Now;
}

/// <summary>
/// How the user rated their songs, from a quarter star to five stars. A rating belongs to the song (its artist and
/// title), wherever it's heard: rate a song on the radio and it shows the same stars in My music, Liked songs and
/// the song history. Kept in ratings.json; the music files themselves aren't changed.
/// </summary>
public sealed class SongRatingsService : ObservableObject
{
    private readonly PlayerService _player;
    private readonly DispatcherTimer _saveTimer;
    private Dictionary<string, SongRating> _ratings = new(StringComparer.Ordinal);

    public SongRatingsService(PlayerService player)
    {
        _player = player;
        Shared = this;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) => SaveNow();
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.NowPlaying) or nameof(PlayerService.CurrentStation)) RaiseCurrent();
        };
    }

    /// <summary>The one the song models read their ratings from.</summary>
    public static SongRatingsService? Shared { get; private set; }

    /// <summary>A song's rating changed (its key).</summary>
    public event EventHandler<string>? Changed;

    public int Count => _ratings.Count;

    public void Load()
    {
        var map = JsonStore.Load<Dictionary<string, SongRating>>(AppPaths.RatingsFile);
        _ratings = map == null ? new(StringComparer.Ordinal)
            : new(map.Where(p => p.Value.Stars > 0), StringComparer.Ordinal);
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        try { JsonStore.Save(AppPaths.RatingsFile, _ratings, indented: true); }
        catch (Exception ex) { Log.Error("Could not save the song ratings", ex); }
    }

    /// <summary>A song's rating (0 when it hasn't been rated).</summary>
    public double Get(string? key) => key != null && _ratings.TryGetValue(key, out var r) ? r.Stars : 0;

    /// <summary>Rates a song; 0 takes its rating away.</summary>
    public void Set(string? key, double stars, string? artist = null, string? title = null)
    {
        if (key == null) return;
        stars = StarRating.Snap(stars);
        if (Math.Abs(Get(key) - stars) < 0.001) return;
        if (stars <= 0) _ratings.Remove(key);
        else _ratings[key] = new SongRating { Artist = artist, Title = title, Stars = stars };
        _saveTimer.Stop();
        _saveTimer.Start();
        Changed?.Invoke(this, key);
        if (key == CurrentKey) OnPropertyChanged(nameof(CurrentRating));
        OnPropertyChanged(nameof(Count));
    }

    // ------------------------------------------------------------------ the song that's playing

    /// <summary>The song that's playing, as a rating key (null when the station hasn't said what's on).</summary>
    public string? CurrentKey
    {
        get
        {
            var station = _player.CurrentStation;
            if (station?.Track is { } track) return SongKey.For(track);
            if (station == null || string.IsNullOrWhiteSpace(_player.NowPlaying)) return null;
            return SongKey.ForLine(_player.NowPlaying, station.Name);
        }
    }

    /// <summary>A song with a name is playing, so it can be rated.</summary>
    public bool CanRateCurrent => CurrentKey != null;

    /// <summary>The playing song's rating, for the stars in the player bar and on the radio.</summary>
    public double CurrentRating
    {
        get => Get(CurrentKey);
        set
        {
            var station = _player.CurrentStation;
            if (station?.Track is { } track) Set(SongKey.For(track), value, track.Artist, track.Title);
            else if (station != null && SongKey.ForLine(_player.NowPlaying, station.Name) is { } key)
            {
                var parsed = AlbumArtService.Parse(_player.NowPlaying, station.Name);
                Set(key, value, parsed?.Artist, parsed?.Title ?? _player.NowPlaying?.Trim());
            }
        }
    }

    private void RaiseCurrent()
    {
        OnPropertyChanged(nameof(CanRateCurrent));
        OnPropertyChanged(nameof(CurrentRating));
    }
}

/// <summary>
/// What identifies a song for its rating: its artist and title (in lower case, spaces and dashes tidied), or the whole
/// line a station sent when it can't be split. A file with no artist is rated by its path.
/// </summary>
public static class SongKey
{
    public static string? For(string? artist, string? title, string? line)
    {
        if (!string.IsNullOrWhiteSpace(artist) && !string.IsNullOrWhiteSpace(title)) return Normalize(artist) + " - " + Normalize(title);
        if (!string.IsNullOrWhiteSpace(line)) return Normalize(line);
        return string.IsNullOrWhiteSpace(title) ? null : Normalize(title);
    }

    public static string For(MusicTrack track) =>
        !string.IsNullOrWhiteSpace(track.Artist) && !string.IsNullOrWhiteSpace(track.Title)
            ? Normalize(track.Artist) + " - " + Normalize(track.Title)
            : "file:" + track.Path.ToLowerInvariant();

    /// <summary>A song as a station announced it ("Artist - Title").</summary>
    public static string? ForLine(string? line, string? stationName)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var parsed = AlbumArtService.Parse(line, stationName);
        return parsed is { } p ? For(p.Artist, p.Title, line) : Normalize(line);
    }

    private static string Normalize(string s) =>
        string.Join(' ', s.Replace('–', '-').Replace('—', '-').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
}
