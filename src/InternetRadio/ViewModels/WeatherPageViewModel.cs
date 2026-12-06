using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;

namespace InternetRadio.ViewModels;

/// <summary>The "Local weather" page: weather stations near the user, and where the user is.</summary>
public sealed class WeatherPageViewModel : ObservableObject
{
    private readonly WeatherService _weather;
    private readonly PlayerService _player;
    private readonly LibraryService _library;
    private WeatherStation? _selected;
    private bool _showAreaEditor;
    private Regions.CountryOption? _editCountry;
    private string _editState = "";
    private string _editTown = "";
    private FilterOption? _editRadius;
    private string? _locationMessage;
    private bool _showLocationSettings;
    private string? _statesFor;
    private bool _shownOnce;

    public WeatherPageViewModel(App app)
    {
        _weather = app.Weather;
        _player = app.Player;
        _library = app.Library;

        int[] radii = WeatherService.UsesMiles ? new[] { 25, 50, 100, 150, 250 } : new[] { 50, 100, 150, 250, 400 };
        RadiusOptions = radii.Select(r =>
        {
            int km = WeatherService.UsesMiles ? (int)Math.Round(r * 1.609344) : r;
            return new FilterOption($"Within {r} {(WeatherService.UsesMiles ? "miles" : "km")}", km.ToString());
        }).ToList();

        RefreshCommand = AsyncRelayCommand.From(() => _weather.RefreshAsync(), () => !_weather.IsSearching);
        UseLocationCommand = AsyncRelayCommand.From(UseLocationAsync, () => !_weather.IsLocating);
        EditAreaCommand = RelayCommand.From(OpenEditor);
        SaveAreaCommand = RelayCommand.From(SaveArea);
        CancelEditCommand = RelayCommand.From(() => ShowAreaEditor = false);
        ForgetLocationCommand = RelayCommand.From(() => _weather.ForgetCoordinates(), () => _weather.HasCoordinates);
        OpenLocationSettingsCommand = RelayCommand.From(Shell.OpenLocationSettings);
        SetScopeCommand = new RelayCommand(p => _weather.SetScope(p?.ToString() ?? "local"));
        PlayCommand = new RelayCommand(p => Play(p as WeatherStation ?? Selected));
        PlayAllCommand = RelayCommand.From(() => Play(Items.FirstOrDefault()), () => Items.Count > 0);
        AddCommand = new RelayCommand(p => Add(p as WeatherStation ?? Selected));
        FavoriteCommand = new RelayCommand(p => Favorite(p as WeatherStation ?? Selected));
        CopyUrlCommand = new RelayCommand(p =>
        {
            if ((p as WeatherStation ?? Selected) is { } w) try { Clipboard.SetText(w.Station.StreamUrl); } catch { }
        });
        OpenHomepageCommand = new RelayCommand(p => Shell.Open((p as WeatherStation ?? Selected)?.Station.Homepage));

        _weather.Changed += (_, _) => Sync();
        _weather.PropertyChanged += OnWeatherPropertyChanged;
        Sync();
    }

    public ObservableCollection<WeatherStation> Items { get; } = new();
    public IReadOnlyList<Regions.CountryOption> Countries => Regions.Countries;
    public ObservableCollection<string> StateSuggestions { get; } = new();
    public IReadOnlyList<FilterOption> RadiusOptions { get; }

    public ICommand RefreshCommand { get; }
    public ICommand UseLocationCommand { get; }
    public ICommand EditAreaCommand { get; }
    public ICommand SaveAreaCommand { get; }
    public ICommand CancelEditCommand { get; }
    public ICommand ForgetLocationCommand { get; }
    public ICommand OpenLocationSettingsCommand { get; }
    public ICommand SetScopeCommand { get; }
    public ICommand PlayCommand { get; }
    public ICommand PlayAllCommand { get; }
    public ICommand AddCommand { get; }
    public ICommand FavoriteCommand { get; }
    public ICommand CopyUrlCommand { get; }
    public ICommand OpenHomepageCommand { get; }

