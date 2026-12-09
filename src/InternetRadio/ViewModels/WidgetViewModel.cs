using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;

namespace InternetRadio.ViewModels;

/// <summary>One of the radio's preset buttons: the station on it, if any, and whether it's the one playing.</summary>
public sealed class PresetKey : ObservableObject
{
    private Station? _station;
    private string? _name;
    private bool _isPlaying;

    public PresetKey(int number) => Number = number;

    public int Number { get; }

    public Station? Station => _station;

    public bool HasStation => _station != null;

    /// <summary>Its station is the one playing: its number lights.</summary>
    public bool IsPlaying => _isPlaying;

    /// <summary>"1. Classic Vinyl HD", and that right-clicking it shows more; for an empty one, how to fill it.</summary>
    public string ToolTip => _station is { } s
        ? $"{Number}. {s.Name}\nRight click for more..."
        : $"Preset {Number} is empty\nHold it to put the station playing on it.\nRight-click it to choose one of your favorites for it.";

    internal void Update(Station? station, bool playing)
    {
        if (ReferenceEquals(station, _station) && station?.Name == _name && playing == _isPlaying) return;
        _station = station;
        _name = station?.Name;
        _isPlaying = playing;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>A brief note over a preset button: what just went on it, or how to put a station on it.</summary>
public sealed record PresetNote(int Number, string Title, string Text);

/// <summary>A country in the random key's window: how many of the stations it picks from are from it, and whether it's ticked.</summary>
public sealed class RandomCountry : ObservableObject
{
    private bool _isChosen;

    public RandomCountry(string code, string name, int count, bool isChosen)
    {
        Code = code;
        Name = name;
        Count = count;
        _isChosen = isChosen;
    }

    public string Code { get; }
    public string Name { get; }
    public int Count { get; }
    public string Detail => Count == 1 ? "1 station" : $"{Count:N0} stations";

    public bool IsChosen
    {
        get => _isChosen;
        set => Set(ref _isChosen, value);
    }
}

public sealed class BandOption
{
    public BandOption(string id, string name, string shortName)
    {
        Id = id;
        Name = name;
        ShortName = shortName;
    }

    public string Id { get; }
    public string Name { get; }
    public string ShortName { get; }
    public override string ToString() => Name;
}

/// <summary>
/// State for the vintage radio widget. "Bands" are station sets: all stations, favorites, or one of the user's lists.
/// Turning the tuning knob moves the needle immediately; the station starts once the knob rests.
/// </summary>
public sealed class WidgetViewModel : ObservableObject
{
    private readonly App _app;
    private readonly DispatcherTimer _tuneDelay;
    private readonly DispatcherTimer _rebuildDelay;
    private IReadOnlyList<Station> _stations = Array.Empty<Station>();
    private BandOption _band;
    private int _tunedIndex = -1;
    private bool _isTuning;
    private double _tuningAngle;

    // WX plays the local weather on top of the band, which stays as it was: the dial keeps its stations, and its needle
    // stays on the station from before. What WX (or BAND) goes back to: the station that was playing (null when the
    // radio was off), the one the radio showed, and what next and previous stepped through.
    private bool _weather;
    private Station? _returnStation, _returnShown;
    private IReadOnlyList<Station>? _returnQueue;

    // Tuned to the weather band itself, with BAND: the band and station WX goes back to. Unknown after the app starts
    // on the weather band.
    private string? _returnBand;
    private Station? _bandReturnStation;

    // A severe weather alert put the weather on by itself: the WX key goes back at once, even while the alert is new
    private bool _interrupted;

    public WidgetViewModel(App app)
    {
        _app = app;
        Player = app.Player;
        Recorder = app.Recorder;
        SleepTimer = app.SleepTimer;

        _tuneDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _tuneDelay.Tick += (_, _) =>
        {
            _tuneDelay.Stop();
            CommitTuning();
        };
        _rebuildDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _rebuildDelay.Tick += (_, _) =>
        {
            _rebuildDelay.Stop();
            RebuildBands();
            RebuildStations();
        };

        RebuildBands();
        _band = Bands.FirstOrDefault(b => b.Id == app.Settings.Current.WidgetBand) ?? Bands[0];
        RebuildStations();

        Player.PropertyChanged += OnPlayerChanged;
        app.Library.StationsChanged += (_, _) => ScheduleRebuild();
        app.Library.ListsChanged += (_, _) => ScheduleRebuild();
        app.Library.FavoriteChanged += (_, _) => { if (_band.Id == "fav") ScheduleRebuild(); };
        app.Music.Changed += (_, _) => ScheduleRebuild();
        app.Weather.Changed += (_, _) =>
        {
            if (_band.Id != "wx") return;
            RebuildStations();
        };
        app.Weather.PropertyChanged += (_, e) =>
        {
            if ((_band.Id == "wx" || _weather) && e.PropertyName == nameof(WeatherService.IsSearching)) RaiseAll();
        };
        if (_band.Id == "wx") _ = app.Weather.EnsureFreshAsync();
        app.Local.Changed += (_, _) =>
        {
            if (_band.Id == LocalBand) RebuildStations();
        };
        app.Local.PropertyChanged += (_, e) =>
        {
            if (_band.Id == LocalBand && e.PropertyName == nameof(LocalStationsService.IsSearching)) RaiseAll();
        };
        app.AlbumArt.PropertyChanged += (_, _) => RaiseModern();
        app.Presets.Changed += (_, _) =>
        {
            UpdatePresets();
            OnPropertyChanged(nameof(SecondPresetRow));
        };
    }

    public PlayerService Player { get; }

    /// <summary>The modern radio's six preset buttons, under its keys.</summary>
    public IReadOnlyList<PresetKey> Presets { get; } =
        Enumerable.Range(1, StationPresetsService.Count).Select(n => new PresetKey(n)).ToArray();

    public StreamRecorder Recorder { get; }
    public SleepTimerService SleepTimer { get; }
    public ObservableCollection<BandOption> Bands { get; } = new();

    public BandOption Band
    {
        get => _band;
        set
        {
            if (value == null || value == _band) return;
            // Picking a band while the weather plays goes back to what was playing first
            ReturnFromWeather();
            // Tuning to the weather band remembers what to come back to; any other change forgets it
            _returnBand = value.Id == "wx" ? _band.Id : null;
            _bandReturnStation = value.Id == "wx" && Player.IsActive ? Player.CurrentStation : null;
            _interrupted = false;
            Set(ref _band, value);
            _app.Settings.Current.WidgetBand = value.Id;
            _app.Settings.Save();
            RebuildStations();
            if (value.Id == "wx") _ = _app.Weather.EnsureFreshAsync();
            if (value.Id == LocalBand) _ = _app.Local.EnsureFreshAsync();
        }
    }

    public IReadOnlyList<Station> Stations => _stations;
    public int StationCount => _stations.Count;

    /// <summary>Index of the station under the needle (the playing one, or the one being tuned to).</summary>
    public int TunedIndex => _tunedIndex;

    public double NeedlePosition => _tunedIndex < 0
        ? (_stations.Count == 0 ? 0.5 : 0.04)
        : Controls.TuningDial.PositionFor(_tunedIndex, _stations.Count);

    public bool IsTuning => _isTuning;
    public bool IsOn => Player.IsActive || _isTuning;
    public double VolumeAngle => -135 + 2.7 * Player.Volume;
    public double TuningAngle => _tuningAngle;

    public Station? DisplayStation => _isTuning && _tunedIndex >= 0 && _tunedIndex < _stations.Count
        ? _stations[_tunedIndex]
        : Player.CurrentStation;

    public string DisplayName
    {
        get
        {
            if (DisplayStation is { } s) return s.Name;
            if (_band.Id == "wx") return "WEATHER BAND";
            if (_band.Id == LocalBand) return "LOCAL STATIONS";
            return _stations.Count == 0 ? "NO STATIONS" : "INTERNET RADIO";
        }
    }

    public string DisplayLine
    {
        get
        {
            if (_isTuning) return "Tuning…";
            // WX pressed, and the weather stations are still being looked for
            if (_weather && !IsWeatherStation(Player.CurrentStation))
                return _app.Weather.IsSearching ? "Searching for local weather stations…" : "Tuning to the weather…";
            if (_band.Id == "wx" && Player.CurrentStation == null)
            {
                var wx = _app.Weather;
                if (wx.IsSearching) return "Searching for local weather stations…";
                if (_stations.Count == 0) return wx.HasSearched ? "No weather stations found for your area" : "Press ⏻ to find local weather stations";
                if (wx.IsFallback) return $"Nothing local found · showing all of {wx.CountryName}";
                string count = $"{_stations.Count:N0} weather station{(_stations.Count == 1 ? "" : "s")}";
                return wx.EffectiveScope switch
                {
                    "all" => count + " worldwide",
                    "country" => $"{count} in {wx.CountryName}",
                    _ => $"{count} near {(string.IsNullOrWhiteSpace(wx.Area.Town) ? wx.Area.State ?? wx.CountryName : wx.Area.Town)}",
                };
            }
            if (_band.Id == LocalBand && Player.CurrentStation == null)
            {
                var local = _app.Local;
                if (local.IsSearching) return "Looking for stations near you…";
                if (_stations.Count == 0)
                    return !local.HasArea ? "Press ⏻ to set your area" : local.HasSearched ? "No stations found near you" : "Press ⏻ to find the stations near you";
                return $"{_stations.Count:N0} station{(_stations.Count == 1 ? "" : "s")} {local.PlaceText}";
            }
            if (_stations.Count == 0 && Player.CurrentStation == null)
                return _band.Id == MusicBand ? "Add your music in the library" : "Open the library to add stations";
            if (Player.CurrentStation == null) return "Press ⏻ or turn the tuning knob";
            if (Player.State == PlaybackState.Playing && Art.SongText is { } song) return song;
            return Player.StatusText;
        }
    }

    public string BandLabel => $"{_band.ShortName} · {_stations.Count:N0}";

    public string PositionText => _tunedIndex >= 0 ? $"{_tunedIndex + 1:N0} / {_stations.Count:N0}" : $"— / {_stations.Count:N0}";

    public bool IsFavorite => Player.CurrentStation is { } s && _app.Library.IsInLibrary(s) && s.IsFavorite;

    /// <summary>The weather is on, with WX or on the weather band: the WX key is down and lit.</summary>
    public bool IsWeatherOn => _weather || _band.Id == "wx";

    /// <summary>The band itself is the weather band (picked with BAND), rather than WX playing the weather over a band.</summary>
    public bool IsWeatherBand => _band.Id == "wx";

    private bool IsWeatherStation(Station? station) => station != null && _app.Weather.Find(station.Id) != null;

    /// <summary>The band is the user's own music rather than stations.</summary>
    public bool IsMusicBand => _band.Id == MusicBand;

    private const string MusicBand = "music";
    private const string LocalBand = "local";

    // ------------------------------------------------------------------ modern radio

    public AlbumArtService Art => _app.AlbumArt;

    /// <summary>The liked songs, for the heart on the radio.</summary>
    public LikedSongsService Liked => _app.Liked;

    /// <summary>The song ratings, for the stars on the radio.</summary>
    public SongRatingsService Ratings => _app.Ratings;

    /// <summary>Likes the song that's playing, or unlikes it.</summary>
    public void ToggleLike() => _app.Liked.ToggleCurrent();
    public Services.Visualizer.VisualizerService Visualizer => _app.Visualizer;

    /// <summary>A song is playing and we know its title.</summary>
    public bool ShowSong => !_isTuning && Player.CurrentStation != null && Player.State == PlaybackState.Playing && Art.HasSong;

    /// <summary>Big line: the song, or the station when there's no song information.</summary>
    public string ModernTitle => ShowSong
        ? Art.Title!
        : DisplayStation?.Track is { } song ? song.Title
        : DisplayStation?.Name ?? (_band.Id == "wx" ? "Weather band" : _band.Id == LocalBand ? "Local stations" : _band.Id == MusicBand ? "My music"
            : _stations.Count == 0 ? "No stations yet" : App.AppName);

    /// <summary>Second line: the artist, or what the radio is doing.</summary>
    public string ModernSubtitle => ShowSong ? Art.Artist ?? Player.StatusText
        : DisplayLine.Replace("Press ⏻ or turn the tuning knob", "Press play, or pick a spot on the dial")
                     .Replace("Press ⏻", "Press play");

    /// <summary>Third line: album and year, when known.</summary>
    public string? ModernDetail => ShowSong ? Art.AlbumLine : null;

    /// <summary>The album and year after the artist, on the modern radio's line for both: "  ·  album · year", or nothing.</summary>
    public string ModernDetailSuffix => ModernDetail is { Length: > 0 } detail ? "  ·  " + detail : "";

    /// <summary>The artist's line in full, album and year included: its tooltip.</summary>
    public string ModernSubtitleLine => ModernSubtitle + ModernDetailSuffix;

    /// <summary>Small line above the title: the station while a song shows, otherwise where the station is from.</summary>
    public string ModernContext
    {
        get
        {
            if (ShowSong) return Player.CurrentStation!.IsLocal ? "My music" : Player.CurrentStation!.Name;
            if (DisplayStation is { } s)
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(s.Country)) parts.Add(s.Country!);
                var tags = Station.SplitTags(s.Tags).Take(2).ToList();
                if (tags.Count > 0) parts.Add(string.Join(", ", tags));
                return parts.Count > 0 ? string.Join(" · ", parts) : _band.Name;
            }
            return _band.Name;
        }
    }

