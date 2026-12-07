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
    private string _editPostalCode = "";
    private double _editDistance = 100;
    private bool _isLookingUp;
    private string? _locationMessage;
    private bool _showLocationSettings;
    private string? _statesFor;
    private bool _shownOnce;

    public WeatherPageViewModel(App app)
    {
        _weather = app.Weather;
        Alerts = app.Alerts;
        OpenAlertSettingsCommand = RelayCommand.From(app.ShowSettingsPage);
        Alerts.Changed += (_, _) => OnPropertyChanged(nameof(PrivacyNote));
        _player = app.Player;
        _library = app.Library;

        RefreshCommand = AsyncRelayCommand.From(() => _weather.RefreshAsync(), () => !_weather.IsSearching);
        UseLocationCommand = AsyncRelayCommand.From(UseLocationAsync, () => !_weather.IsLocating);
        EditAreaCommand = RelayCommand.From(OpenEditor);
        SaveAreaCommand = AsyncRelayCommand.From(SaveAreaAsync, () => !_isLookingUp);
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
    // How far to look, in the units the user reads: 20 to 150 miles, or 30 to 240 km
    private const double KmPerMile = 1.609344;
    public static double DistanceMin => WeatherService.UsesMiles ? 20 : 30;
    public static double DistanceMax => WeatherService.UsesMiles ? 150 : 240;
    public static double DistanceStep => WeatherService.UsesMiles ? 5 : 10;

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
            OnPropertyChanged(nameof(ShowPostalCode));
            OnPropertyChanged(nameof(PostalCodeLabel));
            OnPropertyChanged(nameof(PostalCodeTip));
            _ = LoadStatesAsync(value.Code);
        }
    }

    public string EditState { get => _editState; set => Set(ref _editState, value ?? ""); }
    public string EditTown { get => _editTown; set => Set(ref _editTown, value ?? ""); }

    /// <summary>A ZIP or postal code, which sets the position, state and town in one go.</summary>
    public string EditPostalCode
    {
        get => _editPostalCode;
        set
        {
            if (!Set(ref _editPostalCode, value ?? "")) return;
            OnPropertyChanged(nameof(CanEditState));
        }
    }

    /// <summary>The state comes from the ZIP code when there is one.</summary>
    public bool CanEditState => !(ShowPostalCode && _editPostalCode.Trim().Length > 0);

    public bool ShowPostalCode => WeatherService.HasPostalCodes(EditCountry?.Code);
    public string PostalCodeLabel => EditCountry?.Code == "US" ? "ZIP code (optional)" : "Postal code (optional)";
    public string PostalCodeTip =>
        $"Your {WeatherService.PostalLabel(EditCountry?.Code)} sets your state, town and where the distance is measured from";

    /// <summary>How far to look, in miles or km (the slider's value).</summary>
    public double EditDistance
    {
        get => _editDistance;
        set
        {
            if (!Set(ref _editDistance, Math.Clamp(Math.Round(value / DistanceStep) * DistanceStep, DistanceMin, DistanceMax))) return;
            OnPropertyChanged(nameof(EditDistanceText));
        }
    }

    public string EditDistanceText => $"How far to look: {_editDistance:0} {(WeatherService.UsesMiles ? "miles" : "km")}";

    public string? LocationMessage
    {
        get => _locationMessage;
        private set { if (Set(ref _locationMessage, value)) OnPropertyChanged(nameof(HasLocationMessage)); }
    }

    public bool HasLocationMessage => !string.IsNullOrEmpty(_locationMessage);
    public bool ShowLocationSettings { get => _showLocationSettings; private set => Set(ref _showLocationSettings, value); }

    /// <summary>The weather alerts for the area, when they're turned on.</summary>
    public WeatherAlertService Alerts { get; }

    public ICommand OpenAlertSettingsCommand { get; }

    public string PrivacyNote => Alerts.IsEnabled
        ? "Your location is rounded to about 10 km and kept on this PC. It's used to search the Radio Browser station directory, " +
          "and, with weather alerts on, sent to the US National Weather Service every 5 minutes to check for alerts. " +
          "A ZIP or postal code is looked up once with Zippopotam.us to find where it is."
        : "Your location is rounded to about 10 km, kept on this PC, and only used to search the Radio Browser station directory. " +
          "A ZIP or postal code is looked up once with Zippopotam.us to find where it is.";

    /// <summary>Called when the page is opened.</summary>
    public void OnShown()
    {
        // The alerts are on the page: the radio's WX light stops blinking
        Alerts.MarkSeen();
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
        EditPostalCode = _weather.HasCoordinates ? a.PostalCode ?? "" : "";
        EditDistance = WeatherService.UsesMiles ? _weather.RadiusKm / KmPerMile : _weather.RadiusKm;
        ShowAreaEditor = true;
    }

    private async Task SaveAreaAsync()
    {
        var country = EditCountry?.Code;
        var a = _weather.Area;
        int radius = (int)Math.Round(WeatherService.UsesMiles ? EditDistance * KmPerMile : EditDistance);
        bool sameCountry = string.Equals(country, _weather.CountryCode, StringComparison.OrdinalIgnoreCase);
        string zip = ShowPostalCode ? EditPostalCode.Trim() : "";

        if (zip.Length > 0)
        {
            // The town the user typed, unless it's just the one the last ZIP code gave
            string? town = string.Equals(EditTown.Trim(), a.Town ?? "", StringComparison.OrdinalIgnoreCase) && a.PostalCode != null
                ? null : EditTown;
            if (sameCountry && _weather.HasCoordinates && string.Equals(zip, a.PostalCode, StringComparison.OrdinalIgnoreCase))
            {
                // Same ZIP code: only the town or distance changed
                _weather.SetArea(country, a.State, EditTown, radius, keepCoordinates: true);
            }
            else
            {
                _isLookingUp = true;
                LocationMessage = $"Looking up {WeatherService.PostalLabel(country)} {zip}…";
                ShowLocationSettings = false;
                try
                {
                    var (place, problem) = await _weather.LookUpPostalCodeAsync(country ?? _weather.CountryCode, zip);
                    if (place == null)
                    {
                        LocationMessage = problem;
                        return;
                    }
                    _weather.SetPostalArea(country ?? _weather.CountryCode, place, town, radius);
                    LocationMessage = null;
                }
                finally
                {
                    _isLookingUp = false;
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }
        else
        {
            var state = Regions.Normalize(country, EditState) ?? EditState;
            bool sameState = string.Equals(state?.Trim() ?? "", a.State ?? "", StringComparison.OrdinalIgnoreCase);
            // Coordinates from "Use my location" stay valid unless the user picked a different place; ones from a ZIP
            // code go with it when it's cleared.
            bool keep = sameCountry && sameState && a.PostalCode == null;
            _weather.SetArea(country, state, EditTown, radius, keepCoordinates: keep);
        }
        LocationMessage = null;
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
