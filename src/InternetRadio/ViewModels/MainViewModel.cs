using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;
using InternetRadio.Views;

namespace InternetRadio.ViewModels;

public enum SectionKind { Discover, Weather, AllStations, Favorites, Recent, MostPlayed, List, History, Recordings, Timers, Settings, Map, Music, Liked, Local }

public sealed class NavItem : ObservableObject
{
    private int? _count;

    public NavItem(SectionKind kind, string title, string glyph)
    {
        Kind = kind;
        Title = title;
        Glyph = glyph;
    }

    public SectionKind Kind { get; }
    public string Title { get; }
    public string Glyph { get; }

    public int? Count
    {
        get => _count;
        set { if (Set(ref _count, value)) OnPropertyChanged(nameof(CountText)); }
    }

    public string CountText => _count is > 0 ? _count.Value.ToString("N0") : "";

    public override string ToString() => Title;
}

public sealed class MainViewModel : ObservableObject
{
    private readonly App _app;
    private NavItem? _selectedNav;
    private StationList? _selectedList;
    private object? _currentPage;
    private bool _countsPending;

    public MainViewModel(App app)
    {
        _app = app;
        Player = app.Player;
        Library = app.Library;
        Recorder = app.Recorder;
        SleepTimer = app.SleepTimer;

        NavItems = new ObservableCollection<NavItem>
        {
            new(SectionKind.Discover, "Discover", ""),
            new(SectionKind.Local, "Local stations", "\uEC05"),
            new(SectionKind.Weather, "Local weather", ""),
            new(SectionKind.Map, "World map", ""),
            new(SectionKind.Music, "My music", ""),
            new(SectionKind.AllStations, "All stations", ""),
            new(SectionKind.Favorites, "Favorites", ""),
            new(SectionKind.Recent, "Recently played", ""),
            new(SectionKind.MostPlayed, "Most played", ""),
            new(SectionKind.Liked, "Liked songs", "\uEB51"),
            new(SectionKind.History, "Song history", ""),
            new(SectionKind.Recordings, "Recordings", ""),
            new(SectionKind.Timers, "Sleep & alarm", ""),
            new(SectionKind.Settings, "Settings", ""),
        };

        LibraryPage = new LibraryPageViewModel(app);
        DiscoverPage = new DiscoverPageViewModel(app);
        WeatherPage = new WeatherPageViewModel(app);
        LocalPage = new LocalStationsPageViewModel(app, WeatherPage);
        MapPage = new MapPageViewModel(app);
        MusicPage = new MusicPageViewModel(app);
        HistoryPage = new HistoryPageViewModel(app);
        LikedPage = new LikedPageViewModel(app);
        RecordingsPage = new RecordingsPageViewModel(app);
        TimersPage = new TimersPageViewModel(app);
        SettingsPage = new SettingsPageViewModel(app);

        TogglePlayCommand = RelayCommand.From(TogglePlay);
        NextCommand = RelayCommand.From(() => Player.Next());
        PreviousCommand = RelayCommand.From(() => Player.Previous());
        ToggleMuteCommand = RelayCommand.From(() => Player.IsMuted = !Player.IsMuted);
        // Songs from My music aren't stations: they can't be favorites or recorded
        ToggleFavoriteCurrentCommand = RelayCommand.From(ToggleFavoriteCurrent, () => Player.CurrentStation is { IsLocal: false });
        ToggleRecordCommand = new AsyncRelayCommand(_ => ToggleRecordAsync(), _ => Player.CurrentStation is { IsLocal: false } || Recorder.IsRecording);
        FindCoverCommand = RelayCommand.From(() => Art.FindAnother(), () => Art.CanFindAnother);
        ToggleLikeCommand = RelayCommand.From(() => app.Liked.ToggleCurrent(), () => app.Liked.CanLikeCurrent);
        ToggleWidgetCommand = RelayCommand.From(() => _app.ToggleWidget());
        ShowVisualizerCommand = RelayCommand.From(() => _app.ShowVisualizer());
        StartSleepCommand = new RelayCommand(p =>
        {
            if (int.TryParse(p?.ToString(), out int minutes)) SleepTimer.Start(minutes);
        });
        CancelSleepCommand = RelayCommand.From(() => SleepTimer.Cancel());
        VolumeUpCommand = RelayCommand.From(() => Player.Volume += 5);
        VolumeDownCommand = RelayCommand.From(() => Player.Volume -= 5);

        NewListCommand = RelayCommand.From(NewList);
        RenameListCommand = new RelayCommand(p => { if (p is StationList l) RenameList(l); });
        DeleteListCommand = new RelayCommand(p => { if (p is StationList l) DeleteList(l); });
        PlayListCommand = new RelayCommand(p =>
        {
            if (p is not StationList l) return;
            var stations = Library.GetListStations(l);
            if (stations.Count > 0) Player.Play(stations[0], stations);
        });
        ShowSectionCommand = new RelayCommand(p =>
        {
            if (Enum.TryParse<SectionKind>(p?.ToString(), out var kind)) Navigate(kind);
        });

        LibraryPage.PropertyChanged += OnPageSelectionChanged;
        DiscoverPage.PropertyChanged += OnPageSelectionChanged;
        WeatherPage.PropertyChanged += OnPageSelectionChanged;
        LocalPage.PropertyChanged += OnPageSelectionChanged;
        MusicPage.PropertyChanged += OnPageSelectionChanged;

        Library.Stations.CollectionChanged += (_, _) => ScheduleCounts();
        Library.FavoriteChanged += (_, _) => ScheduleCounts();
        Library.History.CollectionChanged += (_, _) => ScheduleCounts();
        Player.StationChanged += (_, _) => ScheduleCounts();
        Player.PropertyChanged += OnPlayerChanged;
        app.Weather.Changed += (_, _) => ScheduleCounts();
        app.Local.Changed += (_, _) => ScheduleCounts();
        app.Music.Changed += (_, _) => ScheduleCounts();
        app.Liked.Changed += (_, _) => ScheduleCounts();
        UpdateCounts();

        Navigate(Library.Stations.Count == 0 ? SectionKind.Discover : SectionKind.AllStations);
    }