    public WeatherStation? Selected { get => _selected; set => Set(ref _selected, value); }

    public string Status => _weather.Status;
    public string AreaText => _weather.AreaText;
    public bool IsSearching => _weather.IsSearching;
    public bool IsLocating => _weather.IsLocating;
    public bool HasCoordinates => _weather.HasCoordinates;

    public string LocalChipText => $"Near me ({_weather.LocalCount:N0})";
    public string CountryChipText => $"All of {_weather.CountryName} ({_weather.CountryCount:N0})";
    public string AllChipText => $"Everywhere ({_weather.AllCount:N0})";
    public bool IsLocalScope
    {
        get => _weather.Area.Scope == "local";
        set { if (value) _weather.SetScope("local"); }
    }

    public bool IsCountryScope
    {
        get => _weather.Area.Scope == "country";
        set { if (value) _weather.SetScope("country"); }
    }

    public bool IsAllScope
    {
        get => _weather.Area.Scope == "all";
        set { if (value) _weather.SetScope("all"); }
    }

    public bool IsFallback => _weather.IsFallback;
    public string FallbackText => $"No weather stations were found near you, so these are all the ones in {_weather.CountryName}. " +
                                  (_weather.HasLocalArea ? "Try a bigger distance, or check your area." : "Set your area to narrow them down.");

    public bool IsEmpty => Items.Count == 0 && !_weather.IsSearching;
    public string EmptyTitle => _weather.HasSearched ? "No weather stations here yet" : "Find your local weather stations";
    public string EmptyText => !_weather.HasSearched
        ? "Search the directory for NOAA Weather Radio and other weather services, plus stations that carry local weather."
        : _weather.Area.Scope == "all"
            ? "The directory didn't return any weather stations. Check your internet connection and search again."
            : $"The directory doesn't list any weather stations for {_weather.CountryName}. Try \"Everywhere\" to see the ones it has.";

    public bool ShowAreaEditor
    {
        get => _showAreaEditor;
        set { if (Set(ref _showAreaEditor, value)) OnPropertyChanged(nameof(EditButtonText)); }
    }

    public string EditButtonText => _showAreaEditor ? "Close" : "Change area";

    public Regions.CountryOption? EditCountry
    {
        get => _editCountry;
        set
        {
            if (!Set(ref _editCountry, value) || value == null) return;
            _ = LoadStatesAsync(value.Code);
        }
    }

    public string EditState { get => _editState; set => Set(ref _editState, value ?? ""); }
    public string EditTown { get => _editTown; set => Set(ref _editTown, value ?? ""); }
    public FilterOption? EditRadius { get => _editRadius; set => Set(ref _editRadius, value); }

    public string? LocationMessage
    {
        get => _locationMessage;
        private set { if (Set(ref _locationMessage, value)) OnPropertyChanged(nameof(HasLocationMessage)); }
    }

    public bool HasLocationMessage => !string.IsNullOrEmpty(_locationMessage);
    public bool ShowLocationSettings { get => _showLocationSettings; private set => Set(ref _showLocationSettings, value); }

    public string PrivacyNote =>
        "Your location is rounded to about 10 km, kept on this PC, and only used to search the Radio Browser station directory.";

    /// <summary>Called when the page is opened.</summary>
    public void OnShown()
    {
        _ = _weather.EnsureFreshAsync();
        if (!_shownOnce && !_weather.HasLocalArea) OpenEditor();
        _shownOnce = true;
    }

    /// <summary>Opens the area editor if it isn't open (for a page that needs the area set).</summary>
    public void OpenAreaEditor()
    {
        if (!ShowAreaEditor) OpenEditor();
    }

    // ------------------------------------------------------------------ actions

