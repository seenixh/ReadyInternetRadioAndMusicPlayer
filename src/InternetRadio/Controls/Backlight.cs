using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetRadio.Services;
using InternetRadio.Services.Visualizer;
using InternetRadio.ViewModels;

namespace InternetRadio.Controls;

/// <summary>A way the backlight moves. <see cref="Music"/> ones follow what's playing.</summary>
public sealed record BacklightEffect(string Key, string Name, bool Music);

/// <summary>One of the colors the LED strip can show.</summary>
public sealed record BacklightColor(string Name, string Hex);

/// <summary>A ready-made set of colors.</summary>
public sealed record BacklightColorSet(string Name, string[] Colors);

/// <summary>How far the light spreads around the radio, in device-independent pixels at full size.</summary>
public sealed record BacklightSize(string Key, string Name, double Spread);

/// <summary>
/// An LED strip behind the radio that lights up the wall around it. The light is drawn in a window of its own, just
/// behind the radio and a little bigger, that clicks pass straight through. Its glow follows the radio's real outline
/// (every unit on it, and the gaps between them), brightest just past the edge, with a soft shadow where the radio
/// meets it, and fades out over <see cref="BacklightSize.Spread"/>. It can glow steadily, breathe, fade between
/// colors, move them around the radio, or follow the music: flash on the beat, pulse with the volume, or show the
/// spectrum with the bass at the bottom and the treble at the top.
/// </summary>
public sealed class Backlight : IDisposable
{
    public static IReadOnlyList<BacklightEffect> Effects { get; } = new BacklightEffect[]
    {
        new("Steady", "Steady", false),
        new("Breathe", "Breathe", false),
        new("Fade", "Fade between colors", false),
        new("Wave", "Color wave", false),
        new("Rainbow", "Rainbow", false),
        new("Chase", "Chase", false),
        new("Twinkle", "Twinkle", false),
        new("Candle", "Candle flicker", false),
        new("Heartbeat", "Heartbeat", false),
        new("Beat", "Flash on the beat", true),
        new("Pulse", "Pulse with the music", true),
        new("Spectrum", "Spectrum", true),
    };

    public static IReadOnlyList<BacklightColor> Colors { get; } = new BacklightColor[]
    {
        new("Red", "#FF2A2A"), new("Orange", "#FF7A1A"), new("Amber", "#FFB000"), new("Yellow", "#FFE53B"),
        new("Lime", "#9BFF2E"), new("Green", "#20E060"), new("Mint", "#3DFFC0"), new("Teal", "#00D5C0"),
        new("Cyan", "#00E5FF"), new("Sky blue", "#3DB2FF"), new("Blue", "#2E6BFF"), new("Indigo", "#5B3DFF"),
        new("Purple", "#9B3DFF"), new("Magenta", "#FF2EE0"), new("Pink", "#FF4FA0"), new("Warm white", "#FFD8A8"),
        new("Cool white", "#E8F0FF"),
    };

    public static IReadOnlyList<BacklightColorSet> ColorSets { get; } = new BacklightColorSet[]
    {
        new("Blue", new[] { "#2E6BFF" }),
        new("Purple", new[] { "#9B3DFF" }),
        new("Red", new[] { "#FF2A2A" }),
        new("Green", new[] { "#20E060" }),
        new("Warm white", new[] { "#FFD8A8" }),
        new("Cool white", new[] { "#E8F0FF" }),
        new("Synthwave", new[] { "#FF2EE0", "#00E5FF", "#9B3DFF" }),
        new("Sunset", new[] { "#FF7A1A", "#FF4FA0", "#9B3DFF" }),
        new("Ocean", new[] { "#2E6BFF", "#00D5C0", "#00E5FF" }),
        new("Forest", new[] { "#20E060", "#9BFF2E", "#00D5C0" }),
        new("Fire", new[] { "#FF2A2A", "#FF7A1A", "#FFB000" }),
        new("Ice", new[] { "#E8F0FF", "#3DB2FF", "#00E5FF" }),
        new("Party", new[] { "#FF2A2A", "#FFE53B", "#20E060", "#00E5FF", "#2E6BFF", "#FF2EE0" }),
    };

    public static IReadOnlyList<BacklightSize> Sizes { get; } = new BacklightSize[]
    {
        new("Small", "Small", 55), new("Medium", "Medium", 90), new("Large", "Large", 140),
    };

    public static BacklightEffect FindEffect(string? key) => Effects.FirstOrDefault(e => e.Key == key) ?? Effects[1];

