using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;
using InternetRadio.Views;
using Microsoft.Win32;

namespace InternetRadio.ViewModels;

// ====================================================================== Song history

public sealed class HistoryPageViewModel : ObservableObject
{
    private readonly App _app;
    private string _search = "";
    private TrackHistoryEntry? _selected;

    public HistoryPageViewModel(App app)
    {
        _app = app;
        View = new ListCollectionView(app.Library.History) { Filter = Filter };
        app.Library.History.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CountText));

        CopyCommand = new RelayCommand(p =>
        {
            if ((p as TrackHistoryEntry ?? Selected) is { } e) try { Clipboard.SetText(e.Title); } catch { }
        });
        SearchWebCommand = new RelayCommand(p => SearchWeb(p?.ToString() ?? "youtube"));
        PlayStationCommand = new RelayCommand(p =>
        {
            var entry = p as TrackHistoryEntry ?? Selected;
            if (entry != null && app.Library.Get(entry.StationId) is { } s) app.Player.Play(s);
        });
        ClearCommand = RelayCommand.From(() =>
        {
            if (Dialogs.Confirm("Clear the whole song history?", "Song history")) app.Library.ClearHistory();
        }, () => app.Library.History.Count > 0);
        ExportCommand = RelayCommand.From(Export, () => app.Library.History.Count > 0);
        LikeCommand = new RelayCommand(p =>
        {
            if ((p as TrackHistoryEntry ?? Selected) is { } e) app.Liked.Like(e);
        });
    }

    public ListCollectionView View { get; }
    public string CountText => $"{_app.Library.History.Count:N0} songs heard. Titles come from the stations' own stream info.";

    /// <summary>Keeps the song in Liked songs, where it doesn't drop off like the history does.</summary>
    public ICommand LikeCommand { get; }

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value ?? "")) View.Refresh();
        }
    }

    public TrackHistoryEntry? Selected { get => _selected; set => Set(ref _selected, value); }

    public ICommand CopyCommand { get; }
    public ICommand SearchWebCommand { get; }
    public ICommand PlayStationCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand ExportCommand { get; }

    private bool Filter(object o) =>
        _search.Length == 0 || o is TrackHistoryEntry e &&
        (e.Title.Contains(_search, StringComparison.OrdinalIgnoreCase) || e.StationName.Contains(_search, StringComparison.OrdinalIgnoreCase));

    private void SearchWeb(string where)
    {
        if (Selected is not { } e) return;
        var q = Uri.EscapeDataString(e.Title);
        Shell.Open(where switch
        {
            "spotify" => $"https://open.spotify.com/search/{q}",
            "google" => $"https://www.google.com/search?q={q}",
            _ => $"https://www.youtube.com/results?search_query={q}",
        });
    }

    private void Export()
    {
        var dialog = new SaveFileDialog { Filter = "Text file (*.txt)|*.txt|CSV (*.csv)|*.csv", FileName = "Song history" };
        if (dialog.ShowDialog() != true) return;
        var csv = dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        if (csv) sb.AppendLine("Time,Station,Title");
        foreach (var e in _app.Library.History)
        {
            sb.AppendLine(csv
                ? $"{e.Time:yyyy-MM-dd HH:mm},\"{e.StationName.Replace("\"", "\"\"")}\",\"{e.Title.Replace("\"", "\"\"")}\""
                : $"{e.Time:yyyy-MM-dd HH:mm}  {e.StationName}  —  {e.Title}");
        }
        File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);
    }
}

// ====================================================================== Liked songs

public sealed class LikedPageViewModel : ObservableObject
{
    private readonly App _app;
    private string _search = "";
    private LikedSong? _selected;

    public LikedPageViewModel(App app)
    {
        _app = app;
        View = new ListCollectionView(app.Liked.Songs) { Filter = Filter };
        app.Liked.Songs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CountText));

        CopyCommand = new RelayCommand(p =>
        {
            if ((p as LikedSong ?? Selected) is { } s) try { Clipboard.SetText(SongText(s)); } catch { }
        }, _ => Selected != null);
        SearchWebCommand = new RelayCommand(p => SearchWeb(p?.ToString() ?? "youtube"), _ => Selected != null);
        PlayStationCommand = new RelayCommand(_ =>
        {
            if (Selected is { } s && app.Player.Lookup(s.StationId) is { } station) app.Player.Play(station);
        }, _ => Selected is { } s && app.Player.Lookup(s.StationId) != null);
        RemoveCommand = new RelayCommand(_ =>
        {
            if (Selected is { } s) app.Liked.Remove(s);
        }, _ => Selected != null);
        ExportCommand = RelayCommand.From(Export, () => app.Liked.Songs.Count > 0);
    }

    public ListCollectionView View { get; }

    public string CountText => _app.Liked.Songs.Count switch
    {
        0 => "Songs you liked while they played.",
        1 => "1 song you liked. Double-click a song to find it on YouTube.",
        int n => $"{n:N0} songs you liked. Double-click a song to find it on YouTube.",
    };

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value ?? "")) View.Refresh();
        }
    }

    public LikedSong? Selected { get => _selected; set => Set(ref _selected, value); }

    public ICommand CopyCommand { get; }
    public ICommand SearchWebCommand { get; }
    public ICommand PlayStationCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ExportCommand { get; }

    private bool Filter(object o) =>
        _search.Length == 0 || o is LikedSong s &&
        (s.Line.Contains(_search, StringComparison.OrdinalIgnoreCase) || s.StationName.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
         (s.Artist?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false) ||
         (s.Album?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false));

    /// <summary>"Artist – Title", or the line the station sent.</summary>
    private static string SongText(LikedSong s) =>
        s.Artist != null && s.Title != null ? $"{s.Artist} – {s.Title}" : s.Line;

    private void SearchWeb(string where)
    {
        if (Selected is not { } s) return;
        var q = Uri.EscapeDataString(s.Artist != null && s.Title != null ? $"{s.Artist} {s.Title}" : s.Line);
        Shell.Open(where switch
        {
            "spotify" => $"https://open.spotify.com/search/{q}",
            "google" => $"https://www.google.com/search?q={q}",
            _ => $"https://www.youtube.com/results?search_query={q}",
        });
    }

    private void Export()
    {
        var dialog = new SaveFileDialog { Filter = "Text file (*.txt)|*.txt|CSV (*.csv)|*.csv", FileName = "Liked songs" };
        if (dialog.ShowDialog() != true) return;
        var csv = dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        static string Q(string? v) => $"\"{(v ?? "").Replace("\"", "\"\"")}\"";
        var sb = new StringBuilder();
        if (csv) sb.AppendLine("Liked,Artist,Title,Album,Year,Station,As announced,Rating");
        foreach (var s in _app.Liked.Songs)
        {
            double stars = s.Rating;
            sb.AppendLine(csv
                ? $"{s.Time:yyyy-MM-dd HH:mm},{Q(s.Artist)},{Q(s.Title)},{Q(s.Album)},{Q(s.Year)},{Q(s.StationName)},{Q(s.Line)},{(stars > 0 ? stars.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}"
                : $"{s.Time:yyyy-MM-dd HH:mm}  {SongText(s)}{(string.IsNullOrEmpty(s.AlbumText) ? "" : $"  ({s.AlbumText})")}  —  {s.StationName}" +
                  (stars > 0 ? $"  ·  {Controls.StarRating.Describe(stars)}" : ""));
        }
        File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);
    }
}

// ====================================================================== Recordings

public sealed class RecordingFile
{
    public RecordingFile(FileInfo info)
    {
        FullPath = info.FullName;
        Name = Path.GetFileNameWithoutExtension(info.Name);
        Format = info.Extension.TrimStart('.').ToUpperInvariant();
        Size = info.Length;
        Created = info.CreationTime;
    }