    private void Play(WeatherStation? item)
    {
        if (item == null) return;
        var queue = Items.Select(w => w.Station).ToList();
        _player.Play(item.Station, queue);
    }

    private void Add(WeatherStation? item)
    {
        if (item == null || item.InLibrary) return;
        _library.AddStations(new[] { item.Source });
    }

    private void Favorite(WeatherStation? item)
    {
        if (item == null) return;
        var saved = _library.AddOrGet(item.Source);
        saved.IsFavorite = true;
    }

    private async Task UseLocationAsync()
    {
        LocationMessage = "Asking Windows for your location…";
        ShowLocationSettings = false;
        var problem = await _weather.UseDeviceLocationAsync();
        if (problem != null)
        {
            LocationMessage = problem;
            ShowLocationSettings = true;
            return;
        }
        LocationMessage = null;
        ShowAreaEditor = false;
    }

    private void OpenEditor()
    {
        if (ShowAreaEditor)
        {
            ShowAreaEditor = false;
            return;
        }
        var a = _weather.Area;
        EditCountry = Countries.FirstOrDefault(c => c.Code.Equals(_weather.CountryCode, StringComparison.OrdinalIgnoreCase));
        EditState = a.State ?? "";
        EditTown = a.Town ?? "";
        EditRadius = RadiusOptions.OrderBy(o => Math.Abs(int.Parse(o.Value!) - a.RadiusKm)).First();
        ShowAreaEditor = true;
    }

    private void SaveArea()
    {
        var country = EditCountry?.Code;
        var state = Regions.Normalize(country, EditState) ?? EditState;
        int radius = int.TryParse(EditRadius?.Value, out var km) ? km : 160;
        bool sameCountry = string.Equals(country, _weather.CountryCode, StringComparison.OrdinalIgnoreCase);
        bool sameState = string.Equals(state?.Trim() ?? "", _weather.Area.State ?? "", StringComparison.OrdinalIgnoreCase);
        // Coordinates from "Use my location" stay valid unless the user picked a different place.
        _weather.SetArea(country, state, EditTown, radius, keepCoordinates: sameCountry && sameState);
        ShowAreaEditor = false;
        _ = _weather.EnsureFreshAsync();
    }

    private async Task LoadStatesAsync(string countryCode)
    {
        if (_statesFor == countryCode) return;
        _statesFor = countryCode;
        StateSuggestions.Clear();
        var known = Regions.For(countryCode);
        if (known.Count > 0)
        {
            foreach (var s in known) StateSuggestions.Add(s.Name);
            return;
        }
        try
        {
            var states = await App.Instance.Directory.GetStatesAsync(countryCode);
            if (_statesFor != countryCode) return;
            foreach (var s in states) StateSuggestions.Add(s);
        }
        catch (Exception ex)
        {
            Log.Error("Loading states failed", ex);
        }
    }

    // ------------------------------------------------------------------ sync with the service

    private void OnWeatherPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(WeatherService.IsSearching):
                OnPropertyChanged(nameof(IsSearching));
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(IsEmpty));
                CommandManager.InvalidateRequerySuggested();
                break;
            case nameof(WeatherService.IsLocating):
                OnPropertyChanged(nameof(IsLocating));
                CommandManager.InvalidateRequerySuggested();
                break;
        }
    }

    private void Sync()
    {
        var visible = _weather.Visible;
        if (!Items.SequenceEqual(visible))
        {
            Items.Clear();
            foreach (var w in visible) Items.Add(w);
        }
        foreach (var name in new[]
                 {
                     nameof(Status), nameof(AreaText), nameof(HasCoordinates), nameof(LocalChipText), nameof(CountryChipText),
                     nameof(AllChipText), nameof(IsLocalScope), nameof(IsCountryScope), nameof(IsAllScope), nameof(IsFallback),
                     nameof(FallbackText), nameof(IsEmpty), nameof(EmptyTitle), nameof(EmptyText), nameof(IsSearching),
                 })
            OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }
}
