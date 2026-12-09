using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetRadio.Models;
using InternetRadio.Services;

namespace InternetRadio.Controls;

/// <summary>
/// A world map with a dot for every station. Drag to pan and scroll (or use the zoom buttons) to zoom. Hover over a
/// dot to see the station and what it's playing; click it to play the station (click again to stop). Stations that
/// share one spot are drawn on top of each other from afar and fan out around the spot as you zoom in.
/// </summary>
/// <remarks>
/// The dots are stamped into a bitmap the size of the view (in device pixels), which keeps tens of thousands of
/// them quick to draw while zooming and panning. The land is vector drawing, moved rather than redrawn while panning.
/// </remarks>
public sealed class WorldMap : FrameworkElement
{
    /// <summary>Most zoomed in: pixels per map unit (about street level).</summary>
    public const double MaxScale = 4096;
    /// <summary>How far framing one place (a search with one result) zooms in: about a region.</summary>
    private const double FrameZoomLimit = 192;
    private const double DetailScale = 7;       // from here on the 1:50m outlines are worth drawing
    private const double AnimationSeconds = 0.32;
    // Stations that share one spot sit on a spiral around it, this far apart in map units (about 5 km at the equator).
    // The spiral is part of the map: it grows as the map does, so zooming magnifies everything alike about the mouse
    // (a dot under it stays under it), a crowd is a blot from afar, and it thins out the closer you zoom in
    private const double SpreadStep = 0.035;
    // Dots grow as you zoom in, from a speck for the whole world to this at the closest zoom
    private const double SmallestDot = 2.6, LargestDot = 8.5;
    private const double GoldenAngle = 2.39996322972865332;
    private static readonly TimeSpan SongDelay = TimeSpan.FromMilliseconds(450);