    public string FullPath { get; }
    public string Name { get; }
    public string Format { get; }
    public long Size { get; }
    public DateTime Created { get; }
    public string CreatedText => Created.ToString("g");
}

/// <summary>One scheduled recording, as the Recordings page lists it.</summary>
public sealed class ScheduleItem : ObservableObject
{
    private readonly RecordingScheduler _scheduler;

    public ScheduleItem(ScheduledRecording schedule, RecordingScheduler scheduler)
    {
        Schedule = schedule;
        _scheduler = scheduler;
        StopCommand = RelayCommand.From(() => _scheduler.Stop(Schedule));
        RemoveCommand = RelayCommand.From(() =>
        {
            if (!_scheduler.IsRecording(Schedule) || Dialogs.Confirm($"Stop recording {Schedule.StationName} and remove this schedule?", "Scheduled recording"))
                _scheduler.Remove(Schedule);
        });
    }

    public ScheduledRecording Schedule { get; }
    public string StationName => Schedule.StationName;
    public string WhenText => RecordingScheduler.WhenText(Schedule);
    public bool IsRecording => _scheduler.IsRecording(Schedule);

    public bool Enabled
    {
        get => Schedule.Enabled;
        set { _scheduler.SetEnabled(Schedule, value); Refresh(); }
    }

    public string StatusText
    {
        get
        {
            if (_scheduler.EndsAt(Schedule) is { } end) return $"Recording now, until {end:HH:mm}";
            var now = DateTime.Now;
            if (RecordingScheduler.NextStart(Schedule, now) is { } next)
            {
                string day = next.Date == now.Date ? "today" : next.Date == now.Date.AddDays(1) ? "tomorrow" : next.ToString("ddd d MMM");
                return $"Next: {day} at {next:HH:mm}";
            }
            if (Schedule.Date != null)
                return Schedule.LastStarted != null ? $"Recorded {Schedule.LastStarted:d MMM}" : Schedule.Enabled ? "" : "Missed or switched off";
            return Schedule.Enabled ? "No days chosen" : "Switched off";
        }
    }

    public ICommand StopCommand { get; }
    public ICommand RemoveCommand { get; }

    public void Refresh() => OnPropertyChanged(string.Empty);
}

public sealed class RecordingsPageViewModel : ObservableObject
{
    private static readonly string[] AudioExtensions = { ".mp3", ".aac", ".ogg", ".flac", ".m4a", ".opus", ".wav" };
    private readonly App _app;
    private RecordingFile? _selected;
    private bool _isAdding;
    private Station? _newStation;
    private bool _newOnce = true;
    private DateTime _newDate = DateTime.Today;
    private string _newHour = "20", _newMinute = "00";
    private FilterOption? _newDuration;

    public RecordingsPageViewModel(App app)
    {
        _app = app;
        Recorder = app.Recorder;
        Player = app.Player;
        Scheduler = app.Scheduler;
        var order = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
        NewDays = order.Select(d => new DayToggle(d, false, () => { })).ToList();
        Hours = Enumerable.Range(0, 24).Select(h => h.ToString("00")).ToList();
        Minutes = Enumerable.Range(0, 12).Select(m => (m * 5).ToString("00")).ToList();
        Durations = new[] { 15, 30, 45, 60, 90, 120, 180, 240, 360 }
            .Select(m => new FilterOption(RecordingScheduler.DurationText(m), m.ToString())).ToList();
        _newDuration = Durations[3];

        Scheduler.Changed += (_, _) => RefreshSchedules();
        Scheduler.Finished += (_, _) => Refresh();
        AddScheduleCommand = RelayCommand.From(BeginAdd);
        SaveScheduleCommand = RelayCommand.From(SaveSchedule, () => NewStation != null && (NewOnce || NewDays.Any(d => d.IsChecked)));
        CancelScheduleCommand = RelayCommand.From(() => IsAdding = false);
        // The status of the schedules ("Next: today at 20:00") moves on with the clock
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        clock.Tick += (_, _) => { foreach (var s in Schedules) s.Refresh(); };
        clock.Start();
        RefreshSchedules();

        Recorder.Finished += (_, _) => Refresh();
        Recorder.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StreamRecorder.IsRecording)) Refresh();
        };

        RefreshCommand = RelayCommand.From(Refresh);
        OpenCommand = new RelayCommand(p => Shell.Open((p as RecordingFile ?? Selected)?.FullPath));
        ShowInFolderCommand = new RelayCommand(p =>
        {
            if ((p as RecordingFile ?? Selected) is { } f) Shell.ShowInExplorer(f.FullPath);
        });
        DeleteCommand = new RelayCommand(p => Delete(p as RecordingFile ?? Selected));
        OpenFolderCommand = RelayCommand.From(() =>
        {
            Directory.CreateDirectory(Recorder.Folder);
            Shell.Open(Recorder.Folder);
        });
        ChangeFolderCommand = RelayCommand.From(ChangeFolder);
        RecordCommand = new AsyncRelayCommand(async _ =>
        {
            if (Recorder.IsRecording) Recorder.Stop();
            else if (Player.CurrentStation is { } s) await Recorder.StartAsync(s);
        }, _ => Recorder.IsRecording || Player.CurrentStation != null);
    }

    public StreamRecorder Recorder { get; }
    public PlayerService Player { get; }
    public RecordingScheduler Scheduler { get; }
    public ObservableCollection<RecordingFile> Files { get; } = new();

    // ---- scheduled recordings

    public ObservableCollection<ScheduleItem> Schedules { get; } = new();
    public bool HasSchedules => Schedules.Count > 0;
    public ObservableCollection<Station> ScheduleStations { get; } = new();
    public IReadOnlyList<DayToggle> NewDays { get; }
    public IReadOnlyList<string> Hours { get; }
    public IReadOnlyList<string> Minutes { get; }
    public IReadOnlyList<FilterOption> Durations { get; }

    public ICommand AddScheduleCommand { get; }
    public ICommand SaveScheduleCommand { get; }
    public ICommand CancelScheduleCommand { get; }

    /// <summary>The form for a new scheduled recording is open.</summary>
    public bool IsAdding { get => _isAdding; set => Set(ref _isAdding, value); }

    public Station? NewStation { get => _newStation; set => Set(ref _newStation, value); }

    /// <summary>The new recording happens once (on <see cref="NewDate"/>) rather than every week.</summary>
    public bool NewOnce
    {
        get => _newOnce;
        set { if (Set(ref _newOnce, value)) OnPropertyChanged(nameof(NewWeekly)); }
    }

    public bool NewWeekly { get => !_newOnce; set => NewOnce = !value; }
    public DateTime NewDate { get => _newDate; set => Set(ref _newDate, value < DateTime.Today ? DateTime.Today : value); }
    public string NewHour { get => _newHour; set => Set(ref _newHour, value); }
    public string NewMinute { get => _newMinute; set => Set(ref _newMinute, value); }
    public FilterOption? NewDuration { get => _newDuration; set => Set(ref _newDuration, value); }

    private void BeginAdd()
    {
        ScheduleStations.Clear();
        var lib = _app.Library;
        var current = Player.CurrentStation is { IsLocal: false } c && lib.IsInLibrary(c) ? c : null;
        var candidates = lib.Stations.Where(s => s.IsFavorite)
            .Concat(lib.Stations.Where(s => s.LastPlayed != null).OrderByDescending(s => s.LastPlayed).Take(30))
            .Concat(lib.Stations.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase));
        if (current != null) candidates = candidates.Prepend(current);
        foreach (var s in candidates.Distinct().Take(400)) ScheduleStations.Add(s);
        NewStation = current ?? ScheduleStations.FirstOrDefault();
        // Start in the next whole hour
        var next = DateTime.Now.AddHours(1);
        NewHour = next.Hour.ToString("00");
        NewMinute = "00";
        NewDate = next.Date;
        IsAdding = true;
        CommandManager.InvalidateRequerySuggested();
    }

    private void SaveSchedule()
    {
        if (NewStation is not { } station) return;
        int.TryParse(NewHour, out int hour);
        int.TryParse(NewMinute, out int minute);
        int.TryParse(NewDuration?.Value, out int minutes);
        var schedule = new ScheduledRecording
        {
            StationId = station.Id,
            StationName = station.Name,
            Hour = Math.Clamp(hour, 0, 23),
            Minute = Math.Clamp(minute, 0, 59),
            DurationMinutes = minutes > 0 ? minutes : 60,
            Date = NewOnce ? NewDate.Date : null,
            Days = NewOnce ? new List<DayOfWeek>() : NewDays.Where(d => d.IsChecked).Select(d => d.Day).ToList(),
        };
        if (schedule.Date is { } date && date.AddHours(schedule.Hour).AddMinutes(schedule.Minute + schedule.DurationMinutes) <= DateTime.Now)
        {
            Dialogs.Info("That time has already passed. Pick a later time or another day.");
            return;
        }
        Scheduler.Add(schedule);
        IsAdding = false;
    }

    private void RefreshSchedules()
    {
        Schedules.Clear();
        var now = DateTime.Now;
        // Running first, then by when they record next, then the ones that are over
        foreach (var r in Scheduler.Schedules
                     .OrderByDescending(Scheduler.IsRecording)
                     .ThenBy(r => RecordingScheduler.NextStart(r, now) ?? DateTime.MaxValue)
                     .ThenBy(r => r.StationName, StringComparer.CurrentCultureIgnoreCase))
            Schedules.Add(new ScheduleItem(r, Scheduler));
        OnPropertyChanged(nameof(HasSchedules));
    }
    public RecordingFile? Selected { get => _selected; set => Set(ref _selected, value); }
    public string Folder => Recorder.Folder;
    public bool HasFiles => Files.Count > 0;

    public ICommand RefreshCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand ShowInFolderCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand ChangeFolderCommand { get; }
    public ICommand RecordCommand { get; }

    public void Refresh()
    {
        Files.Clear();
        try
        {
            var dir = new DirectoryInfo(Recorder.Folder);
            if (dir.Exists)
            {
                foreach (var f in dir.EnumerateFiles().Where(f => AudioExtensions.Contains(f.Extension.ToLowerInvariant()))
                                     .OrderByDescending(f => f.CreationTime))
                    Files.Add(new RecordingFile(f));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Listing recordings failed", ex);
        }
        OnPropertyChanged(nameof(Folder));
        OnPropertyChanged(nameof(HasFiles));
    }

    private void Delete(RecordingFile? file)
    {
        if (file == null) return;
        if (Recorder.IsRecording && string.Equals(Recorder.CurrentFile, file.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            Dialogs.Info("That file is still being recorded. Stop the recording first.");
            return;
        }
        if (!Dialogs.Confirm($"Move \"{file.Name}\" to the Recycle Bin?", "Delete recording")) return;
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file.FullPath,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception ex)
        {
            App.ReportError("Couldn't delete the recording", ex);
        }
        Refresh();
    }

    private void ChangeFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Choose where recordings are saved", InitialDirectory = Recorder.Folder };
        if (dialog.ShowDialog() != true) return;
        _app.Settings.Current.RecordingsFolder = dialog.FolderName;
        _app.Settings.Save();
        Refresh();
    }
}