    public string BandName => _band.Name;

    private void RaiseModern()
    {
        OnPropertyChanged(nameof(DisplayLine));
        OnPropertyChanged(nameof(ShowSong));
        OnPropertyChanged(nameof(ModernTitle));
        OnPropertyChanged(nameof(ModernSubtitle));
        OnPropertyChanged(nameof(ModernDetail));
        OnPropertyChanged(nameof(ModernDetailSuffix));
        OnPropertyChanged(nameof(ModernSubtitleLine));
        OnPropertyChanged(nameof(ModernContext));
        OnPropertyChanged(nameof(BandName));
    }

    public string StationTooltip(double fraction)
    {
        if (_stations.Count == 0) return _band.Id == MusicBand ? "No songs yet" : "No stations in this band";
        int i = IndexAt(fraction);
        if (_stations[i].Track is { } t) return $"{t.Title}\n{t.Artist}".Trim();
        return $"{_stations[i].Name}\n{_stations[i].TagsDisplay}".Trim();
    }

    // ------------------------------------------------------------------ actions

    public void Power()
    {
        if (Player.IsActive)
        {
            Player.Stop();
            return;
        }
        if (Player.CurrentStation != null)
        {
            if (_weather) Player.Play(Player.CurrentStation, _app.Weather.BandStations);
            else Player.Play(Player.CurrentStation, _stations.Count > 0 ? _stations : null);
            return;
        }
        if (_stations.Count == 0)
        {
            if (_band.Id == "wx") _ = FindWeatherThenPlayAsync();
            else if (_band.Id == LocalBand) _ = FindLocalThenPlayAsync();
            else if (_app.Library.Stations.Count == 0) _ = PlayFirstStationAsync();
            else _app.ShowMainWindow();
            return;
        }
        var lastId = _app.Settings.Current.LastStationId;
        var station = _stations.FirstOrDefault(s => s.Id == lastId) ?? _stations[0];
        Player.Play(station, _stations);
    }