    public static readonly DependencyProperty StationsProperty = DependencyProperty.Register(
        nameof(Stations), typeof(IReadOnlyList<MapStation>), typeof(WorldMap),
        new PropertyMetadata(null, (d, _) => ((WorldMap)d).OnStationsChanged()));

    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Brush), typeof(WorldMap), new PropertyMetadata(null, (d, _) => ((WorldMap)d).OnThemeChanged()));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(WorldMap), new PropertyMetadata(null, (d, _) => ((WorldMap)d).OnThemeChanged()));

    public static readonly DependencyProperty PlayingProperty = DependencyProperty.Register(
        nameof(Playing), typeof(Station), typeof(WorldMap), new PropertyMetadata(null, (d, _) => ((WorldMap)d).OnPlayingChanged()));

    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(
        nameof(Compact), typeof(bool), typeof(WorldMap), new PropertyMetadata(false, (d, _) => ((WorldMap)d).Invalidate()));

    private readonly VisualCollection _children;
    private readonly DrawingVisual _land = new();
    private readonly DrawingVisual _labels = new();
    private readonly DrawingVisual _dots = new();
    private readonly DrawingVisual _rings = new();
    private readonly DrawingVisual _card = new();
    private readonly TranslateTransform _landShift = new();

    // The view: the map point in the middle, and pixels per map unit
    private Point _center = new(WorldMapData.WorldSize / 2, WorldMapData.WorldSize / 2);
    private double _scale = 1;
    private bool _hasView;

    // Zoom and pan animation
    private Point _startCenter, _targetCenter;
    private double _startScale, _targetScale;
    private double _animStart = -1;
    private Point? _anchorWorld;
    private Point _anchorScreen;

    private bool _dirty, _rendering;
    private double _lastChange;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // What the land layer was last drawn with
    private double _landScale = -1;
    private Rect _landArea = Rect.Empty;
    private bool _landDetailed;
    private Palette? _landPalette;

    private Palette _palette = Palette.For(dark: false, accent: Color.FromRgb(0x00, 0x67, 0xC0));
    private readonly Dictionary<string, FormattedText> _labelText = new();

    // The stations, laid out once per list: what each dot looks like, where it goes when its spot is shared, and the
    // order they're drawn in (directory, then country-only, then yours; the best of a shared spot on top)
    private byte[] _kind = Array.Empty<byte>();
    private float[] _fanX = Array.Empty<float>(), _fanY = Array.Empty<float>();
    private Dictionary<MapStation, int>? _index; // made when a list is framed
    private int[] _order = Array.Empty<int>();
    private int[] _rank = Array.Empty<int>();
    private float[] _sx = Array.Empty<float>(), _sy = Array.Empty<float>();
    private HashSet<int> _playing = new();
    /// <summary>Which stations were clicked before (see <see cref="Marks"/>).</summary>
    private bool[] _marked = Array.Empty<bool>();
    private bool _markColor;
    /// <summary>How many stations sit on each country's label point (place not known), by country code.</summary>
    private Dictionary<string, int> _onCountry = new(StringComparer.OrdinalIgnoreCase);
    private const byte DirectoryDot = 0, CountryDot = 1, LibraryDot = 2;
    /// <summary>Added to a dot's kind for its clicked-before picture.</summary>
    private const int Marked = 3;

    // The dot bitmap and the dot pictures stamped into it
    private WriteableBitmap? _bitmap;
    private double _deviceScale = 1;
    private readonly Sprite?[] _sprites = new Sprite?[6];
    private double _spriteRadius = -1;
    private Palette? _spritePalette;
    private bool? _spriteMarkColor;
    private double _dotRadius = 3;

    // Hover card
    private int _hover = -1;
    private SongResult? _song;
    private CancellationTokenSource? _songCts;
    private readonly DispatcherTimer _songTimer;

    // Mouse
    private bool _pressed, _dragging;
    private Point _downAt, _downCenter;

    public WorldMap()
    {
        _children = new VisualCollection(this);
        foreach (var v in new[] { _land, _labels, _dots, _rings, _card }) _children.Add(v);
        _land.Transform = _landShift;
        ClipToBounds = true;
        Focusable = false;
        _songTimer = new DispatcherTimer { Interval = SongDelay };
        _songTimer.Tick += (_, _) =>
        {
            _songTimer.Stop();
            _ = LookUpSongAsync();
        };
        SizeChanged += (_, _) =>
        {
            if (!_hasView) FitWorld(animate: false);
            else
            {
                _scale = Math.Max(_scale, MinScale);
                _targetScale = Math.Max(_targetScale, MinScale);
                Clamp(ref _center, _scale);
                Invalidate();
            }
        };
        Unloaded += (_, _) =>
        {
            StopRendering();
            SetHover(-1);
        };
        Loaded += (_, _) => Invalidate();
    }

    /// <summary>A station's dot was clicked.</summary>
    public event EventHandler<MapStation>? StationClicked;

    /// <summary>A station's dot was right-clicked: the host shows its menu.</summary>
    public event EventHandler<MapStation>? StationMenuRequested;

    /// <summary>Finds out what a station is playing, for the hover card. Leave unset to skip it.</summary>
    public Func<MapStation, CancellationToken, Task<SongResult>>? SongLookup { get; set; }

    /// <summary>A quick answer for the hover card (e.g. the playing station's title, or one looked up a moment ago).</summary>
    public Func<MapStation, SongResult?>? SongPeek { get; set; }

    public IReadOnlyList<MapStation>? Stations
    {
        get => (IReadOnlyList<MapStation>?)GetValue(StationsProperty);
        set => SetValue(StationsProperty, value);
    }

    /// <summary>The theme's text color: the map goes dark when it's light.</summary>
    public Brush? Ink
    {
        get => (Brush?)GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    /// <summary>Color of your own stations' dots.</summary>
    public Brush? Accent
    {
        get => (Brush?)GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    /// <summary>The station that's playing: its dot gets a ring, and clicking it stops it.</summary>
    public Station? Playing
    {
        get => (Station?)GetValue(PlayingProperty);
        set => SetValue(PlayingProperty, value);
    }

    /// <summary>The stations clicked before: their dots get a line through them, or another color.</summary>
    public Services.MapMarksService? Marks { get; set; }

    /// <summary>The marks (or how they look) changed: the dots show them again.</summary>
    public void RefreshMarks()
    {
        var list = Stations ?? Array.Empty<MapStation>();
        _marked = new bool[list.Count];
        if (Marks is { HasAny: true, Hidden: false } marks)
            for (int i = 0; i < list.Count; i++) _marked[i] = marks.IsMarked(list[i]);
        _markColor = Marks?.UsesColor == true;
        if (_hover >= 0) DrawCard();
        Invalidate();
    }

    /// <summary>A small map (the radio's): smaller type on the hover card.</summary>
    public bool Compact
    {
        get => (bool)GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    // ------------------------------------------------------------------ view

    private double MinScale => Math.Max(Math.Max(ActualWidth, ActualHeight) / WorldMapData.WorldSize, 0.01);
    private Point ViewMiddle => new(ActualWidth / 2, ActualHeight / 2);

    private Point ToScreen(Point world) => new((world.X - _center.X) * _scale + ActualWidth / 2, (world.Y - _center.Y) * _scale + ActualHeight / 2);
    private Point ToWorld(Point screen) => new((screen.X - ActualWidth / 2) / _scale + _center.X, (screen.Y - ActualHeight / 2) / _scale + _center.Y);

    private Rect VisibleWorld(Point center, double scale) =>
        new(center.X - ActualWidth / 2 / scale, center.Y - ActualHeight / 2 / scale, ActualWidth / scale, ActualHeight / scale);

    private void Clamp(ref Point center, double scale)
    {
        double halfW = ActualWidth / 2 / scale, halfH = ActualHeight / 2 / scale;
        double size = WorldMapData.WorldSize;
        center.X = halfW * 2 >= size ? size / 2 : Math.Clamp(center.X, halfW, size - halfW);
        center.Y = halfH * 2 >= size ? size / 2 : Math.Clamp(center.Y, halfH, size - halfH);
    }

    /// <summary>The whole inhabited world in view.</summary>
    public void FitWorld(bool animate = true)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        _hasView = true;
        double scale = MinScale;
        // Most of the world's stations are between 60°N and 45°S: frame that band when the view is wide
        var top = WorldMapData.Project(72, 0).Y;
        var bottom = WorldMapData.Project(-50, 0).Y;
        scale = Math.Max(scale, Math.Min(ActualWidth / WorldMapData.WorldSize, ActualHeight / (bottom - top)));
        var center = new Point(WorldMapData.WorldSize / 2, (top + bottom) / 2);
        GoTo(center, scale, animate);
    }

    public void ZoomBy(double factor) => ZoomAt(ViewMiddle, factor);

    /// <summary>Frames a set of stations (or zooms in on one).</summary>
    public void Show(IEnumerable<MapStation> stations)
    {
        var bounds = Rect.Empty;
        foreach (var s in stations) bounds.Union(Shown(s));
        if (bounds.IsEmpty || ActualWidth <= 0) return;
        const double pad = 0.62;
        double scale = bounds.Width < 1e-4 && bounds.Height < 1e-4
            ? FrameZoomLimit
            : Math.Min(ActualWidth * pad / Math.Max(bounds.Width, 1e-6), ActualHeight * pad / Math.Max(bounds.Height, 1e-6));
        scale = Math.Clamp(Math.Min(scale, FrameZoomLimit), MinScale, MaxScale);
        GoTo(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), scale, animate: true);
    }

    private void ZoomAt(Point screen, double factor)
    {
        if (!_hasView) return;
        // Zoom about the point under the mouse: it stays put while the map grows around it
        var anchor = _animStart >= 0 && _anchorWorld is { } a && (screen - _anchorScreen).Length < 2 ? a : ToWorld(screen);
        double scale = Math.Clamp(_targetScale * factor, MinScale, MaxScale);
        var center = new Point(anchor.X - (screen.X - ActualWidth / 2) / scale, anchor.Y - (screen.Y - ActualHeight / 2) / scale);
        Clamp(ref center, scale);
        BeginAnimation(center, scale);
        _anchorWorld = anchor;
        _anchorScreen = screen;
    }

    private void GoTo(Point center, double scale, bool animate)
    {
        scale = Math.Clamp(scale, MinScale, MaxScale);
        Clamp(ref center, scale);
        if (!animate)
        {
            _center = _targetCenter = center;
            _scale = _targetScale = scale;
            _animStart = -1;
            Invalidate();
            return;
        }
        BeginAnimation(center, scale);
    }

    private void BeginAnimation(Point center, double scale)
    {
        _startCenter = _center;
        _startScale = _scale;
        _targetCenter = center;
        _targetScale = scale;
        _anchorWorld = null;
        _animStart = _clock.Elapsed.TotalSeconds;
        SetHover(-1);
        Invalidate();
    }

    private void Invalidate()
    {
        _dirty = true;
        if (_rendering || !IsLoaded) return;
        _rendering = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        bool finished = false;
        if (_animStart >= 0)
        {
            double t = Math.Min(1, (now - _animStart) / AnimationSeconds);
            double k = 1 - Math.Pow(1 - t, 3);
            _scale = Math.Exp(Math.Log(_startScale) + (Math.Log(_targetScale) - Math.Log(_startScale)) * k);
            if (_anchorWorld is { } a)
                _center = new Point(a.X - (_anchorScreen.X - ActualWidth / 2) / _scale, a.Y - (_anchorScreen.Y - ActualHeight / 2) / _scale);
            else
                _center = new Point(_startCenter.X + (_targetCenter.X - _startCenter.X) * k, _startCenter.Y + (_targetCenter.Y - _startCenter.Y) * k);
            if (t >= 1)
            {
                _animStart = -1;
                _anchorWorld = null;
                _center = _targetCenter;
                _scale = _targetScale;
                finished = true;
            }
            Clamp(ref _center, _scale);
            _dirty = true;
        }

        if (_dirty)
        {
            _dirty = false;
            _lastChange = now;
            Redraw(moving: _animStart >= 0 || _dragging);
            if (finished) HoverAtMouse(); // the dot under the mouse after a zoom
        }
        else if (WantsDetail && !_landDetailed && now - _lastChange > 0.2)
        {
            DrawLand(detailed: true);
        }
        else if (now - _lastChange > 0.3) StopRendering();
    }

    private bool WantsDetail => _scale >= DetailScale;

    // ------------------------------------------------------------------ stations

    private void OnThemeChanged()
    {
        bool dark = Ink is SolidColorBrush ink && Luminance(ink.Color) > 0.5;
        var accent = Accent is SolidColorBrush a ? a.Color : Color.FromRgb(0x00, 0x67, 0xC0);
        _palette = Palette.For(dark, accent);
        _labelText.Clear();
        _landScale = -1;
        Invalidate();
    }

    private void OnStationsChanged()
    {
        var list = Stations ?? Array.Empty<MapStation>();
        int n = list.Count;
        _kind = new byte[n];
        _fanX = new float[n];
        _fanY = new float[n];
        _index = null;
        _sx = new float[n];
        _sy = new float[n];
        _rank = new int[n];
        Array.Fill(_sx, float.NaN);
        _onCountry = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Stations at exactly the same spot fan out around it: the best of them (yours, then the most voted) in the
        // middle, the rest on a sunflower spiral
        var spots = new Dictionary<(long, long), List<int>>();
        int[] place = new int[n];
        for (int i = 0; i < n; i++)
        {
            var s = list[i];
            _kind[i] = s.Approximate ? CountryDot : s.InLibrary ? LibraryDot : DirectoryDot;
            if (s.Approximate && !string.IsNullOrEmpty(s.CountryCode))
                _onCountry[s.CountryCode] = _onCountry.GetValueOrDefault(s.CountryCode) + 1;
            var key = ((long)Math.Round(s.Position.X * 1e5), (long)Math.Round(s.Position.Y * 1e5));
            if (!spots.TryGetValue(key, out var members)) spots[key] = members = new List<int>(1);
            members.Add(i);
        }
        foreach (var members in spots.Values)
        {
            if (members.Count == 1) continue;
            members.Sort((a, b) =>
            {
                int c = _kind[b].CompareTo(_kind[a]);
                if (c != 0) return c;
                c = list[b].Votes.CompareTo(list[a].Votes);
                return c != 0 ? c : string.Compare(list[a].Name, list[b].Name, StringComparison.CurrentCultureIgnoreCase);
            });
            for (int j = 0; j < members.Count; j++)
            {
                int i = members[j];
                place[i] = j;
                if (j == 0) continue;
                double r = Math.Sqrt(j), angle = j * GoldenAngle;
                _fanX[i] = (float)(r * Math.Cos(angle));
                _fanY[i] = (float)(r * Math.Sin(angle));
            }
        }

        // Drawn last is on top: directory, country-only, yours; within a shared spot the middle one last
        _order = Enumerable.Range(0, n).OrderBy(i => _kind[i]).ThenByDescending(i => place[i]).ToArray();
        for (int k = 0; k < _order.Length; k++) _rank[_order[k]] = k;

        SetHover(-1);
        RefreshMarks();
        OnPlayingChanged();
    }

    private void OnPlayingChanged()
    {
        _playing = new HashSet<int>();
        if (Stations is { } list && Playing is { } p)
            for (int i = 0; i < list.Count; i++)
                if (StationSongProbe.IsCurrent(list[i], p)) _playing.Add(i);
        if (_hover >= 0) DrawCard();
        Invalidate();
    }

    // ------------------------------------------------------------------ drawing

    private void Redraw(bool moving)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        if (!_hasView) FitWorld(animate: false);

        // Land: drawn in map units scaled to pixels; panning only moves it
        var view = VisibleWorld(_center, _scale);
        bool scaleChanged = Math.Abs(_scale / _landScale - 1) > 1e-9;
        if (scaleChanged || !_landArea.Contains(view) || !ReferenceEquals(_landPalette, _palette))
            DrawLand(detailed: WantsDetail && !moving);
        _landShift.X = ActualWidth / 2 - _center.X * _scale;
        _landShift.Y = ActualHeight / 2 - _center.Y * _scale;

        LayOutDots();
        DrawLabels(view);
        DrawDots();
        DrawRings();
        if (_hover >= 0) DrawCard();
    }

    private void DrawLand(bool detailed)
    {
        var view = VisibleWorld(_center, _scale);
        // Detailed outlines are only drawn around the view (with room to pan); the coarse ones are drawn whole
        var area = detailed ? Rect.Inflate(view, view.Width, view.Height) : new Rect(0, 0, WorldMapData.WorldSize, WorldMapData.WorldSize);
        _landScale = _scale;
        _landArea = detailed ? area : new Rect(-1e9, -1e9, 2e9, 2e9);
        _landDetailed = detailed;
        _landPalette = _palette;

        var p = _palette;
        using var dc = _land.RenderOpen();
        dc.PushTransform(new ScaleTransform(_scale, _scale));
        double px = 1 / _scale;
        dc.DrawRectangle(p.Ocean, null, new Rect(0, 0, WorldMapData.WorldSize, WorldMapData.WorldSize));

        // Lines of latitude and longitude every 30°
        var grid = new Pen(p.Grid, px);
        grid.Freeze();
        for (int lon = -150; lon <= 150; lon += 30)
        {
            double x = WorldMapData.Project(0, lon).X;
            dc.DrawLine(grid, new Point(x, 0), new Point(x, WorldMapData.WorldSize));
        }
        for (int lat = -60; lat <= 60; lat += 30)
        {
            double y = WorldMapData.Project(lat, 0).Y;
            dc.DrawLine(grid, new Point(0, y), new Point(WorldMapData.WorldSize, y));
        }

        var border = new Pen(p.Border, Math.Min(px * (detailed ? 1 : 0.8), 0.6));
        border.Freeze();
        foreach (var country in detailed ? WorldMapData.Detailed : WorldMapData.Coarse)
        {
            if (!country.Bounds.IntersectsWith(area)) continue;
            dc.DrawGeometry(p.Land, border, country.Shape);
        }
        dc.Pop();
    }

    private void DrawLabels(Rect view)
    {
        using var dc = _labels.RenderOpen();
        if (_scale < MinScale * 1.6) return; // the whole world: the dots say enough
        foreach (var country in WantsDetail ? WorldMapData.Detailed : WorldMapData.Coarse)
        {
            if (!country.Bounds.IntersectsWith(view) || country.Name.Length == 0) continue;
            double width = country.Bounds.Width * _scale, height = country.Bounds.Height * _scale;
            if (width < 70 || height < 22) continue;
            var text = LabelText(country.Name);
            if (text.Width + 20 > width) continue;
            var at = ToScreen(country.Label);
            if (at.X < -100 || at.Y < -20 || at.X > ActualWidth + 100 || at.Y > ActualHeight + 20) continue;
            // Stations whose place isn't known sit on the label point: put the name under them
            double below = _onCountry.TryGetValue(country.Code, out int n)
                ? SpreadStep * _scale * Math.Sqrt(n - 1) + _dotRadius + 4 + text.Height / 2
                : 0;
            dc.DrawText(text, new Point(at.X - text.Width / 2, at.Y - text.Height / 2 + below));
        }
    }

    private FormattedText LabelText(string name)
    {
        if (_labelText.TryGetValue(name, out var t)) return t;
        t = new FormattedText(name.ToUpperInvariant(), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            10.5, _palette.Label, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        _labelText[name] = t;
        return t;
    }

    /// <summary>
    /// Dot size grows as you zoom in, all the way: small enough to see the crowd from afar, easy to hit up close, and
    /// never smaller beside the land around it than a step further out.
    /// </summary>
    private static double DotRadiusFor(double scale) =>
        Math.Clamp(2.5 + 0.62 * Math.Log2(Math.Max(scale, 1) / 5), SmallestDot, LargestDot);

    /// <summary>Where a station's dot is on the map (its spot, or its place on the spiral around a shared one).</summary>
    private Point Shown(MapStation station)
    {
        _index ??= Stations is { } list ? IndexStations(list) : new Dictionary<MapStation, int>();
        return _index.TryGetValue(station, out int i) && i < _fanX.Length
            ? new Point(station.Position.X + _fanX[i] * SpreadStep, station.Position.Y + _fanY[i] * SpreadStep)
            : station.Position;
    }

    private static Dictionary<MapStation, int> IndexStations(IReadOnlyList<MapStation> list)
    {
        var index = new Dictionary<MapStation, int>(list.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < list.Count; i++) index.TryAdd(list[i], i);
        return index;
    }

    /// <summary>Where every dot is on screen now (NaN when it's out of view).</summary>
    private void LayOutDots()
    {
        _dotRadius = DotRadiusFor(_scale);
        if (Stations is not { } list) return;
        double w = ActualWidth, h = ActualHeight, margin = _dotRadius + 2;
        double fan = SpreadStep * _scale;
        for (int i = 0; i < list.Count; i++)
        {
            var p = list[i].Position;
            double x = (p.X - _center.X) * _scale + w / 2 + _fanX[i] * fan;
            double y = (p.Y - _center.Y) * _scale + h / 2 + _fanY[i] * fan;
            if (x < -margin || y < -margin || x > w + margin || y > h + margin)
            {
                _sx[i] = float.NaN;
                continue;
            }
            _sx[i] = (float)x;
            _sy[i] = (float)y;
        }
    }

    private void DrawDots()
    {
        double w = ActualWidth, h = ActualHeight;
        double device = DeviceScale();
        int pw = Math.Max(1, (int)Math.Ceiling(w * device)), ph = Math.Max(1, (int)Math.Ceiling(h * device));
        if (_bitmap == null || _bitmap.PixelWidth != pw || _bitmap.PixelHeight != ph || Math.Abs(device - _deviceScale) > 1e-6)
        {
            _deviceScale = device;
            _bitmap = new WriteableBitmap(pw, ph, 96 * device, 96 * device, PixelFormats.Pbgra32, null);
            using var dc = _dots.RenderOpen();
            dc.DrawImage(_bitmap, new Rect(0, 0, pw / device, ph / device));
        }

        double radius = _dotRadius * _deviceScale;
        if (Math.Abs(radius - _spriteRadius) > 0.05 || !ReferenceEquals(_spritePalette, _palette) || _spriteMarkColor != _markColor)
        {
            _spriteRadius = radius;
            _spritePalette = _palette;
            _spriteMarkColor = _markColor;
            var p = _palette;
            double edge = Math.Max(0.8, _deviceScale * 0.7), ring = Math.Max(1.3, radius * 0.36);
            _sprites[DirectoryDot] = Sprite.Dot(radius, p.DirectoryColor, p.EdgeColor, edge);
            _sprites[LibraryDot] = Sprite.Dot(radius, p.MineColor, p.EdgeColor, edge);
            _sprites[CountryDot] = Sprite.Dot(radius, p.RingFill, p.MineColor, ring);
            // Clicked before: another color, or the same dot with a line through it
            if (_markColor)
            {
                _sprites[Marked + DirectoryDot] = Sprite.Dot(radius, p.MarkColor, p.EdgeColor, edge);
                _sprites[Marked + LibraryDot] = Sprite.Dot(radius, p.MarkColor, p.EdgeColor, edge);
                _sprites[Marked + CountryDot] = Sprite.Dot(radius, p.RingFill, p.MarkColor, ring);
            }
            else
            {
                double line = Math.Max(1.3, radius * 0.36);
                _sprites[Marked + DirectoryDot] = Sprite.Dot(radius, p.DirectoryColor, p.EdgeColor, edge, p.SlashColor, p.EdgeColor, line);
                _sprites[Marked + LibraryDot] = Sprite.Dot(radius, p.MineColor, p.EdgeColor, edge, p.SlashColor, p.EdgeColor, line);
                _sprites[Marked + CountryDot] = Sprite.Dot(radius, p.RingFill, p.MineColor, ring, p.SlashColor, p.EdgeColor, line);
            }
        }

        var bitmap = _bitmap;
        bitmap.Lock();
        try
        {
            unsafe
            {
                uint* buffer = (uint*)bitmap.BackBuffer;
                int stride = bitmap.BackBufferStride / 4;
                new Span<uint>(buffer, stride * ph).Clear();
                double k = _deviceScale;
                foreach (int i in _order)
                {
                    float x = _sx[i];
                    if (float.IsNaN(x)) continue;
                    int look = _kind[i] + (i < _marked.Length && _marked[i] ? Marked : 0);
                    _sprites[look]!.Stamp(buffer, stride, pw, ph, x * k, _sy[i] * k);
                }
            }
            bitmap.AddDirtyRect(new Int32Rect(0, 0, pw, ph));
        }
        finally
        {
            bitmap.Unlock();
        }
    }

    /// <summary>Rings around the playing station and the one under the mouse.</summary>
    private void DrawRings()
    {
        using var dc = _rings.RenderOpen();
        double r = _dotRadius;
        foreach (int i in _playing)
        {
            if (float.IsNaN(_sx[i])) continue;
            var c = new Point(_sx[i], _sy[i]);
            dc.DrawEllipse(_palette.PlayingGlow, null, c, r + 7, r + 7);
            dc.DrawEllipse(null, _palette.PlayingRing, c, r + 3.5, r + 3.5);
        }
        if (_hover >= 0 && _hover < _sx.Length && !float.IsNaN(_sx[_hover]))
            dc.DrawEllipse(null, _palette.HoverRing, new Point(_sx[_hover], _sy[_hover]), r + 2.5, r + 2.5);
    }

    private double DeviceScale()
    {
        if (PresentationSource.FromVisual(this) is not { CompositionTarget: { } target, RootVisual: { } root }) return 1;
        double scale = target.TransformToDevice.M11;
        try
        {
            // Include any scaling on the way up (the radio's size setting)
            var box = TransformToAncestor(root).TransformBounds(new Rect(0, 0, 100, 100));
            scale *= box.Width / 100;
        }
        catch (InvalidOperationException) { }
        // Keep the bitmap to a sensible size on very large screens
        double pixels = ActualWidth * ActualHeight * scale * scale;
        if (pixels > 6e6) scale *= Math.Sqrt(6e6 / pixels);
        return Math.Clamp(scale, 0.5, 4);
    }

    // ------------------------------------------------------------------ hover card

    private void SetHover(int index)
    {
        if (index == _hover) return;
        _hover = index;
        _songCts?.Cancel();
        _songCts = null;
        _songTimer.Stop();
        _song = null;
        if (index >= 0 && Stations is { } list)
        {
            _song = SongPeek?.Invoke(list[index]);
            if (_song == null && SongLookup != null) _songTimer.Start();
        }
        DrawRings();
        DrawCard();
    }

    private async Task LookUpSongAsync()
    {
        if (_hover < 0 || Stations is not { } list || SongLookup is not { } lookup) return;
        int index = _hover;
        var station = list[index];
        var cts = _songCts = new CancellationTokenSource();
        _song = SongResult.Looking;
        DrawCard();
        try
        {
            var result = await lookup(station, cts.Token);
            if (cts.IsCancellationRequested || _hover != index || !ReferenceEquals(Stations, list)) return;
            _song = result;
            DrawCard();
        }
        catch (OperationCanceledException) { }
    }

    private void DrawCard()
    {
        using var dc = _card.RenderOpen();
        if (_hover < 0 || Stations is not { } list || _hover >= list.Count || float.IsNaN(_sx[_hover])) return;
        var s = list[_hover];
        var at = new Point(_sx[_hover], _sy[_hover]);
        bool compact = Compact;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double maxWidth = Math.Min(compact ? 250 : 300, Math.Max(120, ActualWidth - 40));
        var face = new FontFamily("Segoe UI");
        FormattedText Line(string text, double size, Brush brush, FontWeight weight, int lines = 1) =>
            new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(face, FontStyles.Normal, weight, FontStretches.Normal),
                compact ? size - 1 : size, brush, ppd)
            { MaxTextWidth = maxWidth, MaxLineCount = lines, Trimming = TextTrimming.CharacterEllipsis };

        bool playing = _playing.Contains(_hover);
        var rows = new List<(FormattedText Text, double Gap)>
        {
            (Line(s.Name, 13, Brushes.White, FontWeights.SemiBold, 2), 0),
        };
        string place = s.Approximate ? $"Somewhere in {s.Country}" : s.Place;
        if (!string.IsNullOrEmpty(place)) rows.Add((Line(place, 11.5, _palette.CardSecondary, FontWeights.Normal), 1));
        if (!string.IsNullOrEmpty(s.Details)) rows.Add((Line(s.Details, 11, _palette.CardTertiary, FontWeights.Normal), 1));

        string? song = _song?.Status switch
        {
            SongStatus.Looking => "Finding out what's playing…",
            SongStatus.Found => "♪  " + _song.Title,
            SongStatus.NoTitle => "No song title right now",
            SongStatus.NotShared => "This station doesn't share song titles",
            SongStatus.Failed => "Couldn't reach the station",
            _ => null,
        };
        if (song != null)
            rows.Add((Line(song, 12, _song!.Status == SongStatus.Found ? _palette.CardSong : _palette.CardTertiary,
                _song.Status == SongStatus.Found ? FontWeights.SemiBold : FontWeights.Normal, 2), 6));

        var hint = new List<string>();
        if (s.Saved is { IsFavorite: true }) hint.Add("★ Favorite");
        else if (s.InLibrary) hint.Add("In your library");
        if (_hover < _marked.Length && _marked[_hover]) hint.Add("Clicked before");
        hint.Add(playing ? "Playing · click to stop" : "Click to play");
        int hidden = HiddenUnder(_hover);
        if (hidden > 0) hint.Add($"{hidden:N0} more here · zoom in");
        rows.Add((Line(string.Join("  ·  ", hint), 10.5, _palette.CardHint, FontWeights.Normal, 2), 6));

        double width = rows.Max(r => r.Text.WidthIncludingTrailingWhitespace) + 24;
        double height = rows.Sum(r => r.Text.Height + r.Gap) + 16;
        double offset = _dotRadius + 12;
        double x = at.X + offset, y = at.Y - height / 2;
        if (x + width > ActualWidth - 6) x = at.X - offset - width;
        if (x < 6)
        {
            // No room beside the dot (a small map): above it, or below when it's near the top
            x = Math.Clamp(at.X - width / 2, 6, Math.Max(6, ActualWidth - width - 6));
            y = at.Y - offset - height >= 6 ? at.Y - offset - height : at.Y + offset;
        }
        y = Math.Clamp(y, 6, Math.Max(6, ActualHeight - height - 6));

        var box = new Rect(x, y, width, height);
        dc.DrawRoundedRectangle(_palette.CardShadow, null, new Rect(box.X, box.Y + 3, box.Width, box.Height), 9, 9);
        dc.DrawRoundedRectangle(_palette.CardBackground, _palette.CardEdge, box, 8, 8);
        double ty = y + 8;
        foreach (var (text, gap) in rows)
        {
            ty += gap;
            dc.DrawText(text, new Point(x + 12, ty));
            ty += text.Height;
        }
    }

    /// <summary>How many other dots sit under this one (stations sharing its spot, not yet fanned out).</summary>
    private int HiddenUnder(int index)
    {
        float x = _sx[index], y = _sy[index];
        double limit = _dotRadius * 0.9;
        int count = 0;
        for (int i = 0; i < _sx.Length; i++)
        {
            if (i == index || float.IsNaN(_sx[i])) continue;
            double dx = _sx[i] - x, dy = _sy[i] - y;
            if (dx * dx + dy * dy <= limit * limit) count++;
        }
        return count;
    }

    // ------------------------------------------------------------------ mouse

    /// <summary>The dot under a point: the one drawn on top among those covering it, or else the nearest close by.</summary>
    private int DotAt(Point p)
    {
        int top = -1, near = -1;
        double nearest = double.MaxValue;
        double cover = (_dotRadius + 0.5) * (_dotRadius + 0.5), reach = (_dotRadius + 4) * (_dotRadius + 4);
        for (int i = 0; i < _sx.Length; i++)
        {
            float x = _sx[i];
            if (float.IsNaN(x)) continue;
            double dx = x - p.X, dy = _sy[i] - p.Y, d = dx * dx + dy * dy;
            if (d <= cover && (top < 0 || _rank[i] > _rank[top])) top = i;
            if (d <= reach && d < nearest)
            {
                nearest = d;
                near = i;
            }
        }
        return top >= 0 ? top : near;
    }

    private void HoverAtMouse()
    {
        if (!IsMouseOver || _pressed) return;
        SetHover(DotAt(Mouse.GetPosition(this)));
        Cursor = _hover >= 0 ? Cursors.Hand : null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var p = e.GetPosition(this);
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            if (DotAt(p) < 0) ZoomAt(p, 2); // a double-click on a dot would only play it and stop it again
            return;
        }
        _pressed = true;
        _dragging = false;
        _downAt = p;
        _downCenter = _center;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_pressed)
        {
            if (!_dragging && (p - _downAt).Length > 4)
            {
                _dragging = true;
                _animStart = -1;
                _anchorWorld = null;
                _scale = _targetScale = _scale;
                _downCenter = _center;
                _downAt = p;
                Cursor = Cursors.SizeAll;
                SetHover(-1);
            }
            if (_dragging)
            {
                var center = new Point(_downCenter.X - (p.X - _downAt.X) / _scale, _downCenter.Y - (p.Y - _downAt.Y) / _scale);
                Clamp(ref center, _scale);
                _center = _targetCenter = center;
                Invalidate();
            }
            return;
        }
        if (_animStart >= 0) return; // zooming: wait until it settles
        int hit = DotAt(p);
        Cursor = hit >= 0 ? Cursors.Hand : null;
        SetHover(hit);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        bool click = _pressed && !_dragging;
        bool dragged = _dragging;
        _pressed = false;
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Cursor = null;
        if (dragged)
        {
            Invalidate(); // draw the detailed outlines for where the map stopped
            HoverAtMouse();
        }
        if (!click || Stations is not { } list) return;
        int hit = DotAt(e.GetPosition(this));
        if (hit < 0) return;
        StationClicked?.Invoke(this, list[hit]);
        DrawCard();
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        // Right-click on a dot: the station's own menu instead of the window's
        int hit = DotAt(Mouse.GetPosition(this));
        if (hit >= 0 && Stations is { } list && StationMenuRequested != null)
        {
            e.Handled = true;
            SetHover(-1);
            StationMenuRequested(this, list[hit]);
            return;
        }
        base.OnContextMenuOpening(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _pressed = false;
        _dragging = false;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_pressed) SetHover(-1);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomAt(e.GetPosition(this), Math.Pow(1.6, e.Delta / 120.0));
        e.Handled = true;
    }

    // ------------------------------------------------------------------ plumbing

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];
    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint); // the whole map takes the mouse, ocean included

    private static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;

    /// <summary>A dot drawn once at one size, premultiplied, ready to be stamped into the bitmap.</summary>
    private sealed class Sprite
    {
        private readonly uint[] _px;
        private readonly int _size;

        private Sprite(int size, uint[] px)
        {
            _size = size;
            _px = px;
        }

        /// <summary>
        /// A disc of <paramref name="fill"/> with a <paramref name="rimWidth"/>-pixel rim, smoothed at the edge; with a
        /// <paramref name="line"/> color, a line through it from bottom left to top right (a station clicked before),
        /// edged in <paramref name="lineEdge"/> so it reads on any dot and on the land around it.
        /// </summary>
        public static Sprite Dot(double radius, Color fill, Color rim, double rimWidth, Color? line = null, Color lineEdge = default, double lineWidth = 0)
        {
            double half = lineWidth / 2, edgeHalf = half + Math.Max(0.9, lineWidth * 0.4);
            double length = radius + 1.5;                       // how far the line reaches from the middle
            double reach = line == null ? radius : length + edgeHalf;
            int size = (int)Math.Ceiling(reach * 2 + 2);
            double c = size / 2.0;
            var px = new uint[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double dx = x + 0.5 - c, dy = y + 0.5 - c, d = Math.Sqrt(dx * dx + dy * dy);
                // The disc, premultiplied
                double cover = Math.Clamp(radius - d + 0.5, 0, 1);
                double inner = Math.Clamp(radius - rimWidth - d + 0.5, 0, 1);
                double fa = fill.A / 255.0 * inner, ra = rim.A / 255.0 * (1 - inner);
                double a = (fa + ra) * cover;
                double r = (fill.R * fa + rim.R * ra) / 255 * cover;
                double g = (fill.G * fa + rim.G * ra) / 255 * cover;
                double b = (fill.B * fa + rim.B * ra) / 255 * cover;
                if (line is { } lc)
                {
                    // Distance across the line (through the middle, going up to the right) and along it
                    double across = Math.Abs(dx + dy) / Math.Sqrt(2), along = Math.Abs(dx - dy) / Math.Sqrt(2);
                    Over(lineEdge, Math.Clamp(edgeHalf - across + 0.5, 0, 1) * Math.Clamp(length + edgeHalf - half - along + 0.5, 0, 1));
                    Over(lc, Math.Clamp(half - across + 0.5, 0, 1) * Math.Clamp(length - along + 0.5, 0, 1));
                }
                if (a <= 0) continue;
                px[y * size + x] = ((uint)Math.Round(a * 255) << 24) | ((uint)Math.Round(r * 255) << 16)
                                   | ((uint)Math.Round(g * 255) << 8) | (uint)Math.Round(b * 255);

                // Lays a color over what's there, k of the way
                void Over(Color color, double k)
                {
                    k *= color.A / 255.0;
                    if (k <= 0) return;
                    a = k + a * (1 - k);
                    r = color.R / 255.0 * k + r * (1 - k);
                    g = color.G / 255.0 * k + g * (1 - k);
                    b = color.B / 255.0 * k + b * (1 - k);
                }
            }
            return new Sprite(size, px);
        }

        /// <summary>Blends the dot into a premultiplied BGRA buffer, centered on (cx, cy).</summary>
        public unsafe void Stamp(uint* buffer, int stride, int width, int height, double cx, double cy)
        {
            int x0 = (int)Math.Round(cx - _size / 2.0), y0 = (int)Math.Round(cy - _size / 2.0);
            int fromX = Math.Max(0, -x0), fromY = Math.Max(0, -y0);
            int toX = Math.Min(_size, width - x0), toY = Math.Min(_size, height - y0);
            for (int y = fromY; y < toY; y++)
            {
                uint* row = buffer + (y0 + y) * stride + x0;
                int k = y * _size;
                for (int x = fromX; x < toX; x++)
                {
                    uint s = _px[k + x];
                    uint a = s >> 24;
                    if (a == 0) continue;
                    if (a == 255)
                    {
                        row[x] = s;
                        continue;
                    }
                    uint d = row[x], inv = 255 - a;
                    uint rb = (((d & 0x00FF00FF) * inv) >> 8) & 0x00FF00FF;
                    uint ag = (((d >> 8) & 0x00FF00FF) * inv) & 0xFF00FF00;
                    row[x] = s + rb + ag;
                }
            }
        }
    }

    private sealed class Palette
    {
        public required Brush Ocean, Land, Border, Grid, Label, PlayingGlow;
        public required Brush CardBackground, CardShadow, CardSecondary, CardTertiary, CardSong, CardHint;
        public required Pen PlayingRing, HoverRing, CardEdge;
        public required Color MineColor, DirectoryColor, EdgeColor, RingFill;
        /// <summary>A station clicked before: its dot's color, or the line through it.</summary>
        public required Color MarkColor, SlashColor;

        public static Palette For(bool dark, Color accent)
        {
            static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
            static Pen P(Color c, double t) { var p = new Pen(B(c), t); p.Freeze(); return p; }
            static Color A(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
            var directory = dark ? Color.FromRgb(0x3F, 0xC8, 0xB9) : Color.FromRgb(0x12, 0x9E, 0x8E);
            var ink = dark ? Colors.White : Color.FromRgb(0x1B, 0x1F, 0x24);
            var ocean = dark ? Color.FromRgb(0x0E, 0x15, 0x1C) : Color.FromRgb(0xD4, 0xE3, 0xEE);
            // The song line in a light shade of the accent, so it reads on the dark card
            var song = Color.FromRgb((byte)(accent.R + (255 - accent.R) * 0.45), (byte)(accent.G + (255 - accent.G) * 0.45), (byte)(accent.B + (255 - accent.B) * 0.45));
            return new Palette
            {
                Ocean = B(ocean),
                Land = B(dark ? Color.FromRgb(0x22, 0x2C, 0x36) : Color.FromRgb(0xFA, 0xFA, 0xF7)),
                Border = B(dark ? Color.FromRgb(0x3A, 0x48, 0x56) : Color.FromRgb(0xB4, 0xC0, 0xCB)),
                Grid = B(dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x20, 0x30, 0x50, 0x70)),
                Label = B(dark ? Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x88, 0x20, 0x2A, 0x34)),
                PlayingGlow = B(A(accent, 0x48)),
                CardBackground = B(Color.FromArgb(0xF0, 0x16, 0x1A, 0x1F)),
                CardShadow = B(Color.FromArgb(0x40, 0, 0, 0)),
                CardSecondary = B(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)),
                CardTertiary = B(Color.FromArgb(0x98, 0xFF, 0xFF, 0xFF)),
                CardSong = B(song),
                CardHint = B(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)),
                CardEdge = P(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 1),
                PlayingRing = P(accent, 2.2),
                HoverRing = P(A(ink, 0xC0), 1.6),
                MineColor = accent,
                DirectoryColor = directory,
                EdgeColor = dark ? Color.FromArgb(0xC8, 0x08, 0x0C, 0x10) : Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF),
                RingFill = A(ocean, 0x90),
                MarkColor = dark ? Color.FromRgb(0xA7, 0x8B, 0xFA) : Color.FromRgb(0x7C, 0x3A, 0xED),
                SlashColor = dark ? Colors.White : Color.FromRgb(0x1B, 0x1F, 0x24),
            };
        }
    }
}