    public PlayerService Player { get; }
    public AlbumArtService Art => _app.AlbumArt;
    public LikedSongsService Liked => _app.Liked;
    public SongRatingsService Ratings => _app.Ratings;
    public LibraryService Library { get; }
    public StreamRecorder Recorder { get; }
    public SleepTimerService SleepTimer { get; }
    public ObservableCollection<NavItem> NavItems { get; }

    public LibraryPageViewModel LibraryPage { get; }
    public DiscoverPageViewModel DiscoverPage { get; }
    public WeatherPageViewModel WeatherPage { get; }
    public LocalStationsPageViewModel LocalPage { get; }
    public MapPageViewModel MapPage { get; }
    public MusicPageViewModel MusicPage { get; }
    public HistoryPageViewModel HistoryPage { get; }
    public LikedPageViewModel LikedPage { get; }
    public RecordingsPageViewModel RecordingsPage { get; }
    public TimersPageViewModel TimersPage { get; }
    public SettingsPageViewModel SettingsPage { get; }

    public ICommand TogglePlayCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand PreviousCommand { get; }
    public ICommand ToggleMuteCommand { get; }
    public ICommand ToggleFavoriteCurrentCommand { get; }
    public ICommand ToggleRecordCommand { get; }
    public ICommand ToggleWidgetCommand { get; }
    public ICommand ShowVisualizerCommand { get; }
    public ICommand StartSleepCommand { get; }
    public ICommand CancelSleepCommand { get; }
    public ICommand VolumeUpCommand { get; }
    public ICommand VolumeDownCommand { get; }
    public ICommand NewListCommand { get; }
    public ICommand RenameListCommand { get; }
    public ICommand DeleteListCommand { get; }
    public ICommand PlayListCommand { get; }
    public ICommand ShowSectionCommand { get; }

    /// <summary>Shows the next of the other covers found for the song that's playing.</summary>
    public ICommand FindCoverCommand { get; }

    /// <summary>Likes the song that's playing, or unlikes it.</summary>
    public ICommand ToggleLikeCommand { get; }

