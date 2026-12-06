using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using InternetRadio.Infrastructure;
using InternetRadio.Services;

namespace InternetRadio.ViewModels;

/// <summary>
/// The "Local stations" page: the stations broadcasting near the user, found by themselves in the directory.
/// The area is the same one Local weather uses, edited with the same card (<see cref="Area"/>).
/// </summary>
public sealed class LocalStationsPageViewModel : ObservableObject
{
    private readonly LocalStationsService _local;
    private readonly PlayerService _player;
    private readonly LibraryService _library;
    private LocalStation? _selected;
    private string _search = "";

    public LocalStationsPageViewModel(App app, WeatherPageViewModel area)
    {
        _local = app.Local;
        _player = app.Player;
        _library = app.Library;
        Area = area;

        RefreshCommand = AsyncRelayCommand.From(() => _local.RefreshAsync(), () => !_local.IsSearching && _local.HasArea);
        PlayCommand = new RelayCommand(p => Play(p as LocalStation ?? Selected));
        PlayAllCommand = RelayCommand.From(() => Play(Items.FirstOrDefault()), () => Items.Count > 0);
        AddCommand = new RelayCommand(p => Add(p as LocalStation ?? Selected));
        AddAllCommand = RelayCommand.From(AddAll, () => Items.Any(i => !i.InLibrary));
        FavoriteCommand = new RelayCommand(p => Favorite(p as LocalStation ?? Selected));
        CopyUrlCommand = new RelayCommand(p =>
        {
            if ((p as LocalStation ?? Selected) is { } s) try { Clipboard.SetText(s.Station.StreamUrl); } catch { }
        });
        OpenHomepageCommand = new RelayCommand(p => Shell.Open((p as LocalStation ?? Selected)?.Station.Homepage));

        _local.Changed += (_, _) => Sync();
        _local.PropertyChanged += OnLocalPropertyChanged;
        Sync();
    }

    /// <summary>The area card's view model (shared with Local weather).</summary>
    public WeatherPageViewModel Area { get; }

    public ObservableCollection<LocalStation> Items { get; } = new();

    public ICommand RefreshCommand { get; }
    public ICommand PlayCommand { get; }
    public ICommand PlayAllCommand { get; }
    public ICommand AddCommand { get; }
    public ICommand AddAllCommand { get; }
    public ICommand FavoriteCommand { get; }
    public ICommand CopyUrlCommand { get; }
    public ICommand OpenHomepageCommand { get; }

    public LocalStation? Selected { get => _selected; set => Set(ref _selected, value); }

    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) Sync(); }
    }

    public string Status => _local.Status;
    public string ScopeText => _local.ScopeText;
    public bool HasScopeText => !string.IsNullOrEmpty(_local.ScopeText) && _local.Items.Count > 0;
    public bool IsSearching => _local.IsSearching;

    public bool IsEmpty => Items.Count == 0 && !_local.IsSearching;
    public bool CanSearch => _local.HasArea;

    public string EmptyTitle => !_local.HasArea ? "Where are you?"
        : _local.Items.Count > 0 ? "No stations match"
        : _local.HasSearched ? "No stations found near you" : "Find the stations near you";

    public string EmptyText => !_local.HasArea
        ? "Choose your country and state, or click \"Use my location\", and the stations that broadcast near you fill this list by themselves. It's the same area Local weather uses."
        : _local.Items.Count > 0 ? "Try a different search."
        : _local.HasSearched ? "The directory doesn't list any stations for your area. Try a bigger distance, or check your state or town."
        : "Search the directory for the stations that broadcast near you.";

    /// <summary>Called when the page is opened.</summary>
    public void OnShown()
    {
        _ = _local.EnsureFreshAsync();
        if (!_local.HasArea) Area.OpenAreaEditor();
    }

    // ------------------------------------------------------------------ actions

    private void Play(LocalStation? item)
    {
        if (item == null) return;
        _player.Play(item.Station, Items.Select(i => i.Station).ToList());
    }

    private void Add(LocalStation? item)
    {
        if (item == null || item.InLibrary) return;
        _library.AddStations(new[] { item.Source });
    }

    private void AddAll()
    {
        var missing = Items.Where(i => !i.InLibrary).Select(i => i.Source).ToList();
        if (missing.Count > 0) _library.AddStations(missing);
    }

    private void Favorite(LocalStation? item)
    {
        if (item == null) return;
        var saved = _library.AddOrGet(item.Source);
        saved.IsFavorite = true;
    }

    // ------------------------------------------------------------------ sync with the service

    private void OnLocalPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LocalStationsService.IsSearching)) return;
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsEmpty));
        CommandManager.InvalidateRequerySuggested();
    }

    private void Sync()
    {
        var text = _search.Trim();
        var visible = _local.Items.Where(i => text.Length == 0 ||
                                              i.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                              i.TagsDisplay.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                              i.LocationText.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!Items.SequenceEqual(visible))
        {
            Items.Clear();
            foreach (var i in visible) Items.Add(i);
        }
        foreach (var name in new[]
                 {
                     nameof(Status), nameof(ScopeText), nameof(HasScopeText), nameof(IsEmpty), nameof(EmptyTitle), nameof(EmptyText),
                     nameof(IsSearching), nameof(CanSearch),
                 })
            OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }
}