    public static BacklightSize FindSize(string? key) => Sizes.FirstOrDefault(s => s.Key == key) ?? Sizes[1];

    /// <summary>The set the chosen colors make up, if they're exactly one of the ready-made sets.</summary>
    public static BacklightColorSet? FindSet(IReadOnlyList<string> colors) =>
        ColorSets.FirstOrDefault(set => set.Colors.Length == colors.Count &&
            set.Colors.All(c => colors.Contains(c, StringComparer.OrdinalIgnoreCase)));

    /// <summary>Something about the backlight changed in Settings or a radio's menu: every radio shows it.</summary>
    public static event EventHandler? Changed;

    public static void NotifyChanged() => Changed?.Invoke(null, EventArgs.Empty);

    /// <summary>Changes the backlight's settings, saves them and shows the change.</summary>
    public static void Change(Action<Models.AppSettings> change)
    {
        var settings = App.Instance.Settings;
        change(settings.Current);
        settings.Save();
        NotifyChanged();
    }

    public static void Toggle() => Change(s => s.Backlight = !s.Backlight);

    public static Color Parse(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return System.Windows.Media.Colors.White; }
    }

    // ------------------------------------------------------------------ one radio's backlight

    private const int Quarter = 4; // the glow is worked out at a quarter of the screen's resolution, then smoothed up
    private const int Table = 256;

    private readonly Window _radio;
    private readonly PlayerService _player;
    private readonly AlbumArtService _art;
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Window? _glow;
    private IntPtr _radioHwnd, _glowHwnd;
    private HwndSource? _source;
    private bool _disposed, _pending, _shapeDirty = true, _running, _dimmed, _lit, _resizing, _reveal;
    private long _slot = -1;
    private double _last;

    // The glow's shape, per quarter pixel: how bright, how far around the radio, and how high up
    private int _width, _height, _pad;
    private string? _builtSize;
    private float[] _fall = Array.Empty<float>();
    private byte[] _around = Array.Empty<byte>(), _up = Array.Empty<byte>();
    private uint[] _pixels = Array.Empty<uint>();
    private WriteableBitmap? _bitmap;

    // This frame's color and brightness for each position along the strip (or each height, for the spectrum)
    private readonly float[] _red = new float[Table], _green = new float[Table], _blue = new float[Table], _bright = new float[Table];

    // Listening to the music
    private const int BandCount = 12;
    private readonly SpectrumAnalysis _analysis = new();
    private readonly SpectrumBands _bands = new(BandCount);
    private readonly double[] _mono = new double[SpectrumAnalysis.Bins];
    private readonly float[] _bandNow = new float[BandCount];
    private readonly double[] _bandLevel = new double[BandCount];
    private IDisposable? _lease;
    private double _level, _bassAverage = 0.4, _lastBeat = -10, _beatPower = 1, _lastAudio = -10;
    private int _beats;
    private bool _hearing;

    // Twinkle
    private const int Sparkles = 56;
    private readonly double[] _sparkle = new double[Sparkles];
    private readonly int[] _sparkleColor = new int[Sparkles];
    private readonly Random _random = new();

    public Backlight(Window radio, WidgetViewModel vm)
    {
        _radio = radio;
        _player = vm.Player;
        _art = vm.Art;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.Linear);
        Changed += OnSettingsChanged;
        _art.PropertyChanged += OnArtChanged;
        _player.PropertyChanged += OnPlayerChanged;
        if (new WindowInteropHelper(radio).Handle != IntPtr.Zero) Hook();
        else radio.SourceInitialized += (_, _) => Hook();
        radio.SizeChanged += (_, _) => Reshape();
        radio.DpiChanged += (_, _) => Reshape();
        radio.ContentRendered += (_, _) => Reshape();
        radio.IsVisibleChanged += (_, _) => Later();
        // Minimized to the taskbar (app mode), the light goes out with it
        radio.StateChanged += (_, _) => Later();
        radio.Closed += (_, _) => Dispose();
    }

    private static Models.AppSettings Settings => App.Instance.Settings.Current;

    private static BacklightEffect Effect => FindEffect(Settings.BacklightEffect);

    /// <summary>Fades the light out (and back in), for when the radio turns around or its batteries come out.</summary>
    public void Dim(bool dim)
    {
        _dimmed = dim;
        _glow?.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(dim ? 0 : 1, TimeSpan.FromMilliseconds(dim ? 180 : 320)));
        LightChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The light changed: a new frame, or it went on or off.</summary>
    public event EventHandler? LightChanged;

    /// <summary>
    /// What the strip shows at a point on the radio, given as an offset from the radio's middle in screen pixels: its
    /// color, and how bright it is (with the brightness setting). Null while the light is off or dimmed.
    /// </summary>
    public (Color Color, double Bright)? LightAt(double dx, double dy)
    {
        if (!_lit || _dimmed || _width == 0) return null;
        double cx = (_width - 1) / 2.0, cy = (_height - 1) / 2.0;
        double x = cx + dx / Quarter, y = cy + dy / Quarter;
        int k;
        if (Effect.Key == "Spectrum") k = Math.Clamp((int)((1 - y / (_height - 1)) * (Table - 1)), 0, Table - 1);
        else
        {
            double around = (Math.Atan2((y - cy) / _height, (x - cx) / _width) - Math.PI / 2) / (2 * Math.PI);
            around -= Math.Floor(around);
            k = Math.Min(Table - 1, (int)(around * Table));
        }
        double gain = Math.Pow(Math.Clamp(Settings.BacklightBrightness, 0.05, 1), 0.8);
        var color = Color.FromRgb((byte)(_red[k] * 255), (byte)(_green[k] * 255), (byte)(_blue[k] * 255));
        return (color, _bright[k] * gain);
    }

    /// <summary>The radio's always-on-top setting changed: the light has to stay right behind it.</summary>
    public void Refresh() => Later();

    /// <summary>
    /// The radio is being resized. Working out the glow's shape at every step would make the dragging stutter, so the
    /// light fades out while the size changes and comes back in the new shape once it's done.
    /// </summary>
    public void Resizing(bool resizing)
    {
        if (_resizing == resizing) return;
        _resizing = resizing;
        if (resizing)
            _glow?.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
        else
        {
            _reveal = true;
            Reshape();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Changed -= OnSettingsChanged;
        _art.PropertyChanged -= OnArtChanged;
        _player.PropertyChanged -= OnPlayerChanged;
        StopFrames();
        Listen(false);
        _source?.RemoveHook(WndProc);
        _glow?.Close();
        _glow = null;
    }

    private void Hook()
    {
        _radioHwnd = new WindowInteropHelper(_radio).Handle;
        _source = HwndSource.FromHwnd(_radioHwnd);
        _source?.AddHook(WndProc);
        Later();
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => Later();

    private void OnArtChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AlbumArtService.Accent) && Settings.BacklightAlbumColors) Later();
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerService.State) && Effect.Music) Later();
    }

    private void Reshape()
    {
        _shapeDirty = true;
        Later();
    }

    /// <summary>Brings the light up to date once the radio has finished laying itself out.</summary>
    private void Later()
    {
        if (_pending || _disposed) return;
        _pending = true;
        _radio.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _pending = false;
            Update();
        });
    }

    private void Update()
    {
        if (_disposed) return;
        bool on = Settings.Backlight && _radio.IsVisible && _radio.WindowState != WindowState.Minimized
            && _radioHwnd != IntPtr.Zero && _radio.ActualWidth > 0;
        if (!on)
        {
            StopFrames();
            Listen(false);
            _glow?.Hide();
            if (_lit)
            {
                _lit = false;
                LightChanged?.Invoke(this, EventArgs.Empty);
            }
            return;
        }
        // While the radio is being resized the light stays out, and still, until it has its new size
        if (_resizing)
        {
            StopFrames();
            return;
        }
        // A new glow size needs a new shape; the radio's own size changing is caught by Reshape
        if ((_shapeDirty || _builtSize != Settings.BacklightSize) && !BuildShape()) return;
        _shapeDirty = false;
        ShowGlow();
        _lit = true;
        Draw();
        StartFrames();
        if (_reveal)
        {
            _reveal = false;
            if (!_dimmed) _glow?.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(320)));
        }
    }

    // ------------------------------------------------------------------ the window behind the radio

    private void ShowGlow()
    {
        if (_glow == null)
        {
            _glow = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize, Focusable = false,
                IsHitTestVisible = false, Title = "Radio backlight", Content = _image,
                Left = _radio.Left, Top = _radio.Top, Width = 1, Height = 1, Opacity = _dimmed ? 0 : 1,
            };
            _glow.SourceInitialized += (_, _) =>
            {
                _glowHwnd = new WindowInteropHelper(_glow).Handle;
                // Clicks go through to whatever is underneath, and it never takes the focus or shows in Alt+Tab
                int style = GetWindowLong(_glowHwnd, GwlExStyle);
                SetWindowLong(_glowHwnd, GwlExStyle, style | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExLayered);
            };
        }
        _glow.Topmost = _radio.Topmost;
        if (!_glow.IsVisible) _glow.Show();
        Place();
    }

    /// <summary>Right behind the radio, the glow's spread bigger on every side.</summary>
    private void Place()
    {
        if (_glowHwnd == IntPtr.Zero || _radioHwnd == IntPtr.Zero || _width == 0) return;
        if (!GetWindowRect(_radioHwnd, out var r)) return;
        int pad = _pad * Quarter;
        SetWindowPos(_glowHwnd, _radioHwnd, r.Left - pad, r.Top - pad, _width * Quarter, _height * Quarter,
            SwpNoActivate | SwpNoOwnerZOrder);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // The radio moved, changed size, or came to the front: the light goes with it
        if (msg == WmWindowPosChanged && _glow is { IsVisible: true }) Place();
        return IntPtr.Zero;
    }

    // ------------------------------------------------------------------ the glow's shape

    /// <summary>
    /// Takes the radio's outline from what it draws (anything solid; its shadow doesn't count), then works out, for
    /// each point around it, how far it is from the radio and so how much light reaches it.
    /// </summary>
    private bool BuildShape()
    {
        if (!GetWindowRect(_radioHwnd, out var r)) return false;
        int radioWidth = r.Right - r.Left, radioHeight = r.Bottom - r.Top;
        if (radioWidth < 8 || radioHeight < 8) return false;
        double dpi = VisualTreeHelper.GetDpi(_radio).DpiScaleX;
        int maskWidth = (radioWidth + Quarter - 1) / Quarter, maskHeight = (radioHeight + Quarter - 1) / Quarter;
        var solid = Outline(maskWidth, maskHeight, dpi);

        double scale = RadioResize.Clamp(Settings.WidgetScale);
        _pad = Math.Max(4, (int)Math.Round(FindSize(Settings.BacklightSize).Spread * scale * dpi / Quarter));
        _width = maskWidth + 2 * _pad;
        _height = maskHeight + 2 * _pad;
        int n = _width * _height;
        var inside = new bool[n];
        for (int y = 0; y < maskHeight; y++)
            for (int x = 0; x < maskWidth; x++)
                inside[(y + _pad) * _width + x + _pad] = solid[y * maskWidth + x];

        var outsideDistance = Distances(inside, _width, _height, toInside: true);
        var insideDistance = Distances(inside, _width, _height, toInside: false);

        _fall = new float[n];
        _around = new byte[n];
        _up = new byte[n];
        double cx = (_width - 1) / 2.0, cy = (_height - 1) / 2.0;
        for (int y = 0; y < _height; y++)
        {
            for (int x = 0; x < _width; x++)
            {
                int i = y * _width + x;
                _fall[i] = inside[i]
                    ? (float)(Falloff(0) * Math.Clamp(1 - insideDistance[i] / 2.5, 0, 1))
                    : (float)Falloff(outsideDistance[i] / _pad);
                // Around the radio from the bottom middle, clockwise; squared up so each side gets its share
                double angle = Math.Atan2((y - cy) / _height, (x - cx) / _width);
                double around = (angle - Math.PI / 2) / (2 * Math.PI);
                around -= Math.Floor(around);
                _around[i] = (byte)Math.Min(Table - 1, (int)(around * Table));
                _up[i] = (byte)Math.Clamp((int)((1 - (double)y / (_height - 1)) * (Table - 1)), 0, Table - 1);
            }
        }
        _builtSize = Settings.BacklightSize;
        _pixels = new uint[n];
        _bitmap = new WriteableBitmap(_width, _height, 96, 96, PixelFormats.Pbgra32, null);
        _image.Source = _bitmap;
        return true;
    }

    /// <summary>
    /// How much light reaches a point <paramref name="x"/> of the glow's spread away from the radio's edge: most just
    /// past the edge, where the strip shines out, softly shaded right against the radio, and gone at the spread.
    /// </summary>
    private static double Falloff(double x)
    {
        if (x >= 1) return 0;
        double glow = 0.6 * Math.Exp(-2.4 * x) + 0.4 * Math.Exp(-x * x / 0.12);
        double fade = 1 - Smooth((x - 0.7) / 0.3);
        double shade = 0.72 + 0.28 * Smooth(x / 0.06);
        return glow * fade * shade;
    }

    /// <summary>The radio's solid parts, at a quarter of the screen's resolution.</summary>
    private bool[] Outline(int width, int height, double dpi)
    {
        var solid = new bool[width * height];
        bool any = false;
        try
        {
            var bitmap = new RenderTargetBitmap(width, height, 96.0 * dpi / Quarter, 96.0 * dpi / Quarter, PixelFormats.Pbgra32);
            bitmap.Render(_radio);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            for (int i = 0; i < solid.Length; i++)
            {
                solid[i] = pixels[i * 4 + 3] >= 200;
                any |= solid[i];
            }
        }
        catch (Exception ex)
        {
            Log.Error("Backlight couldn't trace the radio", ex);
        }
        if (any)
        {
            CloseGaps(solid, width, height, (int)Math.Ceiling(24 * RadioResize.Clamp(Settings.WidgetScale) * dpi / Quarter));
            return solid;
        }

        // Couldn't see it: a rounded box just inside the window
        int inset = Math.Max(1, (int)Math.Round(18 * dpi / Quarter));
        for (int y = inset; y < height - inset; y++)
            for (int x = inset; x < width - inset; x++)
                solid[y * width + x] = true;
        return solid;
    }

    /// <summary>
    /// Counts the narrow gaps between pieces stacked one on another (the radio and the units above and below it) as
    /// part of the stack, so the strip lights only around the outside of the stack and not between its pieces. A gap is
    /// a run of clear points, at most <paramref name="longest"/> long, with the stack both above and below it.
    /// </summary>
    private static void CloseGaps(bool[] solid, int width, int height, int longest)
    {
        for (int x = 0; x < width; x++)
        {
            int lastSolid = -1;
            for (int y = 0; y < height; y++)
            {
                if (!solid[y * width + x]) continue;
                int gap = y - lastSolid - 1;
                if (lastSolid >= 0 && gap > 0 && gap <= longest)
                    for (int fill = lastSolid + 1; fill < y; fill++) solid[fill * width + x] = true;
                lastSolid = y;
            }
        }
    }

    /// <summary>
    /// Exact distance from each point to the nearest point that is (or, with <paramref name="toInside"/> false,
    /// isn't) part of the radio, by the two-pass method of Felzenszwalb and Huttenlocher.
    /// </summary>
    private static double[] Distances(bool[] inside, int width, int height, bool toInside)
    {
        const double far = 1e12;
        var d = new double[width * height];
        for (int i = 0; i < d.Length; i++) d[i] = inside[i] == toInside ? 0 : far;
        int longest = Math.Max(width, height);
        var f = new double[longest];
        var result = new double[longest];
        var v = new int[longest];
        var z = new double[longest + 1];
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++) f[y] = d[y * width + x];
            Pass(f, height, result, v, z);
            for (int y = 0; y < height; y++) d[y * width + x] = result[y];
        }
        for (int y = 0; y < height; y++)
        {
            Array.Copy(d, y * width, f, 0, width);
            Pass(f, width, result, v, z);
            for (int x = 0; x < width; x++) d[y * width + x] = Math.Sqrt(result[x]);
        }
        return d;

        static void Pass(double[] f, int n, double[] result, int[] v, double[] z)
        {
            int k = 0;
            v[0] = 0;
            z[0] = double.NegativeInfinity;
            z[1] = double.PositiveInfinity;
            for (int q = 1; q < n; q++)
            {
                double s;
                while (true)
                {
                    int p = v[k];
                    s = (f[q] + q * q - (f[p] + p * p)) / (2.0 * q - 2.0 * p);
                    if (s > z[k] || k == 0) break;
                    k--;
                }
                if (s <= z[k] && k == 0)
                {
                    v[0] = q;
                    z[0] = double.NegativeInfinity;
                    z[1] = double.PositiveInfinity;
                    continue;
                }
                k++;
                v[k] = q;
                z[k] = s;
                z[k + 1] = double.PositiveInfinity;
            }
            k = 0;
            for (int q = 0; q < n; q++)
            {
                while (z[k + 1] < q) k++;
                double dq = q - v[k];
                result[q] = dq * dq + f[v[k]];
            }
        }
    }

    // ------------------------------------------------------------------ drawing

    /// <summary>A still light needs drawing only when something changes; the rest run 30 times a second.</summary>
    private bool Moves => Settings.BacklightEffect != "Steady" || FindEffect(Settings.BacklightEffect).Music;

    private void StartFrames()
    {
        if (_running || !Moves) return;
        _running = true;
        _last = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopFrames()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!DrawClock.Tick(e, ref _slot)) return;
        if (!Moves)
        {
            StopFrames();
            return;
        }
        Draw();
    }

    private void Draw()
    {
        if (_bitmap == null || _fall.Length == 0) return;
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _last, 0, 0.1);
        _last = now;
        var effect = Effect;
        Listen(effect.Music && _player.IsActive);
        Hear(now, dt);
        FillTable(effect, now, dt);

        var index = effect.Key == "Spectrum" ? _up : _around;
        float gain = (float)Math.Pow(Math.Clamp(Settings.BacklightBrightness, 0.05, 1), 0.8);
        var fall = _fall;
        var pixels = _pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            float f = fall[i];
            if (f < 0.003f)
            {
                pixels[i] = 0;
                continue;
            }
            int k = index[i];
            float a = f * _bright[k] * gain;
            if (a < 0.004f)
            {
                pixels[i] = 0;
                continue;
            }
            if (a > 1) a = 1;
            // Where the light is strongest, it runs toward white, as a bright LED does
            float hot = a * a * 0.3f;
            float r = _red[k] + (1 - _red[k]) * hot, g = _green[k] + (1 - _green[k]) * hot, b = _blue[k] + (1 - _blue[k]) * hot;
            pixels[i] = ((uint)(a * 255 + 0.5f) << 24) | ((uint)(r * a * 255 + 0.5f) << 16) | ((uint)(g * a * 255 + 0.5f) << 8) | (uint)(b * a * 255 + 0.5f);
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, _width, _height), pixels, _width * 4, 0);
        LightChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ effects

    /// <summary>The colors to use: the ones chosen, or two taken from the album art.</summary>
    private (float R, float G, float B)[] Palette()
    {
        if (Settings.BacklightAlbumColors)
        {
            var (h, s, _) = ToHsv(_art.Accent);
            s = Math.Max(s, 0.65);
            return new[] { FromHsv(h, s, 1), FromHsv(h + 0.09, Math.Max(0.5, s - 0.15), 1) };
        }
        var colors = Settings.BacklightColors.Select(Parse).Select(c => (c.R / 255f, c.G / 255f, c.B / 255f)).ToArray();
        return colors.Length > 0 ? colors : new[] { (0.18f, 0.42f, 1f) };
    }

    /// <summary>The chosen colors spread evenly around the strip (or up it), blending into each other.</summary>
    private static (float R, float G, float B) Blend((float R, float G, float B)[] palette, double x, bool wrap)
    {
        int n = palette.Length;
        if (n == 1) return palette[0];
        if (wrap)
        {
            double p = (x - Math.Floor(x)) * n;
            int a = (int)p % n;
            return Mix(palette[a], palette[(a + 1) % n], (float)Smooth(p - Math.Floor(p)));
        }
        else
        {
            double p = Math.Clamp(x, 0, 1) * (n - 1);
            int a = Math.Min((int)p, n - 2);
            return Mix(palette[a], palette[a + 1], (float)Smooth(p - a));
        }
    }

    private static (float R, float G, float B) Mix((float R, float G, float B) a, (float R, float G, float B) b, float t) =>
        (a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);

    private void Set(int k, (float R, float G, float B) c, double bright)
    {
        _red[k] = c.R;
        _green[k] = c.G;
        _blue[k] = c.B;
        _bright[k] = (float)Math.Clamp(bright, 0, 1);
    }

    private void FillTable(BacklightEffect effect, double now, double dt)
    {
        var palette = Palette();
        int n = palette.Length;
        double speed = Math.Clamp(Settings.BacklightSpeed, 0.25, 3);
        double phase = now * speed;

        // The music effects glow softly while nothing is playing
        if (effect.Music && !_hearing)
        {
            for (int k = 0; k < Table; k++) Set(k, Blend(palette, k / (double)Table, effect.Key != "Spectrum"), 0.35);
            return;
        }

        switch (effect.Key)
        {
            case "Breathe":
            {
                double b = 0.12 + 0.88 * Smooth(0.5 - 0.5 * Math.Cos(2 * Math.PI * phase / 5));
                for (int k = 0; k < Table; k++) Set(k, Blend(palette, k / (double)Table, true), b);
                break;
            }
            case "Fade":
            {
                // Each color in turn: it holds a moment, then fades into the next. A single color fades out and in.
                double step = phase / 3.5;
                int i = (int)Math.Floor(step);
                double f = step - i;
                var color = n == 1 ? palette[0] : Mix(palette[((i % n) + n) % n], palette[(((i + 1) % n) + n) % n], (float)Smooth(Math.Clamp((f - 0.45) / 0.55, 0, 1)));
                double b = n == 1 ? 0.08 + 0.92 * Smooth(0.5 + 0.5 * Math.Cos(2 * Math.PI * f)) : 1;
                for (int k = 0; k < Table; k++) Set(k, color, b);
                break;
            }
            case "Wave":
            {
                for (int k = 0; k < Table; k++)
                {
                    double u = k / (double)Table;
                    double b = 0.7 + 0.3 * Math.Sin(2 * Math.PI * (u * 2 - phase * 0.35));
                    Set(k, Blend(palette, u - phase * 0.07, true), b);
                }
                break;
            }
            case "Rainbow":
            {
                for (int k = 0; k < Table; k++) Set(k, FromHsv(k / (double)Table + phase * 0.07, 0.92, 1), 1);
                break;
            }
            case "Chase":
            {
                // Two comets with tails, on opposite sides, each in its own color, changing color every lap
                double head = phase * 0.22;
                int lap = (int)Math.Floor(head);
                for (int k = 0; k < Table; k++)
                {
                    double u = k / (double)Table;
                    double best = 0;
                    var color = palette[0];
                    for (int c = 0; c < 2; c++)
                    {
                        double behind = head + c * 0.5 - u;
                        behind -= Math.Floor(behind);
                        double tail = Math.Exp(-behind * 10) + Math.Exp(-(1 - behind) * 60);
                        if (tail > best)
                        {
                            best = tail;
                            color = palette[((lap + c) % n + n) % n];
                        }
                    }
                    Set(k, color, 0.08 + 0.92 * Math.Min(1, best));
                }
                break;
            }
            case "Twinkle":
            {
                double decay = Math.Exp(-dt * 2.6 * speed);
                for (int s = 0; s < Sparkles; s++)
                {
                    _sparkle[s] *= decay;
                    if (_random.NextDouble() < dt * 0.55 * speed)
                    {
                        _sparkle[s] = 1;
                        _sparkleColor[s] = _random.Next(n);
                    }
                }
                for (int k = 0; k < Table; k++)
                {
                    double p = k / (double)Table * Sparkles;
                    int a = (int)p % Sparkles, b = (a + 1) % Sparkles;
                    double t = Smooth(p - Math.Floor(p));
                    double level = _sparkle[a] * (1 - t) + _sparkle[b] * t;
                    var spark = _sparkle[a] >= _sparkle[b] ? palette[_sparkleColor[a] % n] : palette[_sparkleColor[b] % n];
                    var color = Mix(Blend(palette, k / (double)Table, true), spark, (float)Math.Min(1, level * 1.4));
                    Set(k, color, 0.22 + 0.78 * level);
                }
                break;
            }
            case "Candle":
            {
                // A flame that never quite settles: a slow sway, a quicker flutter, and a little difference along the strip
                double sway = Noise(phase * 1.3), flutter = Noise(phase * 7 + 50);
                for (int k = 0; k < Table; k++)
                {
                    double u = k / (double)Table;
                    double local = Noise(phase * 3 + u * 9 + 100);
                    double b = 0.5 + 0.28 * sway + 0.14 * flutter + 0.08 * local;
                    Set(k, Blend(palette, u, true), b);
                }
                break;
            }
            case "Heartbeat":
            {
                double beat = phase / 1.15;
                double t = (beat - Math.Floor(beat)) * 1.15;
                double b = 0.12 + 0.88 * Math.Max(Pulse(t), 0.7 * Pulse(t - 0.24));
                var color = palette[((int)Math.Floor(beat) % n + n) % n];
                for (int k = 0; k < Table; k++) Set(k, n == 1 ? color : Mix(color, Blend(palette, k / (double)Table, true), 0.3f), b);
                break;
            }
            case "Beat":
            {
                // A flash on each beat that dies away, and the next color on the next beat
                double since = now - _lastBeat;
                double flash = since < 0 ? 0 : Math.Exp(-since / (0.24 / Math.Sqrt(speed))) * _beatPower;
                var color = palette[_beats % n];
                if (n > 1 && since < 0.12) color = Mix(palette[((_beats - 1) % n + n) % n], color, (float)(since / 0.12));
                double b = 0.16 + 0.84 * flash;
                for (int k = 0; k < Table; k++) Set(k, color, b);
                break;
            }
            case "Pulse":
            {
                double b = 0.1 + 0.9 * Math.Pow(Math.Clamp(_level * 1.25, 0, 1), 1.4);
                for (int k = 0; k < Table; k++) Set(k, Blend(palette, k / (double)Table - phase * 0.02, true), b);
                break;
            }
            case "Spectrum":
            {
                // Up both sides: the bass at the bottom, the treble at the top
                for (int k = 0; k < Table; k++)
                {
                    double v = k / (double)(Table - 1);
                    double p = v * (BandCount - 1);
                    int a = Math.Min((int)p, BandCount - 2);
                    double t = p - a;
                    double level = _bandLevel[a] * (1 - t) + _bandLevel[a + 1] * t;
                    Set(k, Blend(palette, v, false), 0.06 + 0.94 * Math.Pow(Math.Clamp(level * 1.15, 0, 1), 1.6));
                }
                break;
            }
            default: // Steady
            {
                for (int k = 0; k < Table; k++) Set(k, Blend(palette, k / (double)Table, true), 1);
                break;
            }
        }
    }

    private static double Pulse(double t) => t < 0 ? 0 : t < 0.04 ? t / 0.04 : Math.Exp(-(t - 0.04) * 9);

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Smooth random wobble, from 0 to 1.</summary>
    private static double Noise(double x)
    {
        double i = Math.Floor(x), f = x - i;
        double a = Hash((int)i), b = Hash((int)i + 1);
        return a + (b - a) * f * f * (3 - 2 * f);

        static double Hash(int n)
        {
            n = (n << 13) ^ n;
            return ((n * (n * n * 15731 + 789221) + 1376312589) & 0x7fffffff) / 2147483647.0;
        }
    }

    private static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? ((g - b) / d) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h /= 6;
        if (h < 0) h += 1;
        return (h, max == 0 ? 0 : d / max, max);
    }

    private static (float R, float G, float B) FromHsv(double h, double s, double v)
    {
        h -= Math.Floor(h);
        double c = v * s, x = c * (1 - Math.Abs(h * 6 % 2 - 1)), m = v - c;
        var (r, g, b) = (int)(h * 6) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return ((float)(r + m), (float)(g + m), (float)(b + m));
    }

    // ------------------------------------------------------------------ listening

    /// <summary>Listens to this app's audio only while a music effect is showing and the radio plays.</summary>
    private void Listen(bool want)
    {
        if (want && _lease == null) _lease = AudioTap.Shared.Acquire();
        else if (!want && _lease != null)
        {
            var lease = _lease;
            _lease = null;
            Task.Run(lease.Dispose); // stopping the capture can take a moment
        }
    }

    private void Hear(double now, double dt)
    {
        double gain = _player.OutputGain;
        if (_lease != null && gain > 1e-6 && _analysis.Update(AudioTap.Shared, gain))
        {
            _lastAudio = now;
            for (int k = 0; k < _mono.Length; k++) _mono[k] = 0.5 * (_analysis.Left[k] + _analysis.Right[k]);
            _bands.Measure(_mono, _bandNow);

            // A beat: the bass jumps well above where it has been lately
            double bass = (_bandNow[0] + _bandNow[1] + _bandNow[2]) / 3;
            if (bass > _bassAverage + 0.055 && bass > 0.2 && now - _lastBeat > 0.26)
            {
                _lastBeat = now;
                _beats++;
                _beatPower = Math.Clamp((bass - _bassAverage) / 0.14, 0.55, 1);
            }
            _bassAverage += (bass - _bassAverage) * Math.Min(1, dt / 0.45);
        }
        _hearing = _lease != null && now - _lastAudio < 0.3;

        double loud = 0;
        if (_hearing) foreach (var b in _bandNow) loud += b / BandCount;
        _level += (loud - _level) * Math.Min(1, dt / (loud > _level ? 0.04 : 0.3));
        for (int b = 0; b < BandCount; b++)
        {
            double target = _hearing ? _bandNow[b] : 0;
            _bandLevel[b] += (target - _bandLevel[b]) * Math.Min(1, dt / (target > _bandLevel[b] ? 0.04 : 0.22));
        }
    }

    // ------------------------------------------------------------------ Win32

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x80000, WsExNoActivate = 0x08000000;
    private const uint SwpNoActivate = 0x0010, SwpNoOwnerZOrder = 0x0200;
    private const int WmWindowPosChanged = 0x0047;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32 { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
