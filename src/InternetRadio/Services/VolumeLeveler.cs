using System.ComponentModel;
using System.Windows.Threading;
using InternetRadio.Services.Visualizer;

namespace InternetRadio.Services;

/// <summary>
/// Evens out how loud stations are. It listens to the app's own sound, works out how loud the station itself is
/// (taking the volume setting back out), and turns the player down or up towards one common loudness, slowly enough
/// not to be heard working. The volume slider doesn't move. Each station's loudness is remembered, so next time it
/// starts at the right volume straight away. Songs from My music are left as they are.
/// </summary>
public sealed class VolumeLeveler : IDisposable
{
    /// <summary>
    /// The loudness stations are brought to until a few have been measured (long-term RMS, dB of full scale): about a
    /// typical internet music station. After that it's the middle of the measured stations, so leveling evens out the
    /// unusually loud and quiet ones without making everything louder or quieter.
    /// </summary>
    private const double DefaultTargetDb = -11;
    /// <summary>The most a station is turned down or up.</summary>
    private const double MaxGainDb = 10;
    /// <summary>Quieter than this (before the volume) is a pause between songs, not how loud the station is.</summary>
    private const double SilenceDb = -45;
    /// <summary>How slowly the measured loudness follows the sound (seconds), so a quiet passage isn't turned up.</summary>
    private const double SettleSeconds = 15;
    /// <summary>The same for the first seconds of a station not heard before, to find its level quickly.</summary>
    private const double QuickSeconds = 1.5;
    private const double QuickPeriod = 4;
    /// <summary>dB a second the volume may go down (a loud station is turned down quickly) and up (slowly).</summary>
    private const double CutRate = 8;
    private const double BoostRate = 1.5;
    private const int MaxFrames = AudioTap.SampleRate / 2;

    private readonly PlayerService _player;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _timer;
    private readonly float[] _samples = new float[MaxFrames * 2];
    private IDisposable? _lease;
    private long _lastTotal = -1;
    private DateTime _lastTick;
    private DateTime _lastSaved;
    private DateTime _quietUntil;
    private double _lastGain;

    private string? _key;          // the station being measured
    private string? _keyName;      // and its name, for the log
    private double _power;         // its smoothed loudness (mean square, before the volume); 0 until measured
    private double _heard;         // seconds of sound measured since it started
    private bool _known;           // its loudness was remembered from before
    private double _wanted;        // the correction it needs, in dB

    public VolumeLeveler(PlayerService player, SettingsService settings)
    {
        _player = player;
        _settings = settings;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Tick();
        _player.PropertyChanged += OnPlayerChanged;
        StartStation();
        UpdateRunning();
    }

    /// <summary>Leveling is on.</summary>
    public bool Enabled
    {
        get => _settings.Current.VolumeLeveling;
        set
        {
            if (value == Enabled) return;
            _settings.Current.VolumeLeveling = value;
            _settings.Save();
            if (value) StartStation();
            else _player.LevelGainDb = 0;
            UpdateRunning();
        }
    }