    /// <summary>Move the needle by a number of stations; playback follows when the knob stops.</summary>
    public void Step(int delta, bool spinKnob = true)
    {
        if (_stations.Count == 0) return;
        int start = _tunedIndex < 0 ? (delta > 0 ? -1 : _stations.Count) : _tunedIndex;
        int next = ((start + delta) % _stations.Count + _stations.Count) % _stations.Count;
        if (spinKnob) _tuningAngle += 24 * Math.Sign(delta);
        BeginTuning(next);
    }

    public void TuneTo(double fraction)
    {
        if (_stations.Count == 0) return;
        int target = IndexAt(fraction);
        _tuningAngle += (target - Math.Max(0, _tunedIndex)) * 8;
        BeginTuning(target);
    }

    public void TurnTuningKnob(double degrees)
    {
        _tuningAngle += degrees;
        OnPropertyChanged(nameof(TuningAngle));
    }

    /// <summary>
    /// The WX key: plays the local weather (the first weather station) without changing the band, so the dial keeps its
    /// stations and its needle on the station from before. Pressed again, or BAND pressed, it goes back to what was
    /// playing; if the radio was off, it turns off again. On the weather band itself (picked with BAND), it goes back to
    /// the band before. While a new weather alert blinks, it keeps the weather on (starting it if it was stopped) and
    /// stops the blinking; after a severe alert put the weather on by itself, it goes straight back.
    /// </summary>
    public void ToggleWeather()
    {
        bool newAlert = _app.Alerts.HasUnseen;
        _app.Alerts.MarkSeen();
        if (IsWeatherOn && newAlert && !_interrupted)
        {
            if (Player.IsActive) return;
            if (_weather) PlayWeatherStation();
            else if (_stations.Count > 0) Player.Play(_stations[0], _stations);
            return;
        }
        if (_weather) ReturnFromWeather();
        else if (IsWeatherBand) LeaveWeatherBand();
        else StartWeather();
    }

