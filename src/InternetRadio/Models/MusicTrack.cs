using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using InternetRadio.Infrastructure;
using InternetRadio.Services;

namespace InternetRadio.Models;

/// <summary>
/// A song file on this PC, from a folder the user added (or added on its own), with what its tags say. The player
/// plays it as a <see cref="Models.Station"/> whose <see cref="Station.Track"/> points back here.
/// </summary>
public sealed class MusicTrack : ObservableObject
{
    private Station? _station;
    private string? _id;
    private string? _ratingKey, _keyArtist, _keyTitle, _keyPath;

    public string Path { get; set; } = "";
    public long Size { get; set; }
    public DateTime Modified { get; set; }

    public string Title { get; set; } = "";
    public string? Artist { get; set; }
    public string? AlbumArtist { get; set; }
    public string? Album { get; set; }
    public string? Genre { get; set; }
    public int Year { get; set; }
    public int TrackNumber { get; set; }
    public double Seconds { get; set; }

    /// <summary>In kbps, when the file says.</summary>
    public int Bitrate { get; set; }

    /// <summary>"music:" and a hash of the path: the same file always gets the same id.</summary>
    [JsonIgnore]
    public string Id => _id ??= "music:" + Convert.ToHexString(
        SHA1.HashData(Encoding.UTF8.GetBytes(Path.ToUpperInvariant())))[..16].ToLowerInvariant();

    /// <summary>"MP3", "FLAC"…</summary>
    [JsonIgnore] public string Format => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();

    [JsonIgnore] public string LengthText => FormatTime(Seconds);

    [JsonIgnore] public string YearText => Year > 0 ? Year.ToString(CultureInfo.InvariantCulture) : "";

    [JsonIgnore] public string TrackText => TrackNumber > 0 ? TrackNumber.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>The folder the file is in, for when it has no album tag.</summary>
    [JsonIgnore] public string FolderName => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path) ?? "") ?? "";

    /// <summary>"Artist - Title", as a station would announce it.</summary>
    [JsonIgnore] public string SongLine => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";

    /// <summary>What screen readers say for the song's row.</summary>
    public override string ToString() => SongLine;

    /// <summary>What the song's rating is kept under: its artist and title (or the file, when it has no artist).</summary>
    [JsonIgnore]
    public string RatingKey
    {
        get
        {
            if (_ratingKey == null || !ReferenceEquals(_keyArtist, Artist) || !ReferenceEquals(_keyTitle, Title) || !ReferenceEquals(_keyPath, Path))
            {
                (_keyArtist, _keyTitle, _keyPath) = (Artist, Title, Path);
                _ratingKey = SongKey.For(this);
            }
            return _ratingKey;
        }
    }

    /// <summary>The user's rating, 0 (none) to 5 stars in quarter steps.</summary>
    [JsonIgnore]
    public double Rating
    {
        get => SongRatingsService.Shared?.Get(RatingKey) ?? 0;
        set => SongRatingsService.Shared?.Set(RatingKey, value, Artist, Title);
    }

    /// <summary>The rating changed somewhere else (the player bar, another page).</summary>
    public void RaiseRating() => OnPropertyChanged(nameof(Rating));

    /// <summary>Who to sort and group by: the album's artist, or the song's.</summary>
    [JsonIgnore] public string SortArtist => AlbumArtist ?? Artist ?? "";

    /// <summary>The file as something the player can play. The name is the album (or the folder), like a station's.</summary>
    [JsonIgnore]
    public Station Station => _station ??= new Station
    {
        Id = Id,
        Name = !string.IsNullOrWhiteSpace(Album) ? Album! : FolderName.Length > 0 ? FolderName : "My music",
        StreamUrl = Path,
        Tags = Genre,
        Codec = Format,
        Bitrate = Bitrate,
        Track = this,
    };

    public static string FormatTime(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds)) return "";
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}

/// <summary>What music.json holds: the folders and files the user added, and what was found in them.</summary>
public sealed class MusicData
{
    public List<string> Folders { get; set; } = new();

    /// <summary>Files added one at a time, outside the folders.</summary>
    public List<string> Files { get; set; } = new();

    /// <summary>Songs in the folders that the user removed; scans leave them out.</summary>
    public List<string> Excluded { get; set; } = new();

    public List<MusicTrack> Tracks { get; set; } = new();
}