// ====================================================================== Sleep timer & alarm

public sealed class DayToggle : ObservableObject
{
    private readonly Action _changed;
    private bool _isChecked;

    public DayToggle(DayOfWeek day, bool isChecked, Action changed)
    {
        Day = day;
        _isChecked = isChecked;
        _changed = changed;
    }

    public DayOfWeek Day { get; }
    public string Label => System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(Day);

    public bool IsChecked
    {
        get => _isChecked;
        set { if (Set(ref _isChecked, value)) _changed(); }
    }
}

public sealed class TimersPageViewModel : ObservableObject
{
    private readonly App _app;
    private readonly AlarmSettings _alarm;

    public TimersPageViewModel(App app)
    {
        _app = app;
        _alarm = app.Settings.Current.Alarm;
        Sleep = app.SleepTimer;
        Alarm = app.Alarm;

        var order = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
        Days = order.Select(d => new DayToggle(d, _alarm.Days.Contains(d), SaveDays)).ToList();
        Hours = Enumerable.Range(0, 24).Select(h => h.ToString("00")).ToList();
        Minutes = Enumerable.Range(0, 60).Select(m => m.ToString("00")).ToList();

        StartSleepCommand = new RelayCommand(p => { if (int.TryParse(p?.ToString(), out var m)) Sleep.Start(m); });
        ExtendSleepCommand = RelayCommand.From(() => Sleep.Extend(15), () => Sleep.IsActive);
        CancelSleepCommand = RelayCommand.From(() => Sleep.Cancel(), () => Sleep.IsActive);
        TestAlarmCommand = RelayCommand.From(() => Alarm.Fire(), () => AlarmStations.Count > 0);
        UseCurrentStationCommand = RelayCommand.From(() =>
        {
            if (app.Player.CurrentStation is { } s && app.Library.IsInLibrary(s))
            {
                if (!AlarmStations.Contains(s)) AlarmStations.Insert(0, s);
                AlarmStation = s;
            }
        }, () => app.Library.IsInLibrary(app.Player.CurrentStation));
        WeekdaysCommand = RelayCommand.From(() => SetDays(d => d is not (DayOfWeek.Saturday or DayOfWeek.Sunday)));
        EverydayCommand = RelayCommand.From(() => SetDays(_ => true));
    }

    public SleepTimerService Sleep { get; }
    public AlarmService Alarm { get; }
    public IReadOnlyList<DayToggle> Days { get; }
    public IReadOnlyList<string> Hours { get; }
    public IReadOnlyList<string> Minutes { get; }
    public ObservableCollection<Station> AlarmStations { get; } = new();
    public int[] SleepPresets { get; } = { 15, 30, 45, 60, 90, 120 };
    public int[] FadeOptions { get; } = { 0, 1, 2, 5, 10 };

    public ICommand StartSleepCommand { get; }
    public ICommand ExtendSleepCommand { get; }
    public ICommand CancelSleepCommand { get; }
    public ICommand TestAlarmCommand { get; }
    public ICommand UseCurrentStationCommand { get; }
    public ICommand WeekdaysCommand { get; }
    public ICommand EverydayCommand { get; }

    public bool SleepFadeOut
    {
        get => _app.Settings.Current.SleepFadeOut;
        set { _app.Settings.Current.SleepFadeOut = value; _app.Settings.Save(); OnPropertyChanged(); }
    }

    public bool AlarmEnabled
    {
        get => _alarm.Enabled;
        set { _alarm.Enabled = value; SaveAlarm(); OnPropertyChanged(); }
    }

    public string AlarmHour
    {
        get => _alarm.Hour.ToString("00");
        set { if (int.TryParse(value, out var h)) { _alarm.Hour = Math.Clamp(h, 0, 23); SaveAlarm(); } OnPropertyChanged(); }
    }

    public string AlarmMinute
    {
        get => _alarm.Minute.ToString("00");
        set { if (int.TryParse(value, out var m)) { _alarm.Minute = Math.Clamp(m, 0, 59); SaveAlarm(); } OnPropertyChanged(); }
    }