    public bool IsWidgetVisible => _app.IsWidgetVisible;
    public void RaiseWidgetVisibility() => OnPropertyChanged(nameof(IsWidgetVisible));

    /// <summary>The playing station is in the library and marked as a favorite.</summary>
    public bool IsCurrentFavorite => Player.CurrentStation is { } s && Library.IsInLibrary(s) && s.IsFavorite;

    public bool IsCurrentInLibrary => Library.IsInLibrary(Player.CurrentStation);

    public string FavoriteTip => Player.CurrentStation == null ? "Favorite"
        : !IsCurrentInLibrary ? "Save this station to your library as a favorite"
        : IsCurrentFavorite ? "Remove from favorites" : "Add to favorites";

    public NavItem? SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (!Set(ref _selectedNav, value) || value == null) return;
            if (_selectedList != null)
            {
                _selectedList = null;
                OnPropertyChanged(nameof(SelectedList));
            }
            ShowSection(value.Kind, null);
        }
    }

    public StationList? SelectedList
    {
        get => _selectedList;
        set
        {
            if (!Set(ref _selectedList, value) || value == null) return;
            if (_selectedNav != null)
            {
                _selectedNav = null;
                OnPropertyChanged(nameof(SelectedNav));
            }
            ShowSection(SectionKind.List, value);
        }
    }

    public object? CurrentPage { get => _currentPage; private set => Set(ref _currentPage, value); }

    public void Navigate(SectionKind kind) => SelectedNav = NavItems.First(n => n.Kind == kind);

    // ------------------------------------------------------------------ play button

    private DateTime _pickedAt;

    private void OnPageSelectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LibraryPageViewModel.SelectedStation) or nameof(DiscoverPageViewModel.SelectedResult)
            or nameof(WeatherPageViewModel.Selected) or nameof(LocalStationsPageViewModel.Selected) or nameof(MusicPageViewModel.SelectedTrack))
            _pickedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// ▶ in the player bar. When nothing is playing and a station was picked on the open page after the last one
    /// played, it plays that one, which is what people expect after selecting a row. Otherwise it resumes.
    /// </summary>
    private void TogglePlay()
    {
        if (!Player.IsActive && _pickedAt > Player.LastPlayRequest)
        {
            bool IsCurrent(Station s) => Player.CurrentStation is { } c && (ReferenceEquals(c, s) || c.Id == s.Id);
            switch (CurrentPage)
            {
                case LibraryPageViewModel { SelectedStation: { } s } page when !IsCurrent(s):
                    page.PlayCommand.Execute(s);
                    return;
                case WeatherPageViewModel { Selected: { } w } page when !IsCurrent(w.Station):
                    page.PlayCommand.Execute(w);
                    return;
                case LocalStationsPageViewModel { Selected: { } l } page when !IsCurrent(l.Station):
                    page.PlayCommand.Execute(l);
                    return;
                case MusicPageViewModel { SelectedTrack: { } t } page when !IsCurrent(t.Station):
                    page.PlayCommand.Execute(t);
                    return;
                case DiscoverPageViewModel { SelectedResult: { } r } page
                    when Player.CurrentStation?.RadioBrowserId != r.StationUuid:
                    page.PreviewCommand.Execute(r);
                    return;
            }
        }
        Player.TogglePlayStop();
    }

    private void ShowSection(SectionKind kind, StationList? list)
    {
        switch (kind)
        {
            case SectionKind.Discover:
                CurrentPage = DiscoverPage;
                DiscoverPage.OnShown();
                break;
            case SectionKind.Weather:
                CurrentPage = WeatherPage;
                WeatherPage.OnShown();
                break;
            case SectionKind.Local:
                CurrentPage = LocalPage;
                LocalPage.OnShown();
                break;
            case SectionKind.Map:
                CurrentPage = MapPage;
                MapPage.OnShown();
                break;
            case SectionKind.Music:
                CurrentPage = MusicPage;
                MusicPage.OnShown();
                break;
            case SectionKind.History:
                CurrentPage = HistoryPage;
                break;
            case SectionKind.Liked:
                CurrentPage = LikedPage;
                break;
            case SectionKind.Recordings:
                RecordingsPage.Refresh();
                CurrentPage = RecordingsPage;
                break;
            case SectionKind.Timers:
                TimersPage.Refresh();
                CurrentPage = TimersPage;
                break;
            case SectionKind.Settings:
                SettingsPage.Refresh();
                CurrentPage = SettingsPage;
                break;
            default:
                LibraryPage.Show(kind, list);
                CurrentPage = LibraryPage;
                break;
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerService.CurrentStation))
        {
            RaiseFavorite();
            if (Player.CurrentStation != null)
            {
                Player.CurrentStation.PropertyChanged -= OnCurrentStationChanged;
                Player.CurrentStation.PropertyChanged += OnCurrentStationChanged;
            }
        }
    }

    private void OnCurrentStationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, Player.CurrentStation) && sender is Station old)
        {
            old.PropertyChanged -= OnCurrentStationChanged;
            return;
        }
        if (e.PropertyName == nameof(Station.IsFavorite)) RaiseFavorite();
    }

    private void RaiseFavorite()
    {
        OnPropertyChanged(nameof(IsCurrentFavorite));
        OnPropertyChanged(nameof(IsCurrentInLibrary));
        OnPropertyChanged(nameof(FavoriteTip));
    }

    private void ToggleFavoriteCurrent()
    {
        var station = Player.CurrentStation;
        if (station == null || station.IsLocal) return;
        if (!Library.IsInLibrary(station))
        {
            var saved = Library.AddOrGet(station);
            saved.IsFavorite = true;
            Player.ReplaceCurrentStation(saved);
            DiscoverPage.RefreshLibraryMarks();
        }
        else
        {
            station.IsFavorite = !station.IsFavorite;
        }
        RaiseFavorite();
    }

    private async Task ToggleRecordAsync()
    {
        if (Recorder.IsRecording)
        {
            Recorder.Stop();
            return;
        }
        var station = Player.CurrentStation;
        if (station == null || station.IsLocal) return;
        await Recorder.StartAsync(station);
    }

    // ------------------------------------------------------------------ lists

    private void NewList()
    {
        var name = Dialogs.Prompt("New list", "Name your list (for example \"Morning\", \"Jazz\" or \"News\"):", "My stations");
        if (string.IsNullOrWhiteSpace(name)) return;
        SelectedList = Library.CreateList(name);
    }

    private void RenameList(StationList list)
    {
        var name = Dialogs.Prompt("Rename list", "New name:", list.Name);
        if (!string.IsNullOrWhiteSpace(name)) Library.RenameList(list, name);
    }

    private void DeleteList(StationList list)
    {
        if (!Dialogs.Confirm($"Delete the list \"{list.Name}\"?\n\nThe stations stay in your library.", "Delete list")) return;
        bool wasSelected = SelectedList == list;
        Library.DeleteList(list);
        if (wasSelected) Navigate(SectionKind.AllStations);
    }

    // ------------------------------------------------------------------ counts

    private void ScheduleCounts()
    {
        if (_countsPending) return;
        _countsPending = true;
        System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            _countsPending = false;
            UpdateCounts();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void UpdateCounts()
    {
        int fav = 0, recent = 0, most = 0;
        foreach (var s in Library.Stations)
        {
            if (s.IsFavorite) fav++;
            if (s.LastPlayed != null) recent++;
            if (s.PlayCount > 0) most++;
        }
        foreach (var item in NavItems)
        {
            item.Count = item.Kind switch
            {
                SectionKind.AllStations => Library.Stations.Count,
                SectionKind.Favorites => fav,
                SectionKind.Recent => recent,
                SectionKind.MostPlayed => most,
                SectionKind.History => Library.History.Count,
                SectionKind.Liked => _app.Liked.Songs.Count,
                SectionKind.Weather => _app.Weather.Visible.Count,
                SectionKind.Local => _app.Local.Items.Count,
                SectionKind.Music => _app.Music.Tracks.Count,
                _ => null,
            };
        }
    }
}
