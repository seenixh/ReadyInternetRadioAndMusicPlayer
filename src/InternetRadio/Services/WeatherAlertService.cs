using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>How serious an alert is: advisories and statements, watches, then warnings and emergencies.</summary>
public enum AlertLevel { Advisory, Watch, Warning }

/// <summary>One active alert for the user's area from the US National Weather Service.</summary>
public sealed class WeatherAlert
{
    public required string Id { get; init; }

    /// <summary>What it is, such as "Severe Thunderstorm Warning".</summary>
    public required string Event { get; init; }

    public string? Headline { get; init; }
    public string? Description { get; init; }
    public string? Instruction { get; init; }

    /// <summary>The counties or zones it covers.</summary>
    public string? Area { get; init; }

    /// <summary>When it ends (or, failing that, when the message expires); null when the service doesn't say.</summary>
    public DateTimeOffset? Ends { get; init; }

    public AlertLevel Level { get; init; }

    /// <summary>The service's rating: "Extreme", "Severe", "Moderate", "Minor" or "Unknown".</summary>
    public string? Severity { get; init; }

    /// <summary>The earlier messages this one updates: an update is the same alert, not a new one.</summary>
    public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();

    /// <summary>
    /// A warning the service rates severe or extreme, such as a tornado, severe thunderstorm or flash flood warning: what
    /// can interrupt the broadcast. Watches can be rated severe too, but they only say a storm may come.
    /// </summary>
    public bool IsSevere => IsWarningRated("Severe");

    /// <summary>A warning the service rates extreme: the most dangerous, such as some tornado warnings.</summary>
    public bool IsExtreme => IsWarningRated("Extreme");

    private bool IsWarningRated(string severity) =>
        Level == AlertLevel.Warning && string.Equals(Severity, severity, StringComparison.OrdinalIgnoreCase);

    public Color Color => WeatherAlertService.ColorOf(Level);
    public Brush Brush => WeatherAlertService.BrushOf(Level);

    public string UntilText
    {
        get
        {
            if (Ends is not { } ends) return "until further notice";
            var local = ends.LocalDateTime;
            string time = Clock.Time(local);
            if (local.Date == DateTime.Today) return $"until {time}";
            if (local.Date == DateTime.Today.AddDays(1)) return $"until tomorrow at {time}";
            return $"until {local.ToString("dddd", CultureInfo.CurrentCulture)} at {time}";
        }
    }

    /// <summary>"Until 7:00 PM": under the alert's name on the Local weather page.</summary>
    public string UntilLine => char.ToUpperInvariant(UntilText[0]) + UntilText[1..];

    /// <summary>"Flood Watch until 7:00 PM": for menus and tooltips.</summary>
    public string Summary => $"{Event} {UntilText}";

    public bool HasInstruction => !string.IsNullOrWhiteSpace(Instruction);
}

/// <summary>
/// Checks the US National Weather Service for weather alerts at the user's area, every few minutes while it's turned
/// on. Only the area's coordinates, already rounded to about 10 km, are sent. New alerts make the radio's WX light
/// blink until the user has seen them; the light then stays on until the alerts end.
/// </summary>
public sealed class WeatherAlertService : ObservableObject
{
    public const string WarningsOnly = "Warnings", WarningsAndWatches = "Watches", Everything = "All";

    /// <summary>Which warnings interrupt the broadcast, by the service's rating.</summary>
    public const string SevereAndExtreme = "Both", ExtremeOnly = "Extreme", SevereOnly = "Severe";
    public static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(5);

    /// <summary>Where the National Weather Service issues alerts: the US and its territories.</summary>
    private static readonly HashSet<string> Covered = new(StringComparer.OrdinalIgnoreCase) { "US", "PR", "GU", "VI", "AS", "MP", "UM" };

    private static readonly Color WarningColor = Color.FromRgb(0xFF, 0x3B, 0x30),
        WatchColor = Color.FromRgb(0xFF, 0x9F, 0x0A), AdvisoryColor = Color.FromRgb(0xFF, 0xD6, 0x0A);