    /// <summary>
    /// A severe weather alert interrupts the broadcast: puts the weather on as WX does, so WX or BAND goes back to what
    /// was playing. With the weather already on, it makes sure a weather station is the one playing.
    /// </summary>
    public void InterruptForWeather()
    {
        if (IsWeatherOn)
        {
            if (Player.IsActive && IsWeatherStation(Player.CurrentStation)) return;
            if (_weather) PlayWeatherStation();
            else if (_stations.Count > 0) Player.Play(_stations[0], _stations);
            return;
        }
        StartWeather();
        _interrupted = _weather;
    }

    /// <summary>
    /// Ends the weather WX put on and goes back to what was playing before: that station again, or, if the radio was
    /// off, the radio off and showing the station it showed then. False when the weather wasn't on.
    /// </summary>
    public bool ReturnFromWeather()
    {
        if (!_weather) return false;
        var station = _returnStation;
        var shown = _returnShown;
        var queue = _returnQueue;
        ForgetWeather();
        if (station != null) Player.Play(station, queue);
        else
        {
            if (Player.IsActive) Player.Stop();
            Player.Restore(shown, queue);
        }
        SyncIndex();
        RaiseAll();
        return true;
    }

    /// <summary>Puts the weather on over the band, remembering what to go back to.</summary>
    private void StartWeather()
    {
        _returnStation = Player.IsActive ? Player.CurrentStation : null;
        _returnShown = Player.CurrentStation;
        _returnQueue = Player.Queue;
        _weather = true;
        _interrupted = false;
        // None known yet: search for them, then play
        if (PlayWeatherStation()) _ = _app.Weather.EnsureFreshAsync();
        else _ = FindWeatherThenPlayAsync();
        SyncIndex();
        RaiseAll();
    }

    /// <summary>Plays the first local weather station, with the others to step through; false when none are known.</summary>
    private bool PlayWeatherStation()
    {
        var stations = _app.Weather.BandStations;
        if (stations.Count == 0) return false;
        Player.Play(stations[0], stations);
        return true;
    }

    /// <summary>The weather is over without going back (something else was played): forgets what to go back to.</summary>
    private void ForgetWeather()
    {
        _weather = false;
        _interrupted = false;
        _returnStation = _returnShown = null;
        _returnQueue = null;
    }

    /// <summary>WX on the weather band itself: back to the band before it, and the station that was playing then.</summary>
    private void LeaveWeatherBand()
    {
        string? back = _returnBand;
        var station = _bandReturnStation;
        bool playing = Player.IsActive;
        Band = Bands.FirstOrDefault(b => b.Id == back) ?? Bands[0];
        if (!playing) return;
        if (station != null) Player.Play(station, _stations.Count > 0 ? _stations : null);
        else if (back != null) Player.Stop();
        else if (_stations.Count > 0) Player.Play(_stations[0], _stations);
        else Player.Stop();
    }

    /// <summary>BAND: the next band. Right after WX, it goes back to what was playing instead, on the band it was on.</summary>
    public void NextBand()
    {
        if (ReturnFromWeather()) return;
        int i = Bands.IndexOf(_band);
        Band = Bands[(i + 1) % Bands.Count];
    }

    public void ToggleFavorite()
    {
        var s = Player.CurrentStation;
        if (s == null || s.IsLocal) return;
        if (!_app.Library.IsInLibrary(s))
        {
            var saved = _app.Library.AddOrGet(s);
            saved.IsFavorite = true;
            Player.ReplaceCurrentStation(saved);
        }
        else
        {
            s.IsFavorite = !s.IsFavorite;
        }
        OnPropertyChanged(nameof(IsFavorite));
    }

    public void ChangeVolume(int delta) => Player.Volume += delta;

    /// <summary>A note to show briefly over a preset button.</summary>
    public event EventHandler<PresetNote>? PresetNoted;