    /// <summary>Forgets how loud the stations were, so each is measured afresh.</summary>
    public void Forget()
    {
        _settings.Current.StationLoudness.Clear();
        _target = null;
        _settings.Save();
        _known = false;
        _power = 0;
        _heard = 0;
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerService.CurrentStation))
        {
            Remember();
            StartStation();
        }
        if (e.PropertyName is nameof(PlayerService.State) or nameof(PlayerService.CurrentStation)) UpdateRunning();
        // The sound heard just after the volume changes was still played at the old volume: don't measure it
        if (e.PropertyName is nameof(PlayerService.Volume) or nameof(PlayerService.IsMuted) or nameof(PlayerService.FadeFactor))
            _quietUntil = DateTime.UtcNow.AddMilliseconds(600);
    }

    /// <summary>A station starts: its remembered level, or no correction until it's been heard.</summary>
    private void StartStation()
    {
        var station = _player.CurrentStation;
        _key = Enabled && station != null && station.Track == null ? station.Id : null;
        _keyName = station?.Name;
        _heard = 0;
        _lastTotal = -1;
        _lastGain = 0;
        double db = 0;
        _known = _key != null && _settings.Current.StationLoudness.TryGetValue(_key, out db);
        _power = _known ? Math.Pow(10, db / 10) : 0;
        _wanted = _known ? GainFor(_power) : 0;
        if (Enabled) _player.LevelGainDb = _wanted;
    }

    private void UpdateRunning()
    {
        bool run = Enabled && _key != null && _player.IsActive;
        if (run == _timer.IsEnabled) return;
        if (run)
        {
            _lease ??= AudioTap.Shared.Acquire();
            _lastTotal = -1;
            _lastTick = DateTime.UtcNow;
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _lease?.Dispose();
            _lease = null;
            Remember();
        }
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        double dt = Math.Clamp((now - _lastTick).TotalSeconds, 0, 1);
        _lastTick = now;
        Measure();
        Slew(dt);
        if (now - _lastSaved > TimeSpan.FromSeconds(30)) Remember();
    }

    private void Measure()
    {
        var tap = AudioTap.Shared;
        long total = tap.ReadLatest(_samples, MaxFrames);
        long fresh = _lastTotal < 0 || total < _lastTotal ? 0 : total - _lastTotal;
        _lastTotal = total;
        // Only the app's own sound tells how loud the station is (the fallback hears everything on the PC)
        if (fresh <= 0 || !_player.IsPlaying || tap.Source != "this app") return;
        int frames = (int)Math.Min(fresh, MaxFrames);

        // What was heard since the last look was played at about the volume between then and now
        double gainNow = _player.OutputGain;
        double gain = _lastGain > 0 ? Math.Sqrt(gainNow * _lastGain) : gainNow;
        _lastGain = gainNow;
        if (gain < 1e-4 || DateTime.UtcNow < _quietUntil) return; // too quiet (or muted) to measure reliably

        double sum = 0;
        for (int i = (MaxFrames - frames) * 2; i < MaxFrames * 2; i++) sum += _samples[i] * _samples[i];
        double power = sum / (frames * 2) / (gain * gain);
        var eq = _player.Equalizer;
        if (eq.On) power /= Math.Pow(10, eq.Level / 10.0); // the equalizer's level is the listener's choice: leave it be
        if (power <= 0 || 10 * Math.Log10(power) < SilenceDb) return;

        // One odd moment (a glitch, or the volume changing under it) mustn't swing the average: keep each to within
        // 10 dB of it once it's settled
        if (_power > 0 && (_known || _heard >= QuickPeriod)) power = Math.Clamp(power, _power / 10, _power * 10);

        double seconds = frames / (double)AudioTap.SampleRate;
        double tau = !_known && _heard < QuickPeriod ? QuickSeconds : SettleSeconds;
        _power = _power <= 0 ? power : _power + (1 - Math.Exp(-seconds / tau)) * (power - _power);
        _heard += seconds;
        if (_known || _heard >= 1) _wanted = GainFor(_power);
    }

    private double GainFor(double power) =>
        Math.Clamp(Target() - 10 * Math.Log10(Math.Max(power, 1e-12)), -MaxGainDb, MaxGainDb);

    private double? _target;

    /// <summary>The middle (median) loudness of the stations measured so far, once there are three.</summary>
    private double Target()
    {
        if (_target is { } t) return t;
        var levels = _settings.Current.StationLoudness.Values.OrderBy(v => v).ToList();
        double target = levels.Count < 3 ? DefaultTargetDb
            : levels.Count % 2 == 1 ? levels[levels.Count / 2]
            : (levels[levels.Count / 2 - 1] + levels[levels.Count / 2]) / 2;
        return (_target = Math.Clamp(target, -20, -6)).Value;
    }

    /// <summary>Moves the correction towards what's wanted: down quickly, up slowly.</summary>
    private void Slew(double dt)
    {
        double now = _player.LevelGainDb;
        double step = _wanted - now;
        step = step < 0 ? Math.Max(step, -CutRate * dt) : Math.Min(step, BoostRate * dt);
        _player.LevelGainDb = now + step;
    }

    /// <summary>Keeps the station's measured loudness for next time, once it's been heard long enough to trust.</summary>
    private void Remember()
    {
        _lastSaved = DateTime.UtcNow;
        if (_key == null || _power <= 0 || (!_known && _heard < 10)) return;
        double db = Math.Round(10 * Math.Log10(_power), 1);
        var map = _settings.Current.StationLoudness;
        if (map.TryGetValue(_key, out double old) && Math.Abs(old - db) < 0.2) return;
        if (!map.ContainsKey(_key) || Math.Abs(old - db) >= 1)
            Log.Info($"Loudness of {_keyName ?? _key}: {db} dB (turned {_wanted:+0.0;-0.0} dB)");
        map[_key] = db;
        _target = null;
        _settings.Save();
    }

    public void Dispose()
    {
        _timer.Stop();
        Remember();
        _lease?.Dispose();
        _lease = null;
        _player.PropertyChanged -= OnPlayerChanged;
    }
}
