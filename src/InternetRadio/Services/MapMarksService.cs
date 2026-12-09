using System.IO;
using System.Windows.Threading;
using InternetRadio.Infrastructure;

namespace InternetRadio.Services;

/// <summary>
/// The stations clicked on the world map, so their dots show it: a line through the dot, or the dot in another color.
/// A station is known by its directory ID and by its stream, so it's the same dot in "Your stations", in "Every
/// station" and on the radio's map. Kept in map-marks.json, so an export carries it.
/// </summary>
public sealed class MapMarksService
{
    public const string LineStyle = "Line", ColorStyle = "Color";

    private readonly SettingsService _settings;
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _saveTimer;

    public MapMarksService(SettingsService settings)
    {
        _settings = settings;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _saveTimer.Tick += (_, _) => SaveNow();
    }

    public static string FilePath => Path.Combine(AppPaths.DataDir, "map-marks.json");

    /// <summary>The marks changed, or how they look.</summary>
    public event EventHandler? Changed;

    /// <summary>Clicking a dot marks it. Off, clicks leave no mark; the marks already made stay.</summary>
    public bool Enabled
    {
        get => _settings.Current.MapMarkClicked;
        set
        {
            if (value == Enabled) return;
            _settings.Current.MapMarkClicked = value;
            _settings.Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A marked dot changes color, rather than getting a line through it (the default).</summary>
    public bool UsesColor
    {
        get => _settings.Current.MapMarkStyle == ColorStyle;
        set
        {
            if (value == UsesColor) return;
            _settings.Current.MapMarkStyle = value ? ColorStyle : LineStyle;
            _settings.Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The marks are kept but not shown: every dot looks as if it hadn't been clicked.</summary>
    public bool Hidden
    {
        get => _settings.Current.MapMarksHidden;
        set
        {
            if (value == Hidden) return;
            _settings.Current.MapMarksHidden = value;
            _settings.Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool HasAny => _keys.Count > 0;

    public void Load()
    {
        _keys.Clear();
        if (JsonStore.Load<List<string>>(FilePath) is { } keys)
            foreach (string k in keys) if (!string.IsNullOrWhiteSpace(k)) _keys.Add(k);
    }

    public bool IsMarked(MapStation s) =>
        (s.MarkId is { } id && _keys.Contains(id)) || (s.MarkUrl is { } url && _keys.Contains(url));

    /// <summary>A dot was clicked: marks it, when marking is on.</summary>
    public void Mark(MapStation s)
    {
        if (!Enabled) return;
        bool added = false;
        if (s.MarkId is { } id) added |= _keys.Add(id);
        if (s.MarkUrl is { } url) added |= _keys.Add(url);
        if (added) Saved();
    }

    public void Unmark(MapStation s)
    {
        bool removed = false;
        if (s.MarkId is { } id) removed |= _keys.Remove(id);
        if (s.MarkUrl is { } url) removed |= _keys.Remove(url);
        if (removed) Saved();
    }

    public void Clear()
    {
        if (_keys.Count == 0) return;
        _keys.Clear();
        Saved();
    }

    /// <summary>"12 clicked (11%) · 98 not clicked yet (89%) · 110 of your stations on the map" (the three parts joined by <paramref name="separator"/>).</summary>
    public string CountText(IReadOnlyList<MapStation> all, bool everyStation, string separator = " · ")
    {
        int total = all.Count, clicked = HasAny ? all.Count(IsMarked) : 0, left = total - clicked;
        string what = everyStation ? "stations on the map" : "of your stations on the map";
        return $"{clicked:N0} clicked ({Percent(clicked, total)}){separator}{left:N0} not clicked yet ({Percent(left, total)}){separator}{total:N0} {what}";
    }

    /// <summary>"12%", "0.4%", "less than 0.1%": one decimal near the ends, and never 0% or 100% unless it is.</summary>
    public static string Percent(int part, int total)
    {
        if (total <= 0 || part <= 0) return "0%";
        if (part >= total) return "100%";
        double p = part * 100.0 / total;
        if (p < 0.1) return "less than 0.1%";
        if (p > 99.9) return "more than 99.9%";
        return (p < 10 || p > 90 ? Math.Round(p, 1) : Math.Round(p)).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + "%";
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        try
        {
            if (_keys.Count == 0) File.Delete(FilePath);
            else JsonStore.Save(FilePath, _keys.Order(StringComparer.Ordinal).ToList());
        }
        catch (Exception ex) { Log.Error("Could not save the stations clicked on the map", ex); }
    }

    private void Saved()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