    private static readonly Dictionary<AlertLevel, Brush> Brushes = new()
    {
        [AlertLevel.Warning] = Frozen(WarningColor),
        [AlertLevel.Watch] = Frozen(WatchColor),
        [AlertLevel.Advisory] = Frozen(AdvisoryColor),
    };

    private readonly WeatherService _weather;
    private readonly SettingsService _settings;
    private readonly HttpClient _http;
    private readonly DispatcherTimer _timer;
    private readonly HashSet<string> _seen = new();
    private readonly HashSet<string> _announced = new();
    private List<WeatherAlert> _all = new();
    private IReadOnlyList<WeatherAlert> _shown = Array.Empty<WeatherAlert>();
    private DateTime? _checked;
    private string? _checkedFor;
    private string? _error;
    private bool _checking;
    private CancellationTokenSource? _cts;

    /// <summary>The alerts, their seen state or the settings changed: the WX lights and lists show it.</summary>
    public event EventHandler? Changed;

    /// <summary>Alerts that weren't there before arrived: for a notification.</summary>
    public event EventHandler<IReadOnlyList<WeatherAlert>>? Arrived;

    public WeatherAlertService(WeatherService weather, SettingsService settings, HttpClient http)
    {
        _weather = weather;
        _settings = settings;
        _http = http;
        _timer = new DispatcherTimer { Interval = CheckEvery };
        _timer.Tick += (_, _) => _ = CheckAsync();
        // A new area: check it straight away
        _weather.Changed += (_, _) =>
        {
            if (IsEnabled && Point != _checkedFor) _ = CheckAsync();
        };
    }

    private AppSettings S => _settings.Current;

    public bool IsEnabled => S.WeatherAlerts;

    /// <summary><see cref="WarningsOnly"/>, <see cref="WarningsAndWatches"/> or <see cref="Everything"/>.</summary>
    public string Level => S.WeatherAlertLevel is WarningsOnly or Everything ? S.WeatherAlertLevel : WarningsAndWatches;

    public bool Notifies => S.WeatherAlertNotify;

    /// <summary>A severe warning that arrives while the radio plays switches it to the local weather.</summary>
    public bool Interrupts => S.WeatherAlertInterrupt;

    /// <summary><see cref="SevereAndExtreme"/>, <see cref="ExtremeOnly"/> or <see cref="SevereOnly"/>.</summary>
    public string InterruptsFor =>
        S.WeatherAlertInterruptFor is ExtremeOnly or SevereOnly ? S.WeatherAlertInterruptFor : SevereAndExtreme;

    /// <summary>The alert is one that interrupts the broadcast, with interrupting on.</summary>
    public bool Interrupting(WeatherAlert alert) => Interrupts && InterruptsFor switch
    {
        ExtremeOnly => alert.IsExtreme,
        SevereOnly => alert.IsSevere,
        _ => alert.IsSevere || alert.IsExtreme,
    };

    /// <summary>The active alerts at the level chosen, the most serious first.</summary>
    public IReadOnlyList<WeatherAlert> Alerts => _shown;

    public WeatherAlert? Top => _shown.Count > 0 ? _shown[0] : null;
    public bool HasAlerts => _shown.Count > 0;

    /// <summary>An alert the user hasn't seen yet: the WX light blinks.</summary>
    public bool HasUnseen => _shown.Any(a => !Knows(_seen, a));

    /// <summary>The alert, or an earlier message it updates, is in the set.</summary>
    private static bool Knows(HashSet<string> ids, WeatherAlert alert) =>
        ids.Contains(alert.Id) || alert.References.Any(ids.Contains);

    private static void Remember(HashSet<string> ids, WeatherAlert alert)
    {
        ids.Add(alert.Id);
        foreach (var id in alert.References) ids.Add(id);
    }

    public bool IsCovered => Covered.Contains(_weather.CountryCode);

    /// <summary>The area as the service takes it: "latitude,longitude", or null when the area has no coordinates.</summary>
    private string? Point => _weather.HasCoordinates
        ? string.Create(CultureInfo.InvariantCulture, $"{_weather.Area.Latitude:0.0###},{_weather.Area.Longitude:0.0###}")
        : null;

