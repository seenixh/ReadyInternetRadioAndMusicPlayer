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

    /// <summary>The pages this item shows as tabs, or null for a page of its own.</summary>
    public TabGroup? Group { get; init; }

    /// <summary>Whether this item is where a page lives (itself, or one of its tabs).</summary>
    public bool Shows(SectionKind kind) => Group?.Find(kind) != null || (Group == null && Kind == kind);

    public int? Count
    {
        get => _count;
        set { if (Set(ref _count, value)) OnPropertyChanged(nameof(CountText)); }
    }

    public string CountText => _count is > 0 ? _count.Value.ToString("N0") : "";

    public override string ToString() => Title;
}

/// <summary>A page shown as a tab of a sidebar item (Stations, History).</summary>
public sealed class PageTab : ObservableObject
{
    private int? _count;

    public PageTab(SectionKind kind, string title)
    {
        Kind = kind;
        Title = title;
    }

    public SectionKind Kind { get; }
    public string Title { get; }

    public int? Count
    {
        get => _count;
        set { if (Set(ref _count, value)) OnPropertyChanged(nameof(CountText)); }
    }

    public string CountText => _count is > 0 ? _count.Value.ToString("N0") : "";

    public override string ToString() => Title;
}

/// <summary>
/// Pages shown as tabs under one sidebar item. The tabs can be dragged into another order, which is kept, and the
/// first one is the page the sidebar item opens.
/// </summary>
public sealed class TabGroup : ObservableObject
{
    private PageTab? _selectedTab;

    public TabGroup(string key, params PageTab[] tabs)
    {
        Key = key;
        Tabs = new ObservableCollection<PageTab>(tabs);
    }

    /// <summary>The name its order is kept under in the settings.</summary>
    public string Key { get; }

    public ObservableCollection<PageTab> Tabs { get; }

    public PageTab? SelectedTab
    {
        get => _selectedTab;
        // The tab strip clears its selection for a moment when it's rebuilt; the page stays the same
        set { if (value != null) Set(ref _selectedTab, value); }
    }

    public PageTab? Find(SectionKind kind) => Tabs.FirstOrDefault(t => t.Kind == kind);

    /// <summary>The tabs' order, by page name, for the settings.</summary>
    public List<string> Order => Tabs.Select(t => t.Kind.ToString()).ToList();

    /// <summary>Puts the tabs in a saved order; a tab it doesn't name keeps its place after the ones it does.</summary>
    public void ApplyOrder(List<string>? order)
    {
        if (order == null || order.Count == 0) return;
        var sorted = Tabs.OrderBy(t => order.IndexOf(t.Kind.ToString()) is var i and >= 0 ? i : int.MaxValue).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int from = Tabs.IndexOf(sorted[i]);
            if (from != i) Tabs.Move(from, i);
        }
    }
}

public sealed class MainViewModel : ObservableObject
{
    private readonly App _app;
    private NavItem? _selectedNav;
    private StationList? _selectedList;
    private object? _currentPage;
    private bool _countsPending;
    private TabGroup? _currentTabs;
    private PageTab? _pendingTab;
    private bool _switchingTab;

