using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;
using Microsoft.Win32;

namespace InternetRadio.ViewModels;

/// <summary>A folder or the loose files in My music, shown above the songs so they can be taken out again.</summary>
public sealed class MusicSource
{
    public MusicSource(string? folder, string display, string tip)
    {
        Folder = folder;
        Display = display;
        Tip = tip;
    }

    /// <summary>The folder; null for the files added one at a time.</summary>
    public string? Folder { get; }

    public string Display { get; }
    public string Tip { get; }
}

/// <summary>My music: the user's own songs, from the folders and files they added.</summary>
public sealed class MusicPageViewModel : ObservableObject
{
    private readonly App _app;
    private readonly MusicLibraryService _music;
    private readonly DispatcherTimer _searchDelay;
    private string? _searchText;
    private MusicTrack? _selectedTrack;
    private IReadOnlyList<MusicTrack> _selectedTracks = Array.Empty<MusicTrack>();

    public MusicPageViewModel(App app)
    {
        _app = app;
        _music = app.Music;
        View = new ListCollectionView(_music.Tracks) { Filter = Matches };

        _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            View.Refresh();
            RaiseCounts();
        };

        AddFolderCommand = RelayCommand.From(AddFolder);
        AddFilesCommand = RelayCommand.From(AddFiles);
        RescanCommand = RelayCommand.From(() => _ = _music.ScanAsync(), () => HasSources && !_music.IsScanning);
        PlayCommand = new RelayCommand(p => Play(p as MusicTrack ?? SelectedTrack), _ => (SelectedTrack ?? First) != null);
        PlayAllCommand = RelayCommand.From(() => Play(First), () => First != null);
        ShuffleCommand = RelayCommand.From(Shuffle, () => First != null);
        RemoveCommand = RelayCommand.From(Remove, () => SelectedTracks.Count > 0);
        ShowInFolderCommand = RelayCommand.From(ShowInFolder, () => SelectedTrack != null);
        RemoveSourceCommand = new RelayCommand(p => RemoveSource(p as MusicSource));
        ClearSearchCommand = RelayCommand.From(() => SearchText = null);

