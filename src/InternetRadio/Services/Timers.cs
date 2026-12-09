using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>Stops playback after a while, fading out over the final minute.</summary>
public sealed class SleepTimerService : ObservableObject
{
    private readonly PlayerService _player;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _timer;
    private DateTime? _endsAt;

    public SleepTimerService(PlayerService player, SettingsService settings)
    {
        _player = player;
        _settings = settings;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
    }

    public bool IsActive => _endsAt != null;
    public TimeSpan Remaining => _endsAt is { } end ? (end - DateTime.Now < TimeSpan.Zero ? TimeSpan.Zero : end - DateTime.Now) : TimeSpan.Zero;
    public string RemainingText => IsActive ? TimeSpanConverter.Format(Remaining) : "";

    public event EventHandler? Elapsed;

    public void Start(int minutes)
    {
        _endsAt = DateTime.Now.AddMinutes(minutes);
        _player.FadeFactor = 1;
        _timer.Start();
        Notify();
    }

    public void Extend(int minutes)
    {
        if (_endsAt == null) Start(minutes);
        else
        {
            _endsAt = _endsAt.Value.AddMinutes(minutes);
            _player.FadeFactor = 1;
            Notify();
        }
    }

    public void Cancel()
    {
        _timer.Stop();
        _endsAt = null;
        _player.FadeFactor = 1;
        Notify();
    }

    private void Tick()
    {
        var remaining = Remaining;
        if (_settings.Current.SleepFadeOut && remaining.TotalSeconds <= 60)
            _player.FadeFactor = remaining.TotalSeconds / 60.0;

        if (remaining <= TimeSpan.Zero)
        {
            _player.Stop();
            Cancel();
            Elapsed?.Invoke(this, EventArgs.Empty);
            return;
        }
        OnPropertyChanged(nameof(Remaining));
        OnPropertyChanged(nameof(RemainingText));
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(Remaining));
        OnPropertyChanged(nameof(RemainingText));
    }
}

/// <summary>Wake-up alarm: starts a station at a set time, fading in.</summary>
public sealed class AlarmService : ObservableObject
{
    private readonly PlayerService _player;
    private readonly LibraryService _library;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _check;
    private readonly DispatcherTimer _fade;
    private DateTime _lastFired = DateTime.MinValue;
    private DateTime _fadeStart;
    private double _fadeSeconds;

    public AlarmService(PlayerService player, LibraryService library, SettingsService settings)
    {
        _player = player;
        _library = library;
        _settings = settings;
        _check = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _check.Tick += (_, _) => Check();
        _check.Start();
        _fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _fade.Tick += (_, _) => FadeTick();
    }

    public AlarmSettings Settings => _settings.Current.Alarm;

    /// <summary>Raised when the alarm goes off, with the station being played.</summary>
    public event EventHandler<Station>? Fired;

    public DateTime? NextOccurrence
    {
        get
        {
            var a = Settings;
            if (!a.Enabled || a.Days.Count == 0) return null;
            var now = DateTime.Now;
            for (int d = 0; d <= 7; d++)
            {
                var day = now.Date.AddDays(d);
                var at = day.AddHours(a.Hour).AddMinutes(a.Minute);
                if (at > now && a.Days.Contains(day.DayOfWeek)) return at;
            }
            return null;
        }
    }

    public string NextAlarmText
    {
        get
        {
            if (!Settings.Enabled) return "Alarm is off";
            if (Settings.Days.Count == 0) return "Pick at least one day";
            var next = NextOccurrence;
            if (next == null) return "No upcoming alarm";
            var span = next.Value - DateTime.Now;
            var when = next.Value.Date == DateTime.Today ? "today" :
                       next.Value.Date == DateTime.Today.AddDays(1) ? "tomorrow" : next.Value.ToString("dddd");
            return $"Next alarm {when} at {Clock.Time(next.Value)} (in {(int)span.TotalHours} h {span.Minutes} min)";
        }
    }

    public void Refresh() => OnPropertyChanged(nameof(NextAlarmText));

    private void Check()
    {
        var a = Settings;
        if (!a.Enabled) return;
        var now = DateTime.Now;
        if (now.Hour != a.Hour || now.Minute != a.Minute || !a.Days.Contains(now.DayOfWeek)) return;
        if (now - _lastFired < TimeSpan.FromMinutes(2)) return;
        _lastFired = now;
        Fire();
        Refresh();
    }

    public void Fire()
    {
        var a = Settings;
        var station = _library.Get(a.StationId)
                      ?? _library.Stations.FirstOrDefault(s => s.IsFavorite)
                      ?? _library.Stations.FirstOrDefault();
        if (station == null) return;

        _player.Volume = Math.Clamp(a.Volume, 5, 100);
        _fadeSeconds = Math.Max(0, a.FadeInMinutes) * 60;
        if (_fadeSeconds > 0)
        {
            _player.FadeFactor = 0.05;
            _fadeStart = DateTime.Now;
            _fade.Start();
        }
        else
        {
            _player.FadeFactor = 1;
        }
        _player.Play(station);
        Fired?.Invoke(this, station);
    }

    private void FadeTick()
    {
        if (!_player.IsActive)
        {
            _fade.Stop();
            _player.FadeFactor = 1;
            return;
        }
        var progress = (DateTime.Now - _fadeStart).TotalSeconds / _fadeSeconds;
        if (progress >= 1)
        {
            _player.FadeFactor = 1;
            _fade.Stop();
        }
        else
        {
            _player.FadeFactor = Math.Max(0.05, progress);
        }
    }
}