    private void Note(int number, string title, string text) => PresetNoted?.Invoke(this, new PresetNote(number, title, text));

    /// <summary>
    /// A preset button: plays the station on it, straight away, even mid-tuning. Next and previous then carry on
    /// through the band if the station is in it, or through the favorites. An empty one says how to put a station on it.
    /// </summary>
    public void PressPreset(int number)
    {
        if (number > _app.Presets.ShownCount) return; // the second row, hidden
        if (_app.Presets.StationAt(number) is not { } station)
        {
            Note(number, $"Preset {number} is empty",
                "Hold it to put the station playing on it, or right-click it to choose one of your favorites for it.");
            return;
        }
        bool wasTuning = _isTuning;
        if (wasTuning)
        {
            _tuneDelay.Stop();
            _isTuning = false;
        }
        if (!ReferenceEquals(station, Player.CurrentStation) || !Player.IsActive)
        {
            var queue = _stations.Contains(station)
                ? _stations
                : _app.Library.Stations.Where(s => s.IsFavorite).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Player.Play(station, queue);
        }
        if (wasTuning)
        {
            // The needle goes back to the station playing
            SyncIndex();
            RaiseAll();
        }
    }

    /// <summary>The 1 to 6 keys press the preset buttons; with Shift, the second row's (7 to 12).</summary>
    public void PressPresetKey(int digit, bool shift) => PressPreset(shift ? digit + StationPresetsService.RowSize : digit);

    /// <summary>The second row of preset buttons, 7 to 12, shows under the first.</summary>
    public bool SecondPresetRow
    {
        get => _app.Presets.SecondRow;
        set => _app.Presets.SecondRow = value;
    }

    /// <summary>A preset button held down: the station playing (or the last one played) goes on it.</summary>
    public void HoldPreset(int number)
    {
        if (Player.CurrentStation is not { } station)
        {
            Note(number, $"Preset {number}", "Nothing's playing to put on it. Play a station, then hold the button again.");
            return;
        }
        if (station.IsLocal)
        {
            Note(number, $"Preset {number}", "A song from My music can't go on a preset button, only a station.");
            return;
        }
        PutOnPreset(number, station);
    }

    /// <summary>Puts a station on a preset button (and in the library and favorites, if it isn't yet), with a note.</summary>
    public void PutOnPreset(int number, Station station)
    {
        if (station.IsLocal) return;
        var saved = station;
        if (!_app.Library.IsInLibrary(station))
        {
            saved = _app.Library.AddOrGet(station);
            if (ReferenceEquals(station, Player.CurrentStation)) Player.ReplaceCurrentStation(saved);
        }
        if (_app.Presets.StationAt(number)?.Id == saved.Id && saved.IsFavorite)
        {
            Note(number, $"Preset {number}", $"{saved.Name} is on it already.");
            return;
        }
        bool wasFavorite = saved.IsFavorite;
        _app.Presets.Set(number, saved);
        OnPropertyChanged(nameof(IsFavorite));
        Note(number, $"Preset {number}", wasFavorite
            ? $"{saved.Name} is on it now."
            : $"{saved.Name} is on it now, and in your favorites.");
    }

    /// <summary>Takes the station off a preset button (it stays a favorite).</summary>
    public void EmptyPreset(int number)
    {
        if (_app.Presets.StationAt(number) is not { } station) return;
        _app.Presets.Set(number, null);
        Note(number, $"Preset {number}", $"{station.Name} is off it now. It's still in your favorites.");
    }

    // ------------------------------------------------------------------ the random key

    /// <summary>The stations the random key has played since it last went round them all, so it doesn't repeat sooner.</summary>
    private readonly HashSet<string> _randomPlayed = new();
    private bool _randomBusy;

    private List<string> RandomCountries => _app.Settings.Current.RandomCountries;

    /// <summary>A station the random key can pick: what it's known by, its country, and how to get it to play.</summary>
    private sealed record RandomCandidate(string Key, string? CountryCode, string? Country, Func<Station> Make);

    /// <summary>The random key picks from every station in the world (the world map's), not just yours.</summary>
    public bool RandomFromWorld
    {
        get => _app.Settings.Current.RandomFromWorld;
        set
        {
            if (RandomFromWorld == value) return;
            _app.Settings.Current.RandomFromWorld = value;
            RandomChoicesChanged();
        }
    }

    /// <summary>The world's stations are here to pick from (the world map's list is on this PC).</summary>
    public bool WorldLoaded => _app.StationMap.Directory.Count > 0;

    /// <summary>
    /// Gets the world map's list of stations, from this PC (or, the first time or after a week, from the directory).
    /// Returns whether there are stations to pick from.
    /// </summary>
    public async Task<bool> LoadWorldAsync()
    {
        if (WorldLoaded) return true;
        try { await _app.StationMap.LoadAsync(everyStation: true, refresh: false); }
        catch (Exception ex) { Log.Error("Getting the world's stations for the random key failed", ex); }
        OnPropertyChanged(nameof(RandomToolTip));
        return WorldLoaded;
    }

