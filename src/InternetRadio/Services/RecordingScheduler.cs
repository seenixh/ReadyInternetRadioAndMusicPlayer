using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// Records shows at a set time, once or on some days of every week. Each recording has its own connection to the
/// station, so it runs alongside whatever is playing (and alongside a recording started by hand). If the stream drops
/// it reconnects into a new file until the show's time is up. The app has to be running: if the PC was asleep at the
/// start time, it records what's left of the show once it wakes.
/// </summary>
public sealed class RecordingScheduler : ObservableObject, IDisposable
{
    private readonly HttpClient _http;
    private readonly SettingsService _settings;
    private readonly PlayerService _player;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, Run> _runs = new();

    private sealed class Run
    {
        public required ScheduledRecording Schedule { get; init; }
        public required Station Station { get; init; }
        public required DateTime End { get; init; }
        public StreamRecorder? Recorder { get; set; }
        public List<string> Files { get; } = new();
        public string? LastError { get; set; }
        public bool Stopping { get; set; }
        public DateTime RetryAt { get; set; }
    }

    public RecordingScheduler(HttpClient http, SettingsService settings, PlayerService player)
    {
        _http = http;
        _settings = settings;
        _player = player;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        // Shortly after starting, so a show that's already on gets recorded
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Check);
    }

    public IReadOnlyList<ScheduledRecording> Schedules => _settings.Current.ScheduledRecordings;

    /// <summary>A scheduled recording began (UI thread).</summary>
    public event EventHandler<ScheduledRecording>? Started;
    /// <summary>A scheduled recording ended, with the files it saved and an error if it couldn't record at all (UI thread).</summary>
    public event EventHandler<(ScheduledRecording Schedule, IReadOnlyList<string> Files, string? Error)>? Finished;
    /// <summary>Something about the schedules changed (one was added, started, finished or switched off).</summary>
    public event EventHandler? Changed;

    public bool IsRecording(ScheduledRecording r) => _runs.ContainsKey(r.Id);

    /// <summary>When the running recording of this schedule ends.</summary>
    public DateTime? EndsAt(ScheduledRecording r) => _runs.TryGetValue(r.Id, out var run) ? run.End : null;

    public int RunningCount => _runs.Count;

    public void Add(ScheduledRecording r)
    {
        _settings.Current.ScheduledRecordings.Add(r);
        Save();
        Check();
    }

    public void Remove(ScheduledRecording r)
    {
        Stop(r);
        _settings.Current.ScheduledRecordings.Remove(r);
        Save();
    }

    public void SetEnabled(ScheduledRecording r, bool enabled)
    {
        if (r.Enabled == enabled) return;
        r.Enabled = enabled;
        if (!enabled) Stop(r);
        Save();
        if (enabled) Check();
    }

    /// <summary>Ends a running recording now (it won't start again until its next time).</summary>
    public void Stop(ScheduledRecording r)
    {
        if (!_runs.TryGetValue(r.Id, out var run)) return;
        run.Stopping = true;
        if (run.Recorder is { IsRecording: true } rec) rec.Stop();
        else Finish(run);
    }

    // ------------------------------------------------------------------ timing

    /// <summary>The start of this schedule's showing that's on now or that started most recently, if any.</summary>
    public static DateTime? LatestStart(ScheduledRecording r, DateTime now)
    {
        if (r.Date is { } date)
        {
            var start = date.Date.AddHours(r.Hour).AddMinutes(r.Minute);
            return start <= now ? start : null;
        }
        // A show can run past midnight, so yesterday's may still be on
        for (int back = 0; back <= 1; back++)
        {
            var day = now.Date.AddDays(-back);
            if (!r.Days.Contains(day.DayOfWeek)) continue;
            var start = day.AddHours(r.Hour).AddMinutes(r.Minute);
            if (start <= now) return start;
        }
        return null;
    }

    /// <summary>The next time this schedule will start recording, or null if it never will again.</summary>
    public static DateTime? NextStart(ScheduledRecording r, DateTime now)
    {
        if (!r.Enabled) return null;
        if (r.Date is { } date)
        {
            var start = date.Date.AddHours(r.Hour).AddMinutes(r.Minute);
            return start.AddMinutes(r.DurationMinutes) > now && (r.LastStarted == null || r.LastStarted < start) ? start : null;
        }
        if (r.Days.Count == 0) return null;
        for (int ahead = 0; ahead <= 7; ahead++)
        {
            var day = now.Date.AddDays(ahead);
            if (!r.Days.Contains(day.DayOfWeek)) continue;
            var start = day.AddHours(r.Hour).AddMinutes(r.Minute);
            if (start > now) return start;
        }
        return null;
    }

    /// <summary>"Sat 12 Dec, 8:00 PM" or "Mon, Wed at 8:00 PM" (or 20:00, as Settings says), and how long.</summary>
    public static string WhenText(ScheduledRecording r)
    {
        var culture = CultureInfo.CurrentCulture;
        string time = Clock.Time(r.Hour, r.Minute);
        string when;
        if (r.Date is { } date)
        {
            when = date.Date == DateTime.Today ? $"Today, {time}"
                : date.Date == DateTime.Today.AddDays(1) ? $"Tomorrow, {time}"
                : $"{date.ToString("ddd d MMM", culture)}, {time}";
        }
        else if (r.Days.Count == 7) when = $"Every day at {time}";
        else if (r.Days.Count == 5 && !r.Days.Contains(DayOfWeek.Saturday) && !r.Days.Contains(DayOfWeek.Sunday)) when = $"Weekdays at {time}";
        else if (r.Days.Count == 2 && r.Days.Contains(DayOfWeek.Saturday) && r.Days.Contains(DayOfWeek.Sunday)) when = $"Weekends at {time}";
        else
        {
            var order = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
            when = $"Every {string.Join(", ", order.Where(r.Days.Contains).Select(d => culture.DateTimeFormat.GetAbbreviatedDayName(d)))} at {time}";
        }
        return $"{when} · {DurationText(r.DurationMinutes)}";
    }

    public static string DurationText(int minutes) =>
        minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";

    // ------------------------------------------------------------------ running

    private void Check()
    {
        var now = DateTime.Now;
        bool changed = false;
        foreach (var r in _settings.Current.ScheduledRecordings.ToList())
        {
            if (_runs.ContainsKey(r.Id) || !r.Enabled) continue;
            if (LatestStart(r, now) is not { } start) continue;
            var end = start.AddMinutes(r.DurationMinutes);
            if (r.LastStarted >= start) continue;
            if (now >= end.AddSeconds(-30))
            {
                // Missed altogether (the app wasn't running): a one-off is over
                if (r.Date != null)
                {
                    r.Enabled = false;
                    changed = true;
                }
                continue;
            }
            r.LastStarted = start;
            changed = true;
            Begin(r, end);
        }

        foreach (var run in _runs.Values.ToList())
        {
            if (run.Stopping) continue;
            if (now >= run.End)
            {
                run.Stopping = true;
                if (run.Recorder is { IsRecording: true } rec) rec.Stop();
                else Finish(run);
            }
            else if (run.Recorder is not { IsRecording: true } && now >= run.RetryAt)
            {
                _ = StartRecorder(run);
            }
        }
        if (changed) Save();
    }

    private void Begin(ScheduledRecording r, DateTime end)
    {
        var station = _player.Lookup(r.StationId);
        if (station == null)
        {
            Log.Info($"Scheduled recording skipped: {r.StationName} is no longer in the library");
            if (r.Date != null) r.Enabled = false;
            Finished?.Invoke(this, (r, Array.Empty<string>(), $"{r.StationName} is no longer in your stations."));
            return;
        }
        var run = new Run { Schedule = r, Station = station, End = end };
        _runs[r.Id] = run;
        Log.Info($"Scheduled recording of {station.Name} until {end:HH:mm}");
        Started?.Invoke(this, r);
        Changed?.Invoke(this, EventArgs.Empty);
        _ = StartRecorder(run);
    }

    private async Task StartRecorder(Run run)
    {
        if (run.Stopping) return;
        var rec = new StreamRecorder(_http, _settings);
        run.Recorder = rec;
        run.RetryAt = DateTime.Now.AddSeconds(30);
        rec.Finished += (_, result) =>
        {
            if (result.File != null)
            {
                // A file that never got any sound isn't worth keeping
                try
                {
                    var info = new FileInfo(result.File);
                    if (info.Exists && info.Length < 4096) info.Delete();
                    else if (info.Exists) run.Files.Add(result.File);
                }
                catch { }
            }
            if (result.Error != null) run.LastError = result.Error;
            if (run.Stopping || DateTime.Now >= run.End.AddSeconds(-10)) Finish(run);
            else
            {
                // The stream dropped: try again shortly, into a new file
                Log.Info($"Scheduled recording of {run.Station.Name} interrupted; reconnecting");
                run.RetryAt = DateTime.Now.AddSeconds(10);
            }
        };
        try
        {
            await rec.StartAsync(run.Station);
        }
        catch (Exception ex)
        {
            run.LastError = ex is NotSupportedException or HttpRequestException ? ex.Message : "Couldn't connect to the station.";
            Log.Error($"Scheduled recording of {run.Station.Name} couldn't start", ex);
            // A format that can't be recorded won't start working later
            if (ex is NotSupportedException) Finish(run);
        }
    }

    private void Finish(Run run)
    {
        if (!_runs.Remove(run.Schedule.Id)) return;
        run.Stopping = true;
        if (run.Schedule.Date != null) run.Schedule.Enabled = false;
        Save();
        string? error = run.Files.Count == 0 ? run.LastError ?? "Nothing was recorded." : null;
        Finished?.Invoke(this, (run.Schedule, run.Files, error));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Save()
    {
        _settings.Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _timer.Stop();
        foreach (var run in _runs.Values)
        {
            run.Stopping = true;
            run.Recorder?.Stop();
        }
    }
}
