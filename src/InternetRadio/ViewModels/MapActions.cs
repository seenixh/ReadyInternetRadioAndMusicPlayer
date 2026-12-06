using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using InternetRadio.Controls;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;

namespace InternetRadio.ViewModels;

/// <summary>What clicking or right-clicking a station's dot does, on the World map page and on the radio's map.</summary>
public static class MapActions
{
    /// <summary>How many nearby stations Next and Previous step through after playing one from the map.</summary>
    private const int Neighbors = 40;

    /// <summary>Connects a map to the app: the playing station, song titles, click to play and the right-click menu.</summary>
    public static void Attach(WorldMap map, Func<IReadOnlyList<MapStation>?> stations)
    {
        var app = App.Instance;
        map.SongLookup = app.SongProbe.GetAsync;
        map.SongPeek = app.SongProbe.Peek;
        map.StationClicked += (_, station) => PlayOrStop(station, stations());
        map.StationMenuRequested += (_, station) => ShowMenu(station, map, stations());
        void Update() => map.Playing = app.Player.IsActive ? app.Player.CurrentStation : null;
        System.ComponentModel.PropertyChangedEventHandler onPlayer = (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.State) or nameof(PlayerService.CurrentStation)) Update();
        };
        // Only while the map is on screen, so a closed page or radio isn't kept alive by the player
        map.Loaded += (_, _) =>
        {
            app.Player.PropertyChanged -= onPlayer;
            app.Player.PropertyChanged += onPlayer;
            Update();
        };
        map.Unloaded += (_, _) => app.Player.PropertyChanged -= onPlayer;
    }

    public static bool IsPlaying(MapStation station)
    {
        var player = App.Instance.Player;
        return player.IsActive && StationSongProbe.IsCurrent(station, player.CurrentStation);
    }

    /// <summary>Plays the station, or stops it when it's the one playing.</summary>
    public static void PlayOrStop(MapStation station, IReadOnlyList<MapStation>? around)
    {
        var player = App.Instance.Player;
        if (IsPlaying(station))
        {
            player.Stop();
            return;
        }
        Play(station, around);
    }

    /// <summary>Plays the station. Next and Previous then step through the stations nearest to it.</summary>
    public static void Play(MapStation station, IReadOnlyList<MapStation>? around)
    {
        var target = station.ToStation();
        var queue = new List<Station> { target };
        if (around is { Count: > 1 })
        {
            var p = station.Position;
            queue.AddRange(around.Where(s => !ReferenceEquals(s, station))
                .OrderBy(s => (s.Position - p).LengthSquared)
                .Take(Neighbors - 1)
                .Select(s => s.ToStation()));
        }
        App.Instance.Player.Play(target, queue);
    }

    public static void AddToLibrary(MapStation station)
    {
        var library = App.Instance.Library;
        if (station.InLibrary) return;
        library.AddStations(new[] { station.ToStation() });
        station.Saved = library.FindExisting(station.DirectoryId, station.StreamUrl);
        PointPlayerAtLibrary();
    }

    public static void ToggleFavorite(MapStation station)
    {
        if (station.Saved is { } saved)
        {
            saved.IsFavorite = !saved.IsFavorite;
            return;
        }
        saved = App.Instance.Library.AddOrGet(station.ToStation());
        saved.IsFavorite = true;
        station.Saved = saved;
        PointPlayerAtLibrary();
    }

    /// <summary>If the station playing was just saved, play the library's copy so favorites and history stick.</summary>
    private static void PointPlayerAtLibrary()
    {
        var app = App.Instance;
        if (app.Player.CurrentStation is { } current && !app.Library.IsInLibrary(current))
        {
            var saved = app.Library.FindExisting(current.RadioBrowserId, current.StreamUrl);
            if (saved != null) app.Player.ReplaceCurrentStation(saved);
        }
    }

    /// <summary>The right-click menu for a station's dot.</summary>
    public static void ShowMenu(MapStation station, FrameworkElement target, IReadOnlyList<MapStation>? around)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.MousePoint };
        menu.Items.Add(Views.WidgetMenu.Heading(station.Name));
        bool playing = IsPlaying(station);
        var play = Views.WidgetMenu.Command(playing ? "Stop" : "Play", playing ? "\uE71A" : "\uE768", () => PlayOrStop(station, around));
        play.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(play);
        menu.Items.Add(new Separator());
        menu.Items.Add(station.InLibrary
            ? new MenuItem { Header = "In your library", IsCheckable = true, IsChecked = true, IsEnabled = false }
            : Views.WidgetMenu.Command("Add to library", "\uE710", () => AddToLibrary(station)));
        menu.Items.Add(Views.WidgetMenu.Toggle("Favorite", station.Saved?.IsFavorite == true, () => ToggleFavorite(station)));
        if (!string.IsNullOrWhiteSpace(station.Homepage))
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Views.WidgetMenu.Command("Open station website", "\uE774", () => Shell.Open(station.Homepage)));
        }
        menu.IsOpen = true;
    }
}