    public int AlarmVolume
    {
        get => _alarm.Volume;
        set { _alarm.Volume = Math.Clamp(value, 5, 100); SaveAlarm(); OnPropertyChanged(); }
    }

    public int AlarmFadeMinutes
    {
        get => _alarm.FadeInMinutes;
        set { _alarm.FadeInMinutes = value; SaveAlarm(); OnPropertyChanged(); }
    }

    public Station? AlarmStation
    {
        get => _app.Library.Get(_alarm.StationId);
        set { _alarm.StationId = value?.Id; SaveAlarm(); OnPropertyChanged(); }
    }

    /// <summary>Called when the page is shown: offers favorites and recently played stations for the alarm.</summary>
    public void Refresh()
    {
        AlarmStations.Clear();
        var lib = _app.Library;
        var candidates = lib.Stations.Where(s => s.IsFavorite)
            .Concat(lib.Stations.Where(s => s.LastPlayed != null).OrderByDescending(s => s.LastPlayed).Take(30))
            .Concat(lib.Stations.Take(50));
        if (AlarmStation is { } current) candidates = candidates.Prepend(current);
        foreach (var s in candidates.Distinct().Take(250)) AlarmStations.Add(s);
        OnPropertyChanged(nameof(AlarmStation));
        Alarm.Refresh();
    }

    private void SetDays(Func<DayOfWeek, bool> include)
    {
        foreach (var d in Days) d.IsChecked = include(d.Day);
    }

    private void SaveDays()
    {
        _alarm.Days = Days.Where(d => d.IsChecked).Select(d => d.Day).ToList();
        SaveAlarm();
    }

    private void SaveAlarm()
    {
        _app.Settings.Save();
        Alarm.Refresh();
    }
}

// ====================================================================== Settings

public sealed class SettingsPageViewModel : ObservableObject
{
    private readonly App _app;
    private AppSettings S => _app.Settings.Current;