    /// <summary>
    /// What the random key picks from: your stations, or every station in the world (the world map's, with yours as
    /// you saved them, and yours the map has no place for), before the countries are applied.
    /// </summary>
    private List<RandomCandidate> RandomCandidates()
    {
        var mine = _app.Library.Stations.Where(s => !s.IsLocal).ToList();
        if (!RandomFromWorld)
            return mine.Select(s => new RandomCandidate("lib:" + s.Id, s.CountryCode, s.Country, () => s)).ToList();
        var world = _app.StationMap.Directory;
        var byDirectoryId = new Dictionary<string, Station>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in mine)
            if (!string.IsNullOrWhiteSpace(s.RadioBrowserId)) byDirectoryId.TryAdd(s.RadioBrowserId!.Trim(), s);
        var list = new List<RandomCandidate>(world.Count + mine.Count);
        var used = new HashSet<string>();
        foreach (var m in world)
        {
            if (m.DirectoryId is { } id && byDirectoryId.TryGetValue(id.Trim(), out var saved))
            {
                if (used.Add(saved.Id)) list.Add(new RandomCandidate("lib:" + saved.Id, saved.CountryCode ?? m.CountryCode, saved.Country ?? m.Country, () => saved));
                continue;
            }
            list.Add(new RandomCandidate("dir:" + (m.DirectoryId?.Trim() ?? m.StreamUrl), m.CountryCode, m.Country, m.ToStation));
        }
        foreach (var s in mine)
            if (!used.Contains(s.Id)) list.Add(new RandomCandidate("lib:" + s.Id, s.CountryCode, s.Country, () => s));
        return list;
    }

    /// <summary>The candidates from the countries ticked (all of them, with none ticked).</summary>
    private List<RandomCandidate> RandomPool()
    {
        var all = RandomCandidates();
        if (RandomCountries.Count == 0) return all;
        var chosen = new HashSet<string>(RandomCountries, StringComparer.OrdinalIgnoreCase);
        return all.Where(c => c.CountryCode is { Length: > 0 } code && chosen.Contains(code.Trim())).ToList();
    }

    /// <summary>
    /// The random key: plays a station picked at random from your stations or from every station in the world, from
    /// the countries ticked for it (or from all of them), and not one it played already until it has been round them
    /// all. Next and previous then carry on through the band if the station is in it, or through all your stations.
    /// The first time it picks from the world, it gets the world map's stations first, saying so with
    /// <paramref name="note"/>. Returns why nothing played, or null.
    /// </summary>
    public async Task<string?> PlayRandomAsync(Action<string>? note = null)
    {
        if (_randomBusy) return null;
        _randomBusy = true;
        try
        {
            if (RandomFromWorld && !WorldLoaded)
            {
                note?.Invoke("Getting the world's stations first. The first time, that takes a moment.");
                if (!await LoadWorldAsync())
                    return "Couldn't get the world's stations. Check the internet connection, or right-click the key to pick from your own stations.";
            }
            var pool = RandomPool();
            if (pool.Count == 0)
                return RandomCountries.Count > 0
                    ? (RandomFromWorld
                        ? "None of the world's stations are from the countries ticked for it. Right-click the key to choose others."
                        : "None of your stations are from the countries ticked for it. Right-click the key to choose others, or to pick from every station in the world.")
                    : "There are no stations in your library yet to pick from. Right-click the key to pick from every station in the world, or open the library to add some.";
            // The one playing isn't picked again, if there's another
            string? playing = Player.CurrentStation is not { } now ? null
                : _app.Library.IsInLibrary(now) ? "lib:" + now.Id
                : !string.IsNullOrWhiteSpace(now.RadioBrowserId) ? "dir:" + now.RadioBrowserId!.Trim()
                : null;
            bool IsPlaying(RandomCandidate c) => c.Key == playing;
            var fresh = pool.Where(c => !IsPlaying(c) && !_randomPlayed.Contains(c.Key)).ToList();
            if (fresh.Count == 0)
            {
                // Round them all: start again (but not with the one playing, if there's another)
                _randomPlayed.Clear();
                fresh = pool.Where(c => !IsPlaying(c)).ToList();
                if (fresh.Count == 0) fresh = pool;
            }
            var pick = fresh[Random.Shared.Next(fresh.Count)];
            _randomPlayed.Add(pick.Key);
            var station = pick.Make();

            bool wasTuning = _isTuning;
            if (wasTuning)
            {
                _tuneDelay.Stop();
                _isTuning = false;
            }
            var queue = _stations.Contains(station)
                ? _stations
                : _app.Library.Stations.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Player.Play(station, queue);
            if (wasTuning)
            {
                SyncIndex();
                RaiseAll();
            }
            return null;
        }
        finally { _randomBusy = false; }
    }

    /// <summary>
    /// The countries of the stations it picks from (yours, or the world's), for the random key's window, with how many
    /// stations each has, ticked if it picks from them. One ticked that has no stations any more is there too, so it
    /// can be unticked.
    /// </summary>
    public List<RandomCountry> RandomCountryChoices()
    {
        var chosen = new HashSet<string>(RandomCountries, StringComparer.OrdinalIgnoreCase);
        var counts = RandomCandidates()
            .Where(c => !string.IsNullOrWhiteSpace(c.CountryCode))
            .GroupBy(c => c.CountryCode!.Trim().ToUpperInvariant())
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Name: g.First().Country));
        foreach (var code in chosen)
            counts.TryAdd(code.ToUpperInvariant(), (0, null));
        return counts
            .Select(c => new RandomCountry(c.Key, CountryName(c.Key, c.Value.Name), c.Value.Count, chosen.Contains(c.Key)))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>"United Kingdom" for GB, rather than the directory's long names; the station's own name for a code Windows doesn't know.</summary>
    private static string CountryName(string code, string? fallback)
    {
        string name = Regions.CountryName(code);
        return name != code || string.IsNullOrWhiteSpace(fallback) ? name : fallback!.Trim();
    }

    /// <summary>The random key picks from every country again.</summary>
    public void RandomFromEveryCountry()
    {
        if (RandomCountries.Count == 0) return;
        RandomCountries.Clear();
        RandomChoicesChanged();
    }

    /// <summary>Ticks or unticks a country for the random key (with none ticked, it picks from every country).</summary>
    public void SetRandomCountry(string code, bool chosen)
    {
        RandomCountries.RemoveAll(c => c.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (chosen) RandomCountries.Add(code.ToUpperInvariant());
        RandomChoicesChanged();
    }

    /// <summary>How many stations the random key picks from now, and how many there are before the countries.</summary>
    public (int From, int All) RandomReach
    {
        get
        {
            var all = RandomCandidates();
            if (RandomCountries.Count == 0) return (all.Count, all.Count);
            var chosen = new HashSet<string>(RandomCountries, StringComparer.OrdinalIgnoreCase);
            return (all.Count(c => c.CountryCode is { Length: > 0 } code && chosen.Contains(code.Trim())), all.Count);
        }
    }

    /// <summary>How many of your own stations there are, and how many the world has (0 until its list is here).</summary>
    public (int Mine, int World) RandomSourceSizes
    {
        get
        {
            int mine = _app.Library.Stations.Count(s => !s.IsLocal);
            if (!WorldLoaded) return (mine, 0);
            var ids = new HashSet<string>(_app.StationMap.Directory.Where(m => m.DirectoryId != null).Select(m => m.DirectoryId!.Trim()), StringComparer.OrdinalIgnoreCase);
            int notOnMap = _app.Library.Stations.Count(s => !s.IsLocal && (string.IsNullOrWhiteSpace(s.RadioBrowserId) || !ids.Contains(s.RadioBrowserId!.Trim())));
            return (mine, _app.StationMap.Directory.Count + notOnMap);
        }
    }

    private void RandomChoicesChanged()
    {
        _randomPlayed.Clear();
        _app.Settings.Save();
        OnPropertyChanged(nameof(RandomToolTip));
    }

    public string RandomToolTip
    {
        get
        {
            var names = RandomCountries
                .Select(c => CountryName(c.ToUpperInvariant(), null))
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            string stations = RandomFromWorld ? "the world's stations" : "your stations";
            string from = names.Count switch
            {
                0 => RandomFromWorld ? "From every station in the world" : "From all your stations",
                1 => $"From {stations} in {names[0]}",
                2 => $"From {stations} in {names[0]} and {names[1]}",
                3 => $"From {stations} in {names[0]}, {names[1]} and {names[2]}",
                _ => $"From {stations} in {names.Count} countries",
            };
            return $"Random station (R)\n{from}\nRight click to choose countries...";
        }
    }

    /// <summary>The volume fader's tooltip: a click on its knob mutes the radio, and while it's muted, a click unmutes it.</summary>
    public string VolumeToolTip => Player.IsMuted ? "Click to unmute" : "Volume\nClick the knob to mute";

    private void UpdatePresets()
    {
        foreach (var key in Presets)
        {
            var station = _app.Presets.StationAt(key.Number);
            key.Update(station, station != null && Player.IsActive && Player.CurrentStation?.Id == station.Id);
        }
    }

    private bool _findingFirst;

    /// <summary>
    /// The power key on a new install, with nothing in the library yet: the radio just comes on. It plays the most
    /// popular station from this PC's country (as set in Windows) among the world map's stations, or the world's most
    /// popular when there's none from it; Next and Back step through the next most popular. Only if the directory can't
    /// be reached does the library open instead, to find stations there.
    /// </summary>
    private async Task PlayFirstStationAsync()
    {
        if (_findingFirst) return;
        _findingFirst = true;
        try
        {
            var map = _app.StationMap;
            if (map.Directory.Count == 0) await map.LoadAsync(everyStation: true, refresh: false);
            // Something else started while the stations came
            if (Player.IsActive || Player.CurrentStation != null) return;
            var all = map.Directory;
            if (all.Count == 0)
            {
                _app.ShowMainWindow();
                return;
            }
            string country = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName;
            var near = all.Where(s => string.Equals(s.CountryCode, country, StringComparison.OrdinalIgnoreCase)).ToList();
            var popular = (near.Count > 0 ? near : all).OrderByDescending(s => s.Votes).Take(25).Select(s => s.ToStation()).ToList();
            Player.Play(popular[0], popular);
        }
        catch (Exception ex)
        {
            Log.Error("Finding a first station to play failed", ex);
            if (!Player.IsActive) _app.ShowMainWindow();
        }
        finally
        {
            _findingFirst = false;
        }
    }

    private async Task FindLocalThenPlayAsync()
    {
        if (_app.Local.HasArea) await _app.Local.RefreshAsync();
        if (_band.Id == LocalBand && _stations.Count > 0 && !Player.IsActive) Player.Play(_stations[0], _stations);
        else if (_stations.Count == 0) _app.ShowLocalStationsPage();
    }

    private async Task FindWeatherThenPlayAsync(bool evenIfPlaying = false)
    {
        await _app.Weather.RefreshAsync();
        if (_weather)
        {
            if (IsWeatherStation(Player.CurrentStation) || PlayWeatherStation()) return;
            // None for this area: the radio stays as it was, and Local weather opens to set the area
            ForgetWeather();
            SyncIndex();
            RaiseAll();
            _app.ShowWeatherPage();
            return;
        }
        if (_band.Id != "wx") return;
        if (_stations.Count > 0 && (evenIfPlaying || !Player.IsActive)) Player.Play(_stations[0], _stations);
        else if (_stations.Count == 0) _app.ShowWeatherPage();
    }

    // ------------------------------------------------------------------ internals

    private int IndexAt(double fraction) =>
        _stations.Count <= 1 ? 0 : (int)Math.Round(Math.Clamp(fraction, 0, 1) * (_stations.Count - 1));

    private void BeginTuning(int index)
    {
        _tunedIndex = index;
        _isTuning = true;
        if (_app.Settings.Current.TuningStatic) TuningNoise.Play(Player.IsMuted ? 0 : Player.Volume);
        _tuneDelay.Stop();
        _tuneDelay.Start();
        RaiseAll();
    }

    private void CommitTuning()
    {
        _isTuning = false;
        if (_tunedIndex >= 0 && _tunedIndex < _stations.Count)
        {
            var station = _stations[_tunedIndex];
            if (!ReferenceEquals(station, Player.CurrentStation) || !Player.IsActive)
                Player.Play(station, _stations);
        }
        RaiseAll();
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.CurrentStation):
                // Something else was played while the weather was on (tuned, or picked in the library): it's over
                if (_weather && Player.CurrentStation is { } now && !IsWeatherStation(now)) ForgetWeather();
                if (!_isTuning) SyncIndex();
                if (Player.CurrentStation != null)
                {
                    Player.CurrentStation.PropertyChanged -= OnStationChanged;
                    Player.CurrentStation.PropertyChanged += OnStationChanged;
                }
                RaiseAll();
                break;
            case nameof(PlayerService.State):
            case nameof(PlayerService.NowPlaying):
            case nameof(PlayerService.StatusText):
                RaiseAll();
                break;
            case nameof(PlayerService.Volume):
            case nameof(PlayerService.IsMuted):
                OnPropertyChanged(nameof(VolumeAngle));
                OnPropertyChanged(nameof(VolumeToolTip));
                break;
        }
    }

    private void OnStationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, Player.CurrentStation))
        {
            if (sender is Station old) old.PropertyChanged -= OnStationChanged;
            return;
        }
        if (e.PropertyName == nameof(Station.IsFavorite)) OnPropertyChanged(nameof(IsFavorite));
    }

    private void SyncIndex()
    {
        // While the weather plays over the band, the needle stays on the station from before
        var current = _weather ? _returnShown : Player.CurrentStation;
        _tunedIndex = -1;
        if (current == null) return;
        for (int i = 0; i < _stations.Count; i++)
        {
            if (ReferenceEquals(_stations[i], current) || _stations[i].Id == current.Id)
            {
                _tunedIndex = i;
                return;
            }
        }
    }

    private void ScheduleRebuild()
    {
        _rebuildDelay.Stop();
        _rebuildDelay.Start();
    }

    private void RebuildBands()
    {
        var keep = _band?.Id;
        Bands.Clear();
        Bands.Add(new BandOption("all", "All stations", "ALL"));
        Bands.Add(new BandOption("fav", "Favorites", "FAV"));
        Bands.Add(new BandOption(LocalBand, "Local stations", "LOCAL"));
        Bands.Add(new BandOption("wx", "Local weather", "WX"));
        if (_app.Music.Tracks.Count > 0) Bands.Add(new BandOption(MusicBand, "My music", "MUSIC"));
        foreach (var list in _app.Library.Lists)
            Bands.Add(new BandOption(list.Id, list.Name, list.Name.ToUpperInvariant()));
        if (keep != null)
        {
            _band = Bands.FirstOrDefault(b => b.Id == keep) ?? Bands[0];
            OnPropertyChanged(nameof(Band));
        }
    }

    private void RebuildStations()
    {
        var lib = _app.Library;
        IEnumerable<Station> source = _band.Id switch
        {
            "all" => lib.Stations.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
            "fav" => lib.Stations.Where(s => s.IsFavorite).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
            "wx" => _app.Weather.BandStations,
            LocalBand => _app.Local.BandStations,
            MusicBand => _app.Music.Tracks.Select(t => t.Station),
            _ => lib.Lists.FirstOrDefault(l => l.Id == _band.Id) is { } list ? lib.GetListStations(list) : Enumerable.Empty<Station>(),
        };
        _stations = source.ToList();
        if (!_isTuning) SyncIndex();
        else if (_tunedIndex >= _stations.Count) _tunedIndex = _stations.Count - 1;
        OnPropertyChanged(nameof(Stations));
        OnPropertyChanged(nameof(StationCount));
        RaiseAll();
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(TunedIndex));
        OnPropertyChanged(nameof(NeedlePosition));
        OnPropertyChanged(nameof(IsTuning));
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(TuningAngle));
        OnPropertyChanged(nameof(DisplayStation));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(DisplayLine));
        OnPropertyChanged(nameof(BandLabel));
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(IsWeatherOn));
        OnPropertyChanged(nameof(IsWeatherBand));
        RaiseModern();
        UpdatePresets();
    }
}
