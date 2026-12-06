using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// The songs someone liked while they played (the heart button), with the artist, album, cover, station and time.
/// Unlike the song history, nothing drops off. Kept in liked.json, with the covers in their own folder.
/// </summary>
public sealed class LikedSongsService : ObservableObject
{
    private readonly PlayerService _player;
    private readonly AlbumArtService _art;
    private readonly DispatcherTimer _saveTimer;

    public LikedSongsService(PlayerService player, AlbumArtService art)
    {
        _player = player;
        _art = art;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) => SaveNow();
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.NowPlaying) or nameof(PlayerService.CurrentStation)) RaiseCurrent();
        };
        // A cover that turns up after the song was liked is kept with it too
        _art.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AlbumArtService.Art) or nameof(AlbumArtService.Album)) CompleteCurrent();
        };
    }

    public ObservableCollection<LikedSong> Songs { get; } = new();

    public event EventHandler? Changed;

    public void Load()
    {
        var list = JsonStore.Load<List<LikedSong>>(AppPaths.LikedFile);
        Songs.Clear();
        if (list == null) return;
        foreach (var s in list.Where(s => !string.IsNullOrWhiteSpace(s.Line)).OrderByDescending(s => s.Time)) Songs.Add(s);
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        try { JsonStore.Save(AppPaths.LikedFile, Songs.ToList(), indented: true); }
        catch (Exception ex) { Log.Error("Could not save the liked songs", ex); }
    }

    private void Save()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
        Changed?.Invoke(this, EventArgs.Empty);
        RaiseCurrent();
    }

    // ------------------------------------------------------------------ the song that's playing

    /// <summary>A song with a name is playing, so it can be liked.</summary>
    public bool CanLikeCurrent => _player.CurrentStation != null && !string.IsNullOrWhiteSpace(_player.NowPlaying);

    /// <summary>The song that's playing is one of the liked songs.</summary>
    public bool IsCurrentLiked => Find(_player.NowPlaying) != null;

    /// <summary>"Like this song" or "Unlike this song", for tooltips and menus.</summary>
    public string CurrentLikeText => !CanLikeCurrent ? "Like this song (the station hasn't said what's playing)"
        : IsCurrentLiked ? "Liked: click to remove it from your liked songs" : "Like this song";

    private void RaiseCurrent()
    {
        OnPropertyChanged(nameof(CanLikeCurrent));
        OnPropertyChanged(nameof(IsCurrentLiked));
        OnPropertyChanged(nameof(CurrentLikeText));
        // The heart buttons' commands ask again whether there's a song to like
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Likes the song that's playing, or unlikes it if it's liked already. Returns whether it's liked now.</summary>
    public bool ToggleCurrent()
    {
        if (!CanLikeCurrent) return false;
        if (Find(_player.NowPlaying) is { } liked)
        {
            Remove(liked);
            return false;
        }
        LikeCurrent();
        return true;
    }

    private void LikeCurrent()
    {
        var station = _player.CurrentStation!;
        var line = _player.NowPlaying!.Trim();
        var song = new LikedSong { Line = line, StationId = station.Id, StationName = station.Track != null ? "My music" : station.Name };
        if (station.Track is { } track)
        {
            song.Artist = NullIfEmpty(track.Artist);
            song.Title = NullIfEmpty(track.Title);
            song.Album = NullIfEmpty(track.Album);
        }
        else if (AlbumArtService.Parse(line, station.Name) is { } parsed)
        {
            song.Artist = NullIfEmpty(parsed.Artist);
            song.Title = NullIfEmpty(parsed.Title);
        }
        Songs.Insert(0, song);
        CompleteCurrent();
        Save();
    }

    /// <summary>Adds the album, year and cover the album art lookup found, once it has, to the liked song that's playing.</summary>
    private void CompleteCurrent()
    {
        if (Find(_player.NowPlaying) is not { } song || !_art.HasSong) return;
        // Only what was found for this very song (the lookup may still be on the previous one)
        if (!Same(_art.SongText, song.Line) && !(song.Title != null && Same(_art.Title, song.Title))) return;
        bool changed = false;
        if (song.Album == null && !string.IsNullOrEmpty(_art.Album)) { song.Album = _art.Album; changed = true; }
        if (song.Year == null && !string.IsNullOrEmpty(_art.Year)) { song.Year = _art.Year; changed = true; }
        if (song.Artist == null && !string.IsNullOrEmpty(_art.Artist)) { song.Artist = _art.Artist; changed = true; }
        if (song.Cover == null && _art.Art is BitmapSource image && SaveCover(song, image)) changed = true;
        if (changed)
        {
            song.Refresh();
            Save();
        }
    }

    private static bool SaveCover(LikedSong song, BitmapSource image)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LikedCoversDir);
            double scale = Math.Min(1, 300.0 / Math.Max(image.PixelWidth, image.PixelHeight));
            BitmapSource small = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
            var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
            encoder.Frames.Add(BitmapFrame.Create(small));
            var name = song.Id + ".jpg";
            using (var file = File.Create(Path.Combine(AppPaths.LikedCoversDir, name))) encoder.Save(file);
            song.Cover = name;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Could not keep a liked song's cover", ex);
            return false;
        }
    }

    // ------------------------------------------------------------------ the list

    public LikedSong? Find(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        return Songs.FirstOrDefault(s => Same(s.Line, line));
    }

    public void Remove(LikedSong song)
    {
        if (!Songs.Remove(song)) return;
        DeleteCover(song);
        Save();
    }

    public void Clear()
    {
        foreach (var s in Songs) DeleteCover(s);
        Songs.Clear();
        Save();
    }

    private static void DeleteCover(LikedSong song)
    {
        if (song.Cover == null) return;
        try { File.Delete(Path.Combine(AppPaths.LikedCoversDir, song.Cover)); } catch { }
    }

    /// <summary>Likes a song from the song history.</summary>
    public void Like(TrackHistoryEntry entry)
    {
        if (Find(entry.Title) != null) return;
        var song = new LikedSong { Line = entry.Title, StationId = entry.StationId, StationName = entry.StationName, Time = entry.Time };
        if (AlbumArtService.Parse(entry.Title, entry.StationName) is { } parsed)
        {
            song.Artist = NullIfEmpty(parsed.Artist);
            song.Title = NullIfEmpty(parsed.Title);
        }
        Songs.Insert(0, song);
        var ordered = Songs.OrderByDescending(s => s.Time).ToList();
        Songs.Clear();
        foreach (var s in ordered) Songs.Add(s);
        Save();
    }

    private static bool Same(string? a, string? b) =>
        a != null && b != null && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string s) =>
        string.Join(' ', s.Replace('–', '-').Replace('—', '-').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