    public SettingsPageViewModel(App app)
    {
        _app = app;
        EqualizerOptions = new List<FilterOption> { new("Off", "off"), new("Custom (your faders)", "custom") };
        var presets = PlayerService.GetEqualizerPresets();
        for (int i = 0; i < presets.Count; i++) EqualizerOptions.Add(new FilterOption(presets[i], i.ToString()));
        // The equalizer unit on the radio changes the same settings
        app.Player.Equalizer.Changed += (_, _) => OnPropertyChanged(nameof(SelectedEqualizer));
        // So do the radio's menu and the library's Widget mode key
        app.WidgetModeChanged += (_, _) => OnPropertyChanged(nameof(WidgetMode));

        OpenDataFolderCommand = RelayCommand.From(() => Shell.Open(AppPaths.DataDir));
        ExportCommand = AsyncRelayCommand.From(ExportAsync);
        ImportCommand = RelayCommand.From(Import);
        ChooseExportFolderCommand = RelayCommand.From(ChooseExportFolder);
        ExportNowCommand = AsyncRelayCommand.From(() => app.Exports.RunScheduledAsync(now: true), () => S.AutoExport && !app.Exports.IsRunning);
        OpenExportFolderCommand = RelayCommand.From(() =>
        {
            Directory.CreateDirectory(AutoExportFolder);
            Shell.Open(AutoExportFolder);
        });
        app.Exports.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(AutoExport));
            OnPropertyChanged(nameof(AutoExportFolder));
            OnPropertyChanged(nameof(SelectedAutoExportInterval));
            OnPropertyChanged(nameof(SelectedAutoExportKeep));
            OnPropertyChanged(nameof(AutoExportStatus));
            CommandManager.InvalidateRequerySuggested();
        };
        BackupCommand = RelayCommand.From(Backup);
        RestoreCommand = RelayCommand.From(Restore);
        ClearLibraryCommand = RelayCommand.From(ClearLibrary, () => app.Library.Stations.Count > 0);
        OpenRadioBrowserCommand = RelayCommand.From(() => Shell.Open("https://www.radio-browser.info"));
        OpenVisualizerCommand = RelayCommand.From(() => app.ShowVisualizer());
        OpenPresetsFolderCommand = RelayCommand.From(() =>
        {
            System.IO.Directory.CreateDirectory(AppPaths.PresetsDir);
            Shell.Open(AppPaths.PresetsDir);
        });
        PickTextColorCommand = RelayCommand.From(() => Views.TextColorWindow.Open(app.MainWindow));
        // The radio's Weather menu changes the same settings, and the status follows the checks
        app.Alerts.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(WeatherAlerts));
            OnPropertyChanged(nameof(SelectedAlertLevel));
            OnPropertyChanged(nameof(WeatherAlertNotify));
            OnPropertyChanged(nameof(WeatherAlertInterrupt));
            OnPropertyChanged(nameof(SelectedInterruptChoice));
            OnPropertyChanged(nameof(AlertStatus));
        };
        // The radio's menu and the color wheel change the same settings; show them once the change is done
        Controls.RadioText.SettingChanged += (_, _) => app.Dispatcher.BeginInvoke(() =>
        {
            SyncTextColors();
            OnPropertyChanged(nameof(RadioKeysMatchText));
        });
        SyncTextColors();
        BacklightSwatches = Controls.Backlight.Colors.Select(c => new BacklightSwatch(c, this)).ToList();
        UseBacklightSetCommand = new RelayCommand(p =>
        {
            if (p is not Controls.BacklightColorSet set) return;
            S.BacklightColors = set.Colors.ToList();
            S.BacklightAlbumColors = false;
            SaveBacklight();
        });
    }

    public IReadOnlyList<string> Themes { get; } = new[] { "System", "Light", "Dark" };
    public List<FilterOption> EqualizerOptions { get; }
    public IReadOnlyList<FilterOption> BufferOptions { get; } = new[]
    {
        new FilterOption("Low latency (0.5 s)", "500"), new FilterOption("Normal (1.5 s)", "1500"),
        new FilterOption("Stable (3 s)", "3000"), new FilterOption("Very stable (6 s)", "6000"),
    };
    private static readonly FilterOption[] SizePresets =
    {
        new FilterOption("Small", "0.7"), new FilterOption("Medium", "0.9"), new FilterOption("Large", "1.1"), new FilterOption("Extra large", "1.35"),
    };
    private FilterOption? _customSize;

    /// <summary>The size presets, and the radio's own size when it was resized by hand to something in between.</summary>
    public IReadOnlyList<FilterOption> WidgetSizes
    {
        get
        {
            double scale = Controls.RadioResize.Clamp(S.WidgetScale);
            if (SizePresets.Any(o => Math.Abs(ScaleOf(o) - scale) < 0.01)) return SizePresets;
            var value = scale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            if (_customSize?.Value != value) _customSize = new FilterOption($"Custom ({Math.Round(scale * 100)}%)", value);
            return SizePresets.Append(_customSize).ToArray();
        }
    }

    private static double ScaleOf(FilterOption size) => double.Parse(size.Value!, System.Globalization.CultureInfo.InvariantCulture);

    public ICommand OpenDataFolderCommand { get; }
    public ICommand OpenVisualizerCommand { get; }
    public ICommand OpenPresetsFolderCommand { get; }

    // ---- modern radio, album art and visualizer

    public IReadOnlyList<FilterOption> WidgetStyles { get; } = new[]
    {
        new FilterOption("Modern", "Modern"), new FilterOption("Vintage", "Vintage"),
    };

    public FilterOption? SelectedWidgetStyle
    {
        get => WidgetStyles.FirstOrDefault(o => o.Value == S.WidgetStyle) ?? WidgetStyles[0];
        set
        {
            if (value?.Value == null || value.Value == S.WidgetStyle) return;
            _app.SetWidgetStyle(value.Value);
            OnPropertyChanged(string.Empty);
        }
    }

    public IReadOnlyList<FilterOption> WidgetScreens { get; } = new[]
    {
        new FilterOption("Album art", "Art"), new FilterOption("Visualizer", "Visualizer"),
        new FilterOption("Art, visualizer beside", "VisualizerPanel"),
        new FilterOption("Visualizer, whole radio", "VisualizerFill"),
    };

    public FilterOption? SelectedWidgetScreen
    {
        get => WidgetScreens.FirstOrDefault(o => o.Value == S.WidgetScreen) ?? WidgetScreens[0];
        set
        {
            if (value?.Value == null) return;
            S.WidgetScreen = value.Value;
            Save();
            _app.RefreshWidgetLayout();
        }
    }

    // ---- VU meters

    public bool VuMeters
    {
        get => S.VuMeters;
        set
        {
            S.VuMeters = value;
            Save();
            _app.RefreshWidgetLayout();
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<FilterOption> VuMeterThemes { get; } =
        Controls.VuTheme.All.Select(t => new FilterOption(t.Name, t.Key)).ToList();

    public FilterOption? SelectedVuMeterTheme
    {
        get => VuMeterThemes.FirstOrDefault(o => o.Value == S.VuMeterTheme) ?? VuMeterThemes[0];
        set => SetMeterOption(value, v => S.VuMeterTheme = v);
    }

    public IReadOnlyList<FilterOption> VuMeterModes { get; } = new[]
    {
        new FilterOption("Left and right", "Stereo"), new FilterOption("Bass and treble", "Tone"),
    };

    public FilterOption? SelectedVuMeterMode
    {
        get => VuMeterModes.FirstOrDefault(o => o.Value == S.VuMeterMode) ?? VuMeterModes[0];
        set => SetMeterOption(value, v => S.VuMeterMode = v);
    }

    public IReadOnlyList<FilterOption> VuMeterPositions { get; } = new[]
    {
        new FilterOption("Above the radio", "Above"), new FilterOption("Below the radio", "Below"),
    };

    public FilterOption? SelectedVuMeterPosition
    {
        get => VuMeterPositions.FirstOrDefault(o => o.Value == S.VuMeterPosition) ?? VuMeterPositions[0];
        set => SetMeterOption(value, v => S.VuMeterPosition = v);
    }

    // ---- Spectrum analyzer

    public bool SpectrumAnalyzer
    {
        get => S.SpectrumAnalyzer;
        set
        {
            S.SpectrumAnalyzer = value;
            Save();
            _app.RefreshWidgetLayout();
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<FilterOption> SpectrumLooks { get; } =
        Controls.SpectrumDeck.Looks.Select(o => new FilterOption(o.Name, o.Key)).ToList();

    public FilterOption? SelectedSpectrumLook
    {
        get => SpectrumLooks.FirstOrDefault(o => o.Value == Controls.SpectrumDeck.FindLook(S.SpectrumLook).Key);
        set => SetMeterOption(value, v => S.SpectrumLook = v);
    }

    public IReadOnlyList<FilterOption> SpectrumPatterns { get; } =
        Controls.SpectrumDeck.Patterns.Select(o => new FilterOption(o.Name, o.Key)).ToList();

    public FilterOption? SelectedSpectrumPattern
    {
        get => SpectrumPatterns.FirstOrDefault(o => o.Value == Controls.SpectrumDeck.FindPattern(S.SpectrumPattern).Key);
        set => SetMeterOption(value, v => S.SpectrumPattern = v);
    }

    public FilterOption? SelectedSpectrumPosition
    {
        get => VuMeterPositions.FirstOrDefault(o => o.Value == S.SpectrumPosition) ?? VuMeterPositions[0];
        set => SetMeterOption(value, v => S.SpectrumPosition = v);
    }

    // ---- Equalizer unit

    public bool EqualizerUnit
    {
        get => S.EqualizerUnit;
        set
        {
            S.EqualizerUnit = value;
            Save();
            _app.RefreshWidgetLayout();
            OnPropertyChanged();
        }
    }

    public FilterOption? SelectedEqualizerPosition
    {
        get => VuMeterPositions.FirstOrDefault(o => o.Value == (S.EqualizerPosition == "Above" ? "Above" : "Below"));
        set => SetMeterOption(value, v => S.EqualizerPosition = v);
    }

    // ---- World map unit

    public bool WidgetMap
    {
        get => S.WidgetMap;
        set
        {
            S.WidgetMap = value;
            Save();
            _app.RefreshWidgetLayout();
            OnPropertyChanged();
        }
    }

    public FilterOption? SelectedWidgetMapPosition
    {
        get => VuMeterPositions.FirstOrDefault(o => o.Value == (S.WidgetMapPosition == "Below" ? "Below" : "Above"));
        set => SetMeterOption(value, v => S.WidgetMapPosition = v);
    }

    private void SetMeterOption(FilterOption? option, Action<string> apply)
    {
        if (option?.Value == null) return;
        apply(option.Value);
        Save();
        _app.RefreshWidgetLayout();
    }

    public bool AlbumArtLookup
    {
        get => S.AlbumArtLookup;
        set
        {
            S.AlbumArtLookup = value;
            Save();
            _app.AlbumArt.Refresh();
        }
    }

    public IReadOnlyList<FilterOption> PresetIntervals { get; } = new[]
    {
        new FilterOption("Every 10 seconds", "10"), new FilterOption("Every 20 seconds", "20"), new FilterOption("Every 30 seconds", "30"),
        new FilterOption("Every minute", "60"), new FilterOption("Every 2 minutes", "120"), new FilterOption("Never (keep one preset)", "0"),
    };

    public FilterOption? SelectedPresetInterval
    {
        get => PresetIntervals.FirstOrDefault(o => o.Value == S.VisualizerPresetSeconds.ToString()) ?? PresetIntervals[1];
        set
        {
            if (value?.Value == null) return;
            S.VisualizerPresetSeconds = int.Parse(value.Value);
            Save();
            _app.Visualizer.ApplySettings();
        }
    }

    private List<FilterOption>? _visualizerStyles;

    /// <summary>"All styles" plus the preset pack's folders (Dancer, Fractal, Geometric…).</summary>
    public IReadOnlyList<FilterOption> VisualizerStyles => _visualizerStyles ??= LoadVisualizerStyles();

    private List<FilterOption> LoadVisualizerStyles()
    {
        var list = new List<FilterOption> { new("All styles", "") };
        IReadOnlyList<string> categories = _app.Visualizer.Categories;
        if (categories.Count == 0)
        {
            try
            {
                using var library = new Services.Visualizer.PresetLibrary(Services.Visualizer.VisualizerService.PresetPack, AppPaths.PresetsDir);
                categories = library.Categories;
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't read the visualizer presets", ex);
            }
        }
        list.AddRange(categories.Select(c => new FilterOption(c, c)));
        return list;
    }

    public FilterOption? SelectedVisualizerStyle
    {
        get => VisualizerStyles.FirstOrDefault(o => o.Value == (S.VisualizerCategory ?? "")) ?? VisualizerStyles[0];
        set
        {
            if (value?.Value == null) return;
            S.VisualizerCategory = value.Value;
            Save();
            _app.Visualizer.ApplySettings();
        }
    }

    public IReadOnlyList<FilterOption> WidgetFrameRates { get; } = new[]
    {
        new FilterOption("Smooth (30 frames a second)", "30"),
        new FilterOption("Lighter (20 frames a second)", "20"),
        new FilterOption("Lightest (15 frames a second)", "15"),
    };

    /// <summary>How often the radio's meters, analyzer, equalizer and backlight redraw: fewer is lighter on the computer.</summary>
    public FilterOption? SelectedWidgetFrameRate
    {
        get => WidgetFrameRates.FirstOrDefault(o => o.Value == Controls.DrawClock.Valid(S.WidgetFps).ToString()) ?? WidgetFrameRates[0];
        set
        {
            if (value?.Value == null) return;
            S.WidgetFps = Controls.DrawClock.Valid(int.Parse(value.Value));
            Controls.DrawClock.Rate = S.WidgetFps;
            Save();
        }
    }

    public IReadOnlyList<FilterOption> VisualizerFrameRates { get; } = new[]
    {
        new FilterOption("Smooth (60 frames a second)", "60"), new FilterOption("Light on the computer (30 frames a second)", "30"),
    };

    public FilterOption? SelectedVisualizerFrameRate
    {
        get => VisualizerFrameRates.FirstOrDefault(o => o.Value == S.VisualizerFps.ToString()) ?? VisualizerFrameRates[0];
        set
        {
            if (value?.Value == null) return;
            S.VisualizerFps = int.Parse(value.Value);
            Save();
            _app.Visualizer.ApplySettings();
        }
    }

    public string VisualizerStatus => _app.Visualizer.Error
        ?? $"projectM {Services.Visualizer.VisualizerService.LibraryVersion} · add your own .milk presets to the presets folder";
    public ICommand BackupCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand ClearLibraryCommand { get; }
    public ICommand OpenRadioBrowserCommand { get; }

    public string Theme
    {
        get => S.Theme;
        set { S.Theme = value; Save(); _app.ApplyTheme(value); }
    }

    public bool StartWithWindows
    {
        get => S.StartWithWindows;
        set { S.StartWithWindows = value; StartupRegistration.Set(value); Save(); }
    }

    public bool StartMinimized { get => S.StartMinimized; set { S.StartMinimized = value; Save(); } }
    public bool CloseToTray { get => S.CloseToTray; set { S.CloseToTray = value; Save(); } }
    public bool ShowNotifications { get => S.ShowNotifications; set { S.ShowNotifications = value; Save(); } }
    public bool ResumeOnStartup { get => S.ResumeOnStartup; set { S.ResumeOnStartup = value; Save(); } }

    public bool PartialStars
    {
        get => S.PartialStars;
        set
        {
            S.PartialStars = value;
            Controls.StarRating.AllowPartial = value;
            Save();
        }
    }
    public bool TuningStatic { get => S.TuningStatic; set { S.TuningStatic = value; Save(); } }

    public bool WidgetWxKey
    {
        get => S.WidgetWxKey;
        set { S.WidgetWxKey = value; Save(); _app.RefreshWidgetLayout(); }
    }

    // ---- weather alerts

    public bool WeatherAlerts { get => _app.Alerts.IsEnabled; set => _app.Alerts.SetEnabled(value); }

    public IReadOnlyList<FilterOption> AlertLevels { get; } = new[]
    {
        new FilterOption("Warnings only", Services.WeatherAlertService.WarningsOnly),
        new FilterOption("Warnings and watches", Services.WeatherAlertService.WarningsAndWatches),
        new FilterOption("Warnings, watches and advisories", Services.WeatherAlertService.Everything),
    };

    public FilterOption? SelectedAlertLevel
    {
        get => AlertLevels.FirstOrDefault(o => o.Value == _app.Alerts.Level) ?? AlertLevels[1];
        set { if (value?.Value != null && value.Value != _app.Alerts.Level) _app.Alerts.SetLevel(value.Value); }
    }

    public bool WeatherAlertNotify { get => _app.Alerts.Notifies; set => _app.Alerts.SetNotifies(value); }

    public bool WeatherAlertInterrupt { get => _app.Alerts.Interrupts; set => _app.Alerts.SetInterrupts(value); }

    public IReadOnlyList<FilterOption> InterruptChoices { get; } = new[]
    {
        new FilterOption("Severe and extreme warnings", Services.WeatherAlertService.SevereAndExtreme),
        new FilterOption("Extreme warnings only", Services.WeatherAlertService.ExtremeOnly),
        new FilterOption("Severe warnings only", Services.WeatherAlertService.SevereOnly),
    };

    public FilterOption? SelectedInterruptChoice
    {
        get => InterruptChoices.FirstOrDefault(o => o.Value == _app.Alerts.InterruptsFor) ?? InterruptChoices[0];
        set { if (value?.Value != null && value.Value != _app.Alerts.InterruptsFor) _app.Alerts.SetInterruptsFor(value.Value); }
    }

    public string AlertStatus => _app.Alerts.Status;

    /// <summary>Widget mode: the radio on the desktop with no title bar, and the library as the app's window.</summary>
    public bool WidgetMode
    {
        get => _app.IsWidgetMode;
        set { if (value != _app.IsWidgetMode) _app.SetWidgetMode(value); }
    }

    public bool WidgetTopmost
    {
        get => S.WidgetTopmost;
        set { S.WidgetTopmost = value; Save(); _app.RefreshWidgetLayout(); }
    }

    public bool WidgetGrooves
    {
        get => S.WidgetGrooves;
        set { S.WidgetGrooves = value; Save(); _app.RefreshWidgetLayout(); }
    }

    /// <summary>The panel's finish: the VU meters' own metal, another metal, or a light or dark wood.</summary>
    public IReadOnlyList<FilterOption> PanelFinishes { get; } =
        new[] { new FilterOption("Match the VU meters", Controls.PanelFinish.MatchKey) }
            .Concat(Controls.PanelFinish.All.Select(f => new FilterOption(
                f.Kind == Controls.FinishKind.Wood ? $"{f.Name} ({(f.Light ? "light" : "dark")} wood)" : f.Name, f.Key)))
            .ToList();

    /// <summary>The radio's text color: its own, the album art's, a ready-made color, or the one picked on the wheel.</summary>
    private static readonly FilterOption[] TextColorChoices =
        new[]
        {
            new FilterOption("Default (the radio's own)", Controls.RadioText.DefaultKey),
            new FilterOption("Match the album art", Controls.RadioText.AlbumKey),
        }
        .Concat(Controls.RadioText.Presets.Select(p => new FilterOption(p.Name, Controls.RadioText.ToHex(p.Color))))
        .ToArray();

    private readonly ObservableCollection<FilterOption> _textColors = new(TextColorChoices);

    public IReadOnlyList<FilterOption> TextColors => _textColors;

    /// <summary>
    /// Brings the list up to date with the setting: a color from the wheel joins it, the choice moves, and only then
    /// does a color that's no longer in use leave, so the box never loses its choice on the way.
    /// </summary>
    private void SyncTextColors()
    {
        var key = Controls.RadioText.Key;
        if (!_textColors.Any(o => o.Value == key)) _textColors.Add(new FilterOption($"Your color ({key})", key));
        OnPropertyChanged(nameof(SelectedTextColor));
        for (int i = _textColors.Count - 1; i >= TextColorChoices.Length; i--)
            if (_textColors[i].Value != key) _textColors.RemoveAt(i);
    }

    public FilterOption? SelectedTextColor
    {
        get => _textColors.FirstOrDefault(o => o.Value == Controls.RadioText.Key) ?? _textColors[0];
        set
        {
            if (value?.Value == null || value.Value == Controls.RadioText.Key) return;
            Controls.RadioText.Use(value.Value);
        }
    }

    public bool RadioKeysMatchText
    {
        get => S.RadioKeysMatchText;
        set { if (value != S.RadioKeysMatchText) Controls.RadioText.UseKeys(value); }
    }

    public ICommand PickTextColorCommand { get; }

    public FilterOption? SelectedPanelFinish
    {
        get => PanelFinishes.FirstOrDefault(o => o.Value == S.PanelFinish) ?? PanelFinishes[0];
        set
        {
            if (value?.Value == null) return;
            Views.WidgetMenu.SetFinish(value.Value);
        }
    }

    public FilterOption? SelectedWidgetSize
    {
        get => WidgetSizes.FirstOrDefault(o => Math.Abs(ScaleOf(o) - Controls.RadioResize.Clamp(S.WidgetScale)) < 0.01) ?? SizePresets[1];
        set
        {
            if (value?.Value == null) return;
            S.WidgetScale = double.Parse(value.Value, System.Globalization.CultureInfo.InvariantCulture);
            Save();
            _app.RefreshWidgetLayout();
        }
    }

    public FilterOption? SelectedBuffer
    {
        get => BufferOptions.FirstOrDefault(o => o.Value == S.NetworkCachingMs.ToString()) ?? BufferOptions[1];
        set
        {
            if (value?.Value == null) return;
            S.NetworkCachingMs = int.Parse(value.Value);
            Save();
        }
    }

    public FilterOption? SelectedEqualizer
    {
        get
        {
            var eq = _app.Player.Equalizer;
            if (!eq.On) return EqualizerOptions[0];
            return EqualizerOptions.FirstOrDefault(o => o.Value == eq.Preset.ToString()) ?? EqualizerOptions[1];
        }
        set
        {
            if (value?.Value == null || value == SelectedEqualizer) return;
            var eq = _app.Player.Equalizer;
            switch (value.Value)
            {
                case "off": eq.On = false; break;
                case "custom": eq.On = true; break;
                default: _app.Player.LoadEqualizerPreset(int.Parse(value.Value)); break;
            }
            OnPropertyChanged();
        }
    }

    public string LibraryStats
    {
        get
        {
            var lib = _app.Library;
            return $"{lib.Stations.Count:N0} stations · {lib.FavoriteCount:N0} favorites · {lib.Lists.Count:N0} lists · {lib.History.Count:N0} songs in history";
        }
    }

    public string DataFolder => AppPaths.DataDir;
    public string Version => $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)}";

    // ---- backlight

    public bool Backlight
    {
        get => S.Backlight;
        set { S.Backlight = value; SaveBacklight(); }
    }

    public IReadOnlyList<FilterOption> BacklightEffects { get; } = Controls.Backlight.Effects
        .Select(e => new FilterOption(e.Music ? $"{e.Name} (to the music)" : e.Name, e.Key)).ToList();

    public FilterOption? SelectedBacklightEffect
    {
        get => BacklightEffects.FirstOrDefault(o => o.Value == Controls.Backlight.FindEffect(S.BacklightEffect).Key);
        set
        {
            if (value?.Value == null || value.Value == S.BacklightEffect) return;
            S.BacklightEffect = value.Value;
            SaveBacklight();
        }
    }

    /// <summary>Every color the strip can show; the chosen ones are ringed and numbered in their order around the radio.</summary>
    public IReadOnlyList<BacklightSwatch> BacklightSwatches { get; }

    /// <summary>The ready-made sets of several colors.</summary>
    public IReadOnlyList<Controls.BacklightColorSet> BacklightSets { get; } = Controls.Backlight.ColorSets.Where(c => c.Colors.Length > 1).ToList();

    public ICommand UseBacklightSetCommand { get; }

    /// <summary>Adds a color to the strip, or takes it out (unless it's the only one).</summary>
    internal void ToggleBacklightColor(string hex)
    {
        var colors = S.BacklightAlbumColors ? new List<string>() : S.BacklightColors.ToList();
        int i = colors.FindIndex(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase));
        if (i >= 0)
        {
            if (colors.Count == 1) return;
            colors.RemoveAt(i);
        }
        else colors.Add(hex);
        S.BacklightColors = colors;
        S.BacklightAlbumColors = false;
        SaveBacklight();
    }

    public bool BacklightAlbumColors
    {
        get => S.BacklightAlbumColors;
        set { S.BacklightAlbumColors = value; SaveBacklight(); }
    }

    public double BacklightBrightness
    {
        get => Math.Round(S.BacklightBrightness * 100);
        set
        {
            double v = Math.Clamp(Math.Round(value) / 100, 0.05, 1);
            if (Math.Abs(v - S.BacklightBrightness) < 0.001) return;
            S.BacklightBrightness = v;
            SaveBacklight();
        }
    }

    public string BacklightBrightnessText => $"{Math.Round(S.BacklightBrightness * 100)}%";

    public double BacklightSpeed
    {
        get => S.BacklightSpeed;
        set
        {
            double v = Math.Clamp(value, 0.25, 3);
            if (Math.Abs(v - S.BacklightSpeed) < 0.001) return;
            S.BacklightSpeed = v;
            SaveBacklight();
        }
    }

    public string BacklightSpeedText => $"{S.BacklightSpeed:0.##}×";

    public IReadOnlyList<FilterOption> BacklightSizes { get; } = Controls.Backlight.Sizes.Select(x => new FilterOption(x.Name, x.Key)).ToList();

    public FilterOption? SelectedBacklightSize
    {
        get => BacklightSizes.FirstOrDefault(o => o.Value == Controls.Backlight.FindSize(S.BacklightSize).Key);
        set
        {
            if (value?.Value == null || value.Value == S.BacklightSize) return;
            S.BacklightSize = value.Value;
            SaveBacklight();
        }
    }

    private void SaveBacklight()
    {
        Save();
        foreach (var swatch in BacklightSwatches) swatch.Refresh();
        Controls.Backlight.NotifyChanged();
    }

    public void Refresh()
    {
        S.StartWithWindows = StartupRegistration.IsEnabled();
        SyncTextColors();
        OnPropertyChanged(string.Empty);
        foreach (var swatch in BacklightSwatches) swatch.Refresh();
        LoadOutputDevices();
    }

    // ---- sound device, leveling, an equalizer for each station

    public ObservableCollection<FilterOption> OutputDevices { get; } = new() { new FilterOption("Windows default", "") };
    private bool _loadingDevices;

    public FilterOption? SelectedOutputDevice
    {
        get => OutputDevices.FirstOrDefault(o => o.Value == (S.AudioDevice ?? "")) ?? OutputDevices[0];
        set
        {
            if (value == null || _loadingDevices) return;
            _app.Player.SetOutputDevice(value.Value, value.Display);
            OnPropertyChanged();
        }
    }

    private async void LoadOutputDevices()
    {
        var devices = await _app.Player.GetOutputDevicesAsync();
        _loadingDevices = true;
        try
        {
            OutputDevices.Clear();
            OutputDevices.Add(new FilterOption("Windows default", ""));
            foreach (var d in devices) OutputDevices.Add(new FilterOption(d.Name, d.Id));
            if (S.AudioDevice is { } id && devices.All(d => d.Id != id))
                OutputDevices.Add(new FilterOption($"{S.AudioDeviceName ?? "The chosen device"} (not connected)", id));
        }
        finally
        {
            _loadingDevices = false;
        }
        OnPropertyChanged(nameof(SelectedOutputDevice));
    }

    public bool VolumeLeveling
    {
        get => S.VolumeLeveling;
        set { _app.Leveler.Enabled = value; OnPropertyChanged(); }
    }

    public bool EqualizerPerStation
    {
        get => _app.Player.EqualizerPerStation;
        set { _app.Player.EqualizerPerStation = value; OnPropertyChanged(); }
    }

    private void Save()
    {
        _app.Settings.Save();
        OnPropertyChanged(string.Empty);
    }

    private void Backup()
    {
        var dialog = new SaveFileDialog
        {
            Filter = $"{App.AppName} backup (*.json)|*.json",
            FileName = $"{App.AppName} backup {DateTime.Now:yyyy-MM-dd}",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var snapshot = _app.Library.Snapshot();
            PlaylistIO.Export(dialog.FileName, snapshot.Stations, snapshot);
            Dialogs.Info($"Backed up {snapshot.Stations.Count:N0} stations and {snapshot.Lists.Count:N0} lists.");
        }
        catch (Exception ex)
        {
            App.ReportError("Backup failed", ex);
        }
    }

    private void Restore()
    {
        var dialog = new OpenFileDialog { Filter = $"{App.AppName} backup (*.json)|*.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var result = PlaylistIO.Import(dialog.FileName);
            if (result.Backup != null)
            {
                var (stations, lists) = _app.Library.MergeBackup(result.Backup);
                Dialogs.Info($"Restored {stations:N0} new stations and {lists:N0} lists. Nothing in your current library was removed.");
            }
            else
            {
                int added = _app.Library.AddStations(result.Stations);
                Dialogs.Info($"Imported {added:N0} new stations.");
            }
            OnPropertyChanged(nameof(LibraryStats));
        }
        catch (Exception ex)
        {
            App.ReportError("Restore failed", ex);
        }
    }

    // ------------------------------------------------------------------ export

    public ICommand ExportCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand ChooseExportFolderCommand { get; }
    public ICommand ExportNowCommand { get; }
    public ICommand OpenExportFolderCommand { get; }

    /// <summary>Export everything on a schedule, to the folder chosen.</summary>
    public bool AutoExport
    {
        get => S.AutoExport;
        set { if (value != S.AutoExport) _app.Exports.SetAuto(value); }
    }

    public string AutoExportFolder => string.IsNullOrWhiteSpace(S.AutoExportFolder) ? ExportService.DefaultFolder : S.AutoExportFolder;

    public IReadOnlyList<FilterOption> AutoExportIntervals { get; } = new[]
    {
        new FilterOption("Day", ExportService.Daily),
        new FilterOption("Week", ExportService.Weekly),
        new FilterOption("Month", ExportService.Monthly),
    };

    public FilterOption? SelectedAutoExportInterval
    {
        get => AutoExportIntervals.FirstOrDefault(o => o.Value == S.AutoExportEvery) ?? AutoExportIntervals[1];
        set { if (value?.Value is { } every && every != S.AutoExportEvery) _app.Exports.SetEvery(every); }
    }

    public IReadOnlyList<FilterOption> AutoExportKeeps { get; } = new[]
    {
        new FilterOption("The newest 5", "5"),
        new FilterOption("The newest 10", "10"),
        new FilterOption("The newest 30", "30"),
        new FilterOption("All of them", "0"),
    };

    public FilterOption? SelectedAutoExportKeep
    {
        get => AutoExportKeeps.FirstOrDefault(o => o.Value == S.AutoExportKeep.ToString()) ?? AutoExportKeeps[1];
        set { if (int.TryParse(value?.Value, out int keep) && keep != S.AutoExportKeep) _app.Exports.SetKeep(keep); }
    }

    /// <summary>The last scheduled export and the next one, or why the last one failed.</summary>
    public string AutoExportStatus
    {
        get
        {
            var exports = _app.Exports;
            if (exports.IsRunning) return "Exporting…";
            string last = S.LastAutoExport is { } at
                ? $"Last export: {at:d MMM yyyy, HH:mm} ({S.LastAutoExportFile})."
                : "No scheduled export yet.";
            if (!S.AutoExport) return S.LastAutoExport == null ? "" : last;
            if (S.LastAutoExportError is { } error) return $"The last try didn't work: {error} It tries again in a while. {last}";
            if (exports.NextDue is { } next && S.LastAutoExport != null)
                return $"{last} Next: {next:dddd d MMM}, around {next:HH:mm} (or soon after the app starts, if it's closed then).";
            return last;
        }
    }

    private async Task ExportAsync()
    {
        var dialog = new SaveFileDialog
        {
            Filter = $"{App.AppName} export (*.zip)|*.zip",
            FileName = ExportService.NewFileName(),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var result = await _app.Exports.ExportAsync(dialog.FileName);
            Dialogs.Info($"Exported everything: {result.Files:N0} files, {SizeText(result.Bytes)} before packing, to\n{result.Path}");
        }
        catch (Exception ex)
        {
            App.ReportError("Export failed", ex);
        }
    }

    private void Import()
    {
        var dialog = new OpenFileDialog
        {
            Filter = $"{App.AppName} export (*.zip)|*.zip",
            InitialDirectory = Directory.Exists(AutoExportFolder) ? AutoExportFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true) return;
        ExportManifest manifest;
        try
        {
            manifest = ExportService.ReadManifest(dialog.FileName);
        }
        catch (Exception ex)
        {
            App.ReportError("Couldn't read that export", ex);
            return;
        }
        if (!Dialogs.Confirm($"Replace everything in {App.AppName} with the export from {manifest.Exported:d MMMM yyyy, HH:mm}?\n\n"
                + "Your settings, stations and lists, songs, likes and ratings are replaced by the ones in the export. What you have now "
                + "is kept in the data folder, in a \"Before import\" folder.\n\n"
                + $"{App.AppName} restarts to finish.", "Import an export"))
            return;
        try
        {
            ExportService.PrepareImport(dialog.FileName);
        }
        catch (Exception ex)
        {
            App.ReportError("Couldn't import that export", ex);
            return;
        }
        _app.RestartApp();
    }

    private void ChooseExportFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose where the exports go",
            InitialDirectory = Directory.Exists(AutoExportFolder) ? AutoExportFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true) return;
        _app.Exports.SetFolder(dialog.FolderName);
    }

    private static string SizeText(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{Math.Max(1, bytes / 1024):N0} KB";

    private void ClearLibrary()
    {
        int n = _app.Library.Stations.Count;
        if (!Dialogs.Confirm($"Remove all {n:N0} stations from your library?\n\nYour lists will be emptied. Consider making a backup first.", "Clear library"))
            return;
        _app.Player.Stop();
        _app.Library.RemoveStations(_app.Library.Stations.ToList());
        OnPropertyChanged(nameof(LibraryStats));
    }
}

