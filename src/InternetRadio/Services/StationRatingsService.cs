using System.Windows.Threading;
using InternetRadio.Controls;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>A station's rating, as kept in station-ratings.json.</summary>
public sealed class StationRating
{
    public string? Name { get; set; }

    /// <summary>The station's id in the Radio Browser directory, when it came from there.</summary>
    public string? RadioBrowserId { get; set; }

    public string? StreamUrl { get; set; }

    /// <summary>0.25 to 5, in quarter stars.</summary>
    public double Stars { get; set; }

    public DateTime Rated { get; set; } = DateTime.Now;
}

/// <summary>
/// How the user rated their stations, from a quarter star to five stars. A rating belongs to the station (its
/// directory id, or its stream address), not to one copy of it: rate a station in Local stations and it keeps its
/// stars when it's added to the library, and the other way round. Kept in station-ratings.json.
/// </summary>
public sealed class StationRatingsService
{
    private readonly DispatcherTimer _saveTimer;
    private List<StationRating> _ratings = new();
    private Dictionary<string, StationRating> _byId = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, StationRating> _byUrl = new(StringComparer.OrdinalIgnoreCase);

    public StationRatingsService()
    {
        Shared = this;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) => SaveNow();
    }

    /// <summary>The one the stations read their ratings from.</summary>
    public static StationRatingsService? Shared { get; private set; }

    /// <summary>A station's rating changed.</summary>
    public event EventHandler? Changed;

    public int Count => _ratings.Count;

    public void Load()
    {
        var list = JsonStore.Load<List<StationRating>>(AppPaths.StationRatingsFile);
        _ratings = list?.Where(r => r.Stars > 0 && (!string.IsNullOrWhiteSpace(r.RadioBrowserId) || !string.IsNullOrWhiteSpace(r.StreamUrl))).ToList()
                   ?? new List<StationRating>();
        Index();
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        try { JsonStore.Save(AppPaths.StationRatingsFile, _ratings, indented: true); }
        catch (Exception ex) { Log.Error("Could not save the station ratings", ex); }
    }

    /// <summary>A station's rating (0 when it hasn't been rated).</summary>
    public double Get(Station station) => Find(station)?.Stars ?? 0;

    /// <summary>Rates a station; 0 takes its rating away.</summary>
    public void Set(Station station, double stars)
    {
        stars = StarRating.Snap(stars);
        var rating = Find(station);
        if (Math.Abs((rating?.Stars ?? 0) - stars) < 0.001) return;
        if (stars <= 0)
        {
            if (rating != null) _ratings.Remove(rating);
        }
        else
        {
            if (rating == null) _ratings.Add(rating = new StationRating());
            rating.Name = station.Name;
            if (!string.IsNullOrWhiteSpace(station.RadioBrowserId)) rating.RadioBrowserId = station.RadioBrowserId;
            if (!string.IsNullOrWhiteSpace(station.StreamUrl)) rating.StreamUrl = station.StreamUrl;
            rating.Stars = stars;
            rating.Rated = DateTime.Now;
        }
        Index();
        _saveTimer.Stop();
        _saveTimer.Start();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The rating for a station: by its directory id, or failing that its stream address.</summary>
    private StationRating? Find(Station station)
    {
        if (!string.IsNullOrWhiteSpace(station.RadioBrowserId) && _byId.TryGetValue(station.RadioBrowserId!, out var byId)) return byId;
        return !string.IsNullOrWhiteSpace(station.StreamUrl) && _byUrl.TryGetValue(LibraryService.NormalizeUrl(station.StreamUrl), out var byUrl)
            ? byUrl : null;
    }

    private void Index()
    {
        _byId = new(StringComparer.OrdinalIgnoreCase);
        _byUrl = new(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _ratings)
        {
            if (!string.IsNullOrWhiteSpace(r.RadioBrowserId)) _byId[r.RadioBrowserId!] = r;
            if (!string.IsNullOrWhiteSpace(r.StreamUrl)) _byUrl[LibraryService.NormalizeUrl(r.StreamUrl!)] = r;
        }
    }
}