    public string Status
    {
        get
        {
            if (!IsEnabled) return "Weather alerts are off.";
            if (!IsCovered) return "Weather alerts come from the US National Weather Service, so they're only for the United States.";
            if (Point == null) return "Set your area by ZIP code, or with Use my location, on the Local weather page to get alerts.";
            if (_checked == null) return _error != null ? $"Couldn't check for alerts: {_error}." : "Checking for weather alerts…";
            string when = Clock.Time(_checked.Value);
            if (_error != null) return $"Couldn't check for alerts: {_error}. Last checked at {when}.";
            return _shown.Count switch
            {
                0 => $"No alerts for your area. Checked at {when}.",
                1 => $"1 alert for your area. Checked at {when}.",
                var n => $"{n} alerts for your area. Checked at {when}.",
            };
        }
    }

    /// <summary>A word or two for menus: "Off", "None", "2 alerts".</summary>
    public string ShortStatus =>
        !IsEnabled ? "Off" : !IsCovered ? "US only" : Point == null ? "No area" : _shown.Count switch
        {
            0 => _checked == null ? "Checking" : "None",
            1 => "1 alert",
            var n => $"{n} alerts",
        };

    public static Color ColorOf(AlertLevel level) => level switch
    {
        AlertLevel.Warning => WarningColor,
        AlertLevel.Watch => WatchColor,
        _ => AdvisoryColor,
    };

    public static Brush BrushOf(AlertLevel level) => Brushes[level];

    // ------------------------------------------------------------------ settings

    /// <summary>Starts checking when the app starts, if alerts are on.</summary>
    public void Start()
    {
        if (!IsEnabled) return;
        _timer.Start();
        _ = CheckAsync();
    }

    public void SetEnabled(bool on)
    {
        if (on == IsEnabled) return;
        S.WeatherAlerts = on;
        _settings.Save();
        if (on)
        {
            _timer.Start();
            _ = CheckAsync();
        }
        else
        {
            _timer.Stop();
            _cts?.Cancel();
            _all = new List<WeatherAlert>();
            _checked = null;
            _checkedFor = null;
            _error = null;
        }
        Publish();
    }

    public void SetLevel(string level)
    {
        S.WeatherAlertLevel = level is WarningsOnly or Everything ? level : WarningsAndWatches;
        _settings.Save();
        Publish();
    }

    public void SetNotifies(bool on)
    {
        S.WeatherAlertNotify = on;
        _settings.Save();
        Raise();
    }

    public void SetInterrupts(bool on)
    {
        S.WeatherAlertInterrupt = on;
        _settings.Save();
        Raise();
    }

    public void SetInterruptsFor(string which)
    {
        S.WeatherAlertInterruptFor = which is ExtremeOnly or SevereOnly ? which : SevereAndExtreme;
        _settings.Save();
        Raise();
    }

    /// <summary>The user has seen the alerts (pressed WX, or looked at them): the light stops blinking and stays on.</summary>
    public void MarkSeen()
    {
        if (!HasUnseen) return;
        foreach (var alert in _shown) Remember(_seen, alert);
        Raise();
    }

    // ------------------------------------------------------------------ checking

    public async Task CheckAsync()
    {
        if (_checking) return;
        if (!IsEnabled || !IsCovered || Point is not { } point)
        {
            _all = new List<WeatherAlert>();
            Publish();
            return;
        }
        _checking = true;
        _cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = _cts.Token;
        List<WeatherAlert>? found = null;
        string? error = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.weather.gov/alerts/active?status=actual&point={point}");
            request.Headers.Accept.ParseAdd("application/geo+json");
            using var response = await _http.SendAsync(request, token);
            if (!response.IsSuccessStatusCode) error = $"the weather service answered {(int)response.StatusCode}";
            else
            {
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                found = Parse(doc.RootElement);
            }
        }
        catch (OperationCanceledException)
        {
            error = "the weather service didn't answer";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            error = ex is JsonException ? "the weather service's answer couldn't be read" : "no connection to the weather service";
            Log.Error("Checking weather alerts failed", ex);
        }
        finally
        {
            _checking = false;
        }