        _music.Changed += (_, _) =>
        {
            RebuildSources();
            RaiseCounts();
        };
        _music.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MusicLibraryService.Status) or nameof(MusicLibraryService.IsScanning)) RaiseCounts();
        };
        RebuildSources();
    }

    public MusicLibraryService Music => _music;
    public ListCollectionView View { get; }
    public List<MusicSource> Sources { get; private set; } = new();

    public ICommand AddFolderCommand { get; }
    public ICommand AddFilesCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand PlayCommand { get; }
    public ICommand PlayAllCommand { get; }
    public ICommand ShuffleCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ShowInFolderCommand { get; }
    public ICommand RemoveSourceCommand { get; }
    public ICommand ClearSearchCommand { get; }

    public string? SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value)) return;
            _searchDelay.Stop();
            _searchDelay.Start();
        }
    }

    public MusicTrack? SelectedTrack { get => _selectedTrack; set => Set(ref _selectedTrack, value); }

    public IReadOnlyList<MusicTrack> SelectedTracks
    {
        get => _selectedTracks;
        set => Set(ref _selectedTracks, value);
    }

    public bool HasSources => _music.Folders.Count > 0 || _music.Files.Count > 0;

    /// <summary>Songs shown (after the search).</summary>
    public int ItemCount => View.Count;

    public bool IsEmpty => _music.Tracks.Count == 0 && !_music.IsScanning;

    public string Subtitle
    {
        get
        {
            if (_music.Tracks.Count == 0)
                return _music.IsScanning ? "Looking through your music…" : "Play the songs on this PC alongside the radio";
            double seconds = _music.Tracks.Sum(t => t.Seconds);
            int minutes = (int)Math.Max(1, Math.Round(seconds / 60));
            var length = seconds >= 3600 ? $"{seconds / 3600:0.#} hours" : minutes == 1 ? "1 minute" : $"{minutes} minutes";
            var shown = !string.IsNullOrWhiteSpace(_searchText) ? $"{View.Count:N0} of {_music.Tracks.Count:N0} songs" : $"{_music.Tracks.Count:N0} songs";
            return $"{shown} · {length}";
        }
    }

    public void OnShown()
    {
        RaiseCounts();
    }

    // ------------------------------------------------------------------ actions

    private void AddFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Add a folder of music",
            Multiselect = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        if (dialog.ShowDialog() == true) _music.Add(dialog.FolderNames);
    }

    private void AddFiles()
    {
        var patterns = string.Join(";", MusicLibraryService.Extensions.Select(e => "*" + e));
        var dialog = new OpenFileDialog
        {
            Title = "Add songs",
            Multiselect = true,
            Filter = $"Music ({string.Join(", ", MusicLibraryService.Extensions.Take(6).Select(e => e.TrimStart('.').ToUpperInvariant()))}, …)|{patterns}|All files|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        if (dialog.ShowDialog() == true) _music.Add(dialog.FileNames);
    }

    /// <summary>Folders and files dropped on the page.</summary>
    public void AddDropped(IEnumerable<string> paths) => _music.Add(paths);

    private MusicTrack? First => View.Cast<MusicTrack>().FirstOrDefault();

    /// <summary>The songs in the order shown, so Next and Previous follow the list (and its sorting).</summary>
    private List<Station> Queue() => View.Cast<MusicTrack>().Select(t => t.Station).ToList();

    private void Play(MusicTrack? track)
    {
        if (track == null) return;
        _app.Player.Play(track.Station, Queue());
    }

    private void Shuffle()
    {
        var queue = Queue();
        if (queue.Count == 0) return;
        var rng = new Random();
        for (int i = queue.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (queue[i], queue[j]) = (queue[j], queue[i]);
        }
        _app.Player.Play(queue[0], queue);
    }

    private void Remove()
    {
        var tracks = SelectedTracks.ToList();
        if (tracks.Count == 0) return;
        var what = tracks.Count == 1 ? $"\"{tracks[0].Title}\"" : $"these {tracks.Count:N0} songs";
        if (!Views.Dialogs.Confirm($"Take {what} out of My music?\n\nThe files stay where they are on your PC.", "Remove songs")) return;
        _music.Remove(tracks);
    }

    private void ShowInFolder()
    {
        if (SelectedTrack is not { } t) return;
        try { Process.Start("explorer.exe", $"/select,\"{t.Path}\""); }
        catch (Exception ex) { App.ReportError("Couldn't open the folder", ex); }
    }

    private void RemoveSource(MusicSource? source)
    {
        if (source == null) return;
        if (source.Folder != null)
        {
            if (!Views.Dialogs.Confirm($"Stop playing the music in \"{source.Folder}\"?\n\nThe files stay where they are on your PC.", "Remove folder")) return;
            _music.RemoveFolder(source.Folder);
        }
        else
        {
            var loose = _music.Tracks.Where(t => _music.Files.Contains(t.Path, StringComparer.OrdinalIgnoreCase)).ToList();
            if (!Views.Dialogs.Confirm($"Take the {loose.Count:N0} songs you added one at a time out of My music?\n\nThe files stay where they are on your PC.", "Remove songs")) return;
            _music.Remove(loose);
        }
    }

    // ------------------------------------------------------------------ internals

    private bool Matches(object item)
    {
        if (string.IsNullOrWhiteSpace(_searchText) || item is not MusicTrack t) return true;
        foreach (var word in _searchText.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Has(t.Title, word) && !Has(t.Artist, word) && !Has(t.AlbumArtist, word) && !Has(t.Album, word) &&
                !Has(t.Genre, word) && !Has(t.YearText, word) && !Has(t.FolderName, word))
                return false;
        }
        return true;

        static bool Has(string? s, string word) => s?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    private void RebuildSources()
    {
        var sources = _music.Folders
            .Select(f => new MusicSource(f, System.IO.Path.GetFileName(f.TrimEnd('\\')) is { Length: > 0 } n ? n : f, f))
            .ToList();
        if (_music.Files.Count > 0)
            sources.Add(new MusicSource(null, $"{_music.Files.Count:N0} song{(_music.Files.Count == 1 ? "" : "s")} added one at a time",
                string.Join("\n", _music.Files.Take(12)) + (_music.Files.Count > 12 ? "\n…" : "")));
        Sources = sources;
        OnPropertyChanged(nameof(Sources));
        OnPropertyChanged(nameof(HasSources));
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Subtitle));
        CommandManager.InvalidateRequerySuggested();
    }
}