    public MainViewModel(App app)
    {
        _app = app;
        Player = app.Player;
        Library = app.Library;
        Recorder = app.Recorder;
        SleepTimer = app.SleepTimer;

        // Pages that share a sidebar item, as tabs (in the order the user dragged them into)
        StationsTabs = new TabGroup("stations",
            new PageTab(SectionKind.AllStations, "All stations"),
            new PageTab(SectionKind.Local, "Local stations"));
        HistoryTabs = new TabGroup("history",
            new PageTab(SectionKind.History, "Song history"),
            new PageTab(SectionKind.Recent, "Recently played"),
            new PageTab(SectionKind.MostPlayed, "Most played"));
        foreach (var group in new[] { StationsTabs, HistoryTabs })
        {
            group.ApplyOrder(app.Settings.Current.TabOrder.TryGetValue(group.Key, out var order) ? order : null);
            group.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(TabGroup.SelectedTab)) OnTabPicked((TabGroup)s!);
            };
        }

        NavItems = new ObservableCollection<NavItem>
        {
            new(SectionKind.Discover, "Discover", "\uE774"),
            new(SectionKind.AllStations, "Stations", "\uE8F1") { Group = StationsTabs },
            new(SectionKind.Weather, "Local weather", "\uE753"),
            new(SectionKind.Map, "World map", "\uE909"),
            new(SectionKind.Music, "My music", "\uEC4F"),
            new(SectionKind.Favorites, "Favorites", "\uE734"),
            new(SectionKind.Liked, "Liked songs", "\uEB51"),
            new(SectionKind.History, "History", "\uE823") { Group = HistoryTabs },
            new(SectionKind.Recordings, "Recordings", "\uE7C8"),
            new(SectionKind.Timers, "Sleep & alarm", "\uE708"),
            new(SectionKind.Settings, "Settings", "\uE713"),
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
        ToggleWidgetModeCommand = RelayCommand.From(() => _app.SetWidgetMode(!_app.IsWidgetMode));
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
        Library.PlaysChanged += (_, _) => ScheduleCounts();
        Player.StationChanged += (_, _) => ScheduleCounts();
        Player.PropertyChanged += OnPlayerChanged;
        app.Weather.Changed += (_, _) => ScheduleCounts();
        app.Local.Changed += (_, _) => ScheduleCounts();
        app.Music.Changed += (_, _) => ScheduleCounts();
        app.Liked.Changed += (_, _) => ScheduleCounts();
        UpdateCounts();

        // Open on the first of the Stations tabs (the user may have put Local stations first)
        Navigate(Library.Stations.Count == 0 ? SectionKind.Discover : StationsTabs.Tabs[0].Kind);
    }

    public PlayerService Player { get; }
    public AlbumArtService Art => _app.AlbumArt;
    public LikedSongsService Liked => _app.Liked;
    public SongRatingsService Ratings => _app.Ratings;
    public LibraryService Library { get; }
    public StreamRecorder Recorder { get; }
    public SleepTimerService SleepTimer { get; }
    public ObservableCollection<NavItem> NavItems { get; }

    /// <summary>All stations and Local stations, as tabs of "Stations".</summary>
    public TabGroup StationsTabs { get; }

    /// <summary>Song history, Recently played and Most played, as tabs of "History".</summary>
    public TabGroup HistoryTabs { get; }

    /// <summary>The tabs of the page that's open, or null when it has none.</summary>
    public TabGroup? CurrentTabs
    {
        get => _currentTabs;
        private set
        {
            if (!Set(ref _currentTabs, value)) return;
            OnPropertyChanged(nameof(IsTabbed));
            OnPropertyChanged(nameof(ShowStationsTabs));
            OnPropertyChanged(nameof(ShowHistoryTabs));
        }
    }

    public bool IsTabbed => _currentTabs != null;
    public bool ShowStationsTabs => ReferenceEquals(_currentTabs, StationsTabs);
    public bool ShowHistoryTabs => ReferenceEquals(_currentTabs, HistoryTabs);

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

    /// <summary>Turns widget mode on or off (see <see cref="App.IsWidgetMode"/>).</summary>
    public ICommand ToggleWidgetModeCommand { get; }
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
    public bool IsWidgetMode => _app.IsWidgetMode;

    public void RaiseWidgetVisibility()
    {
        OnPropertyChanged(nameof(IsWidgetVisible));
        OnPropertyChanged(nameof(IsWidgetMode));
    }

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
            ShowNav(value);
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
            CurrentTabs = null;
            ShowSection(SectionKind.List, value);
        }
    }

    public object? CurrentPage { get => _currentPage; private set => Set(ref _currentPage, value); }

    /// <summary>Opens a page: its sidebar item, and its tab when it's one of several.</summary>
    public void Navigate(SectionKind kind)
    {
        var nav = NavItems.First(n => n.Shows(kind));
        _pendingTab = nav.Group?.Find(kind);
        if (ReferenceEquals(SelectedNav, nav)) ShowNav(nav);
        else SelectedNav = nav;
        _pendingTab = null;
    }

    /// <summary>Shows a sidebar item's page; for one with tabs, its first tab (or the one asked for).</summary>
    private void ShowNav(NavItem nav)
    {
        if (nav.Group is not { } group)
        {
            CurrentTabs = null;
            ShowSection(nav.Kind, null);
            return;
        }
        var tab = _pendingTab ?? group.Tabs[0];
        _switchingTab = true;
        group.SelectedTab = tab;
        _switchingTab = false;
        CurrentTabs = group;
        ShowSection(tab.Kind, null);
    }

    /// <summary>A tab was clicked.</summary>
    private void OnTabPicked(TabGroup group)
    {
        if (_switchingTab || !ReferenceEquals(group, CurrentTabs) || group.SelectedTab is not { } tab) return;
        ShowSection(tab.Kind, null);
    }

    /// <summary>Moves a tab one place left (-1) or right (+1), and keeps the new order.</summary>
    public void MoveTab(PageTab tab, int by)
    {
        var group = new[] { StationsTabs, HistoryTabs }.FirstOrDefault(g => g.Tabs.Contains(tab));
        if (group == null) return;
        int from = group.Tabs.IndexOf(tab), to = from + by;
        if (to < 0 || to >= group.Tabs.Count) return;
        group.Tabs.Move(from, to);
        SaveTabOrder(group);
    }

    /// <summary>Keeps the tabs' order (after they were dragged or moved).</summary>
    public void SaveTabOrder(TabGroup group)
    {
        _app.Settings.Current.TabOrder[group.Key] = group.Order;
        _app.Settings.Save();
    }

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
        if (e.PropertyName is nameof(Station.IsFavorite) or nameof(Station.InLibrary)) RaiseFavorite();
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
        // Stations played that aren't in the library show there too
        foreach (var s in Library.Played)
        {
            if (s.LastPlayed != null) recent++;
            if (s.PlayCount > 0) most++;
        }
        int? CountOf(SectionKind kind) => kind switch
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
        // A sidebar item with tabs has no count of its own: each tab shows its own
        foreach (var item in NavItems) item.Count = item.Group == null ? CountOf(item.Kind) : null;
        foreach (var group in new[] { StationsTabs, HistoryTabs })
            foreach (var tab in group.Tabs) tab.Count = CountOf(tab.Kind);
    }
}