        // Turned off, or the area changed, while it was checking
        if (!IsEnabled) return;
        if (Point != point)
        {
            _ = CheckAsync();
            return;
        }
        _error = error;
        if (found != null)
        {
            _all = found;
            _checked = DateTime.Now;
            _checkedFor = point;
        }
        Publish();
    }

    /// <summary>The alerts in the service's GeoJSON answer, leaving out cancellations, ended alerts and replaced messages.</summary>
    private static List<WeatherAlert> Parse(JsonElement root)
    {
        var alerts = new List<WeatherAlert>();
        var replaced = new HashSet<string>();
        if (!root.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array) return alerts;
        foreach (var feature in features.EnumerateArray())
        {
            if (!feature.TryGetProperty("properties", out var p) || p.ValueKind != JsonValueKind.Object) continue;
            string? Text(string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            // An update or a continuation names the messages it replaces: those leave, and it counts as the same alert
            var earlier = new List<string>();
            if (p.TryGetProperty("references", out var refs) && refs.ValueKind == JsonValueKind.Array)
                foreach (var r in refs.EnumerateArray())
                    if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("identifier", out var rid) &&
                        rid.ValueKind == JsonValueKind.String && rid.GetString() is { } old)
                    {
                        replaced.Add(old);
                        earlier.Add(old);
                    }

            string? id = Text("id"), name = Text("event");
            if (id == null || string.IsNullOrWhiteSpace(name)) continue;
            if (string.Equals(Text("messageType"), "Cancel", StringComparison.OrdinalIgnoreCase)) continue;
            var ends = Date(Text("ends")) ?? Date(Text("expires"));
            if (ends != null && ends < DateTimeOffset.Now) continue;
            alerts.Add(new WeatherAlert
            {
                Id = id,
                Event = name.Trim(),
                Headline = Text("headline"),
                Description = Unwrap(Text("description")),
                Instruction = Unwrap(Text("instruction")),
                Area = Text("areaDesc"),
                Ends = ends,
                Level = LevelOf(name),
                Severity = Text("severity"),
                References = earlier,
            });
        }
        return alerts.Where(a => !replaced.Contains(a.Id))
            .OrderByDescending(a => a.Level).ThenBy(a => a.Ends ?? DateTimeOffset.MaxValue)
            .ToList();
    }

    /// <summary>
    /// The service's text comes wrapped at about 70 characters, like a teletype: joins each paragraph's lines back up,
    /// so it wraps to the page instead.
    /// </summary>
    private static string? Unwrap(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var paragraphs = text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => string.Join(" ", p.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            .Where(p => p.Length > 0);
        return string.Join(Environment.NewLine + Environment.NewLine, paragraphs);
    }

    private static DateTimeOffset? Date(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static AlertLevel LevelOf(string name) =>
        name.Contains("Warning", StringComparison.OrdinalIgnoreCase) || name.Contains("Emergency", StringComparison.OrdinalIgnoreCase)
            ? AlertLevel.Warning
            : name.Contains("Watch", StringComparison.OrdinalIgnoreCase) ? AlertLevel.Watch : AlertLevel.Advisory;

    /// <summary>Picks the alerts at the level chosen, announces the new ones and lets the radio know.</summary>
    private void Publish()
    {
        var least = Level switch
        {
            WarningsOnly => AlertLevel.Warning,
            Everything => AlertLevel.Advisory,
            _ => AlertLevel.Watch,
        };
        _shown = IsEnabled
            ? _all.Where(a => a.Level >= least && (a.Ends == null || a.Ends > DateTimeOffset.Now)).ToList()
            : Array.Empty<WeatherAlert>();
        var arrived = _shown.Where(a => !Knows(_announced, a)).ToList();
        foreach (var alert in arrived) Remember(_announced, alert);
        Raise();
        if (arrived.Count > 0) Arrived?.Invoke(this, arrived);
    }

    /// <summary>The time format changed: the alerts and the status show their times again.</summary>
    public void RefreshTimes()
    {
        _shown = _shown.ToList();
        OnPropertyChanged(nameof(Alerts));
        OnPropertyChanged(nameof(Status));
    }

    private void Raise()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