/// <summary>One of the backlight's colors on the Settings page.</summary>
public sealed class BacklightSwatch : ObservableObject
{
    public BacklightSwatch(Controls.BacklightColor color, SettingsPageViewModel owner)
    {
        Name = color.Name;
        Hex = color.Hex;
        var brush = new System.Windows.Media.SolidColorBrush(Controls.Backlight.Parse(color.Hex));
        brush.Freeze();
        Brush = brush;
        ToggleCommand = RelayCommand.From(() => owner.ToggleBacklightColor(Hex));
    }

    public string Name { get; }
    public string Hex { get; }
    public System.Windows.Media.Brush Brush { get; }
    public ICommand ToggleCommand { get; }

    private static AppSettings S => App.Instance.Settings.Current;

    private int Index => S.BacklightAlbumColors ? -1 : S.BacklightColors.FindIndex(c => string.Equals(c, Hex, StringComparison.OrdinalIgnoreCase));

    public bool IsSelected => Index >= 0;

    /// <summary>Its place around the radio, when there's more than one color.</summary>
    public string Order => Index >= 0 && S.BacklightColors.Count > 1 ? (Index + 1).ToString() : "";

    public string Tip => IsSelected ? $"{Name}: click to take it out" : $"{Name}: click to add it";

    public void Refresh() => OnPropertyChanged(string.Empty);
}
