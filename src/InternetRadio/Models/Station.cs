using System.Text.Json.Serialization;
using InternetRadio.Infrastructure;

namespace InternetRadio.Models;

public sealed class Station : ObservableObject
{
    private string _name = "";
    private string _streamUrl = "";
    private string? _homepage;
    private string? _faviconUrl;
    private string? _country;
    private string? _countryCode;
    private string? _state;
    private string? _language;
    private string? _tags;
    private string? _codec;
    private int _bitrate;
    private bool _isFavorite;
    private DateTime? _lastPlayed;
    private int _playCount;
    private string? _notes;
    private bool? _isOnline;
    private DateTime? _lastChecked;
    private bool _isCurrent;
    private bool _inLibrary;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Radio Browser station UUID, when the station came from the online directory.</summary>
    public string? RadioBrowserId { get; set; }

    public string Name
    {
        get => _name;
        set { if (Set(ref _name, value?.Trim() ?? "")) OnPropertyChanged(nameof(Initials)); }
    }

    public string StreamUrl { get => _streamUrl; set => Set(ref _streamUrl, value?.Trim() ?? ""); }
    public string? Homepage { get => _homepage; set => Set(ref _homepage, value); }
    public string? FaviconUrl { get => _faviconUrl; set => Set(ref _faviconUrl, value); }

    public string? Country
    {
        get => _country;
        set { if (Set(ref _country, value)) OnPropertyChanged(nameof(Details)); }
    }

    public string? CountryCode { get => _countryCode; set => Set(ref _countryCode, value); }

    /// <summary>State, province or region, as the directory lists it (free text, e.g. "Texas" or "Dallas, TX").</summary>
    public string? State { get => _state; set => Set(ref _state, value); }

    /// <summary>Where the station broadcasts from, when the directory knows it.</summary>
    public double? Latitude { get; set; }

    public double? Longitude { get; set; }

    public string? Language
    {
        get => _language;
        set { if (Set(ref _language, value)) OnPropertyChanged(nameof(Details)); }
    }

    public string? Tags
    {
        get => _tags;
        set
        {
            if (!Set(ref _tags, value)) return;
            OnPropertyChanged(nameof(TagsDisplay));
            OnPropertyChanged(nameof(PrimaryGenre));
        }
    }

    public string? Codec
    {
        get => _codec;
        set { if (Set(ref _codec, value)) OnPropertyChanged(nameof(Quality)); }
    }

    public int Bitrate
    {
        get => _bitrate;
        set { if (Set(ref _bitrate, value)) OnPropertyChanged(nameof(Quality)); }
    }

    public bool IsFavorite { get => _isFavorite; set => Set(ref _isFavorite, value); }
    public DateTime DateAdded { get; set; } = DateTime.Now;
    public DateTime? LastPlayed { get => _lastPlayed; set => Set(ref _lastPlayed, value); }
    public int PlayCount { get => _playCount; set => Set(ref _playCount, value); }
    public string? Notes { get => _notes; set => Set(ref _notes, value); }

    /// <summary>Result of the last health check (null = never checked).</summary>
    public bool? IsOnline { get => _isOnline; set => Set(ref _isOnline, value); }

    public DateTime? LastChecked { get => _lastChecked; set => Set(ref _lastChecked, value); }

    // ----- runtime-only -----

    [JsonIgnore]
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }

    /// <summary>The station is in the library; Recently played and Most played also show ones that aren't.</summary>
    [JsonIgnore]
    public bool InLibrary { get => _inLibrary; set => Set(ref _inLibrary, value); }

    /// <summary>For a song from My music: the file. Null for a radio station.</summary>
    [JsonIgnore] public MusicTrack? Track { get; init; }

    [JsonIgnore] public bool IsLocal => Track != null;

    /// <summary>
    /// How the user rated the station: 0 (not rated) to 5 stars, in quarter steps. Kept in station-ratings.json by
    /// the station's directory id or stream address, so every copy of the station shows the same stars.
    /// </summary>
    [JsonIgnore]
    public double Rating
    {
        get => Services.StationRatingsService.Shared?.Get(this) ?? 0;
        set => Services.StationRatingsService.Shared?.Set(this, value);
    }

    public void RaiseRating() => OnPropertyChanged(nameof(Rating));

    [JsonIgnore] public string TagsDisplay => string.Join(", ", SplitTags(Tags).Take(6));

    public override string ToString() => Name;
    [JsonIgnore] public string PrimaryGenre => SplitTags(Tags).FirstOrDefault() ?? "";
    [JsonIgnore] public string Quality => FormatQuality(Codec, Bitrate);
    [JsonIgnore] public string Initials => MakeInitials(Name);

    [JsonIgnore]
    public string Details => string.Join(" · ", new[] { Country, Language }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public static IEnumerable<string> SplitTags(string? tags) =>
        (tags ?? "").Split(',', ';').Select(t => t.Trim()).Where(t => t.Length > 0);

    public static string FormatQuality(string? codec, int bitrate)
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(codec) && !codec.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase))
            parts.Add(codec.ToUpperInvariant());
        if (bitrate > 0) parts.Add($"{bitrate} kbps");
        return string.Join(" · ", parts);
    }

    public static string MakeInitials(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var words = name.Split(new[] { ' ', '-', '_', '.', '|', '/' }, StringSplitOptions.RemoveEmptyEntries)
                        .Where(w => char.IsLetterOrDigit(w[0])).ToArray();
        if (words.Length == 0) return name.Trim()[..1].ToUpperInvariant();
        if (words.Length == 1) return words[0].Length > 1 ? words[0][..2].ToUpperInvariant() : words[0].ToUpperInvariant();
        return (words[0][..1] + words[1][..1]).ToUpperInvariant();
    }

    /// <summary>Copy of the user-editable fields, for the edit dialog.</summary>
    public Station CloneForEdit() => new()
    {
        Id = Id,
        RadioBrowserId = RadioBrowserId,
        Name = Name,
        StreamUrl = StreamUrl,
        Homepage = Homepage,
        FaviconUrl = FaviconUrl,
        Country = Country,
        CountryCode = CountryCode,
        Language = Language,
        Tags = Tags,
        Codec = Codec,
        Bitrate = Bitrate,
        IsFavorite = IsFavorite,
        Notes = Notes,
    };

    public void CopyEditableFrom(Station other)
    {
        Name = other.Name;
        StreamUrl = other.StreamUrl;
        Homepage = other.Homepage;
        FaviconUrl = other.FaviconUrl;
        Country = other.Country;
        Language = other.Language;
        Tags = other.Tags;
        Codec = other.Codec;
        Bitrate = other.Bitrate;
        IsFavorite = other.IsFavorite;
        Notes = other.Notes;
    }
}
