using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetRadio.Infrastructure;

namespace InternetRadio.Services.Visualizer;

/// <summary>
/// Runs projectM (the open-source Milkdrop visualizer) on its own thread, feeds it what the radio is playing, and hands
/// finished frames to whichever views are showing it. It only runs while a view is on screen.
/// </summary>
public sealed unsafe class VisualizerService : ObservableObject, IDisposable
{
    private const int IdleShutdownSeconds = 45;

    private readonly SettingsService _settings;
    private readonly Dispatcher _ui;
    private readonly object _clientLock = new();
    private readonly Dictionary<object, (int Width, int Height)> _clients = new();
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _frameLock = new();

    private Thread? _thread;
    private volatile bool _shutdown;
    private byte[] _front = Array.Empty<byte>();
    private byte[] _back = Array.Empty<byte>();
    private int _frontWidth, _frontHeight, _frameId;

    // render-thread state
    private IntPtr _pm;
    private PresetLibrary? _presets;
    private volatile bool _switchRequested;
    private volatile bool _presetFailed;
    private string? _failMessage;

    private volatile string? _error;
    private string? _presetName;
    private string? _presetCategory;
    private bool _isLocked;
    private bool _isRunning;
    private IReadOnlyList<string> _categories = Array.Empty<string>();
    private string _audioSource = "";

    public VisualizerService(SettingsService settings)
    {
        _settings = settings;
        _ui = Application.Current.Dispatcher;
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "projectM-4.dll")))
            _error = "The visualizer's files are missing from the app folder (projectM-4.dll).";
    }

    public static string VisualizerDir => Path.Combine(AppContext.BaseDirectory, "visualizer");
    public static string PresetPack => Path.Combine(VisualizerDir, "presets.zip");
    public static string TextureDir => Path.Combine(VisualizerDir, "textures");

    private static string? _libraryVersion;

    /// <summary>The projectM library's version, e.g. "4.1.8".</summary>
    public static string LibraryVersion => _libraryVersion ??= ReadLibraryVersion();

    private static string ReadLibraryVersion()
    {
        try
        {
            var ptr = ProjectM.projectm_get_version_string();
            if (ptr == IntPtr.Zero) return "4";
            var text = Marshal.PtrToStringUTF8(ptr) ?? "4";
            ProjectM.projectm_free_string(ptr);
            return text;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return "(not installed)";
        }
    }

    /// <summary>
    /// How much the volume setting has scaled the captured sound. The visualizer divides it back out so it looks
    /// the same at any volume.
    /// </summary>
    public Func<double>? OutputGain { get; set; }

    /// <summary>Why the visualizer can't run, or null.</summary>
    public string? Error => _error;

    public bool IsAvailable => _error == null;
    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }
    public string? PresetName { get => _presetName; private set => Set(ref _presetName, value); }
    public string? PresetCategory { get => _presetCategory; private set => Set(ref _presetCategory, value); }
    public IReadOnlyList<string> Categories { get => _categories; private set => Set(ref _categories, value); }
    public string AudioSource { get => _audioSource; private set => Set(ref _audioSource, value); }

    /// <summary>Keep the current preset instead of changing every few seconds.</summary>
    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (!Set(ref _isLocked, value)) return;
            Post(ApplyTiming);
        }
    }

    public event EventHandler? PresetChanged;

    // ------------------------------------------------------------------ views

    /// <summary>A view starts showing the visualizer. Dispose the result when it stops.</summary>
    public IDisposable Attach(object client)
    {
        lock (_clientLock)
        {
            _clients[client] = (256, 256);
            // Only one render thread at a time: one that is closing down restarts itself when it sees a new view.
            if (_error == null && _thread == null) StartThread();
        }
        _wake.Set();
        return new Lease(this, client);
    }

    /// <summary>The size in pixels a view would like frames to be.</summary>
    public void SetClientSize(object client, int width, int height)
    {
        lock (_clientLock)
        {
            if (_clients.ContainsKey(client)) _clients[client] = (width, height);
        }
    }

    private void StartThread()
    {
        _thread = new Thread(RenderLoop) { IsBackground = true, Name = "Visualizer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Fail(string message)
    {
        _error = message;
        _ui.InvokeAsync(() =>
        {
            OnPropertyChanged(nameof(Error));
            OnPropertyChanged(nameof(IsAvailable));
        });
    }

    private void Detach(object client)
    {
        lock (_clientLock) _clients.Remove(client);
        _wake.Set();
    }

    /// <summary>Copies the newest frame into <paramref name="bitmap"/> (UI thread). Rows are bottom-up.</summary>
    public bool CopyFrame(ref int lastFrame, ref WriteableBitmap? bitmap)
    {
        lock (_frameLock)
        {
            if (_frameId == lastFrame || _frontWidth == 0) return false;
            if (bitmap == null || bitmap.PixelWidth != _frontWidth || bitmap.PixelHeight != _frontHeight)
                bitmap = new WriteableBitmap(_frontWidth, _frontHeight, 96, 96, PixelFormats.Bgr32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, _frontWidth, _frontHeight), _front, _frontWidth * 4, 0);
            lastFrame = _frameId;
            return true;
        }
    }

    // ------------------------------------------------------------------ commands

    public void NextPreset() => Post(() => LoadPreset(forward: true, smooth: true));
    public void PreviousPreset() => Post(() => LoadPreset(forward: false, smooth: true));

    /// <summary>Re-reads preset timing and the chosen style from settings.</summary>
    public void ApplySettings() => Post(() =>
    {
        ApplyTiming();
        if (_presets != null && _presets.Category != (_settings.Current.VisualizerCategory ?? ""))
        {
            _presets.Category = _settings.Current.VisualizerCategory ?? "";
            LoadPreset(forward: true, smooth: true);
        }
    });

    private void Post(Action action)
    {
        _commands.Enqueue(action);
        _wake.Set();
    }

    // ------------------------------------------------------------------ render thread

    private void RenderLoop()
    {
        OffscreenGl? gl = null;
        var audio = AudioTap.Shared;
        IDisposable? listening = null;
        var self = GCHandle.Alloc(this);
        var pcm = new float[AudioTap.SampleRate];
        bool timerRaised = false;
        try
        {
            gl = new OffscreenGl(256, 256);
            Log.Info($"Visualizer: {gl.Renderer}, OpenGL {gl.Version}{(gl.UsesPbuffer ? "" : " (window surface)")}");

            _pm = ProjectM.projectm_create();
            if (_pm == IntPtr.Zero) throw new InvalidOperationException("projectM couldn't start.");
            if (Directory.Exists(TextureDir)) ProjectM.SetTextureSearchPaths(_pm, TextureDir);
            ProjectM.projectm_set_window_size(_pm, 256, 256);
            ProjectM.projectm_set_soft_cut_duration(_pm, 3);
            ProjectM.projectm_set_hard_cut_enabled(_pm, false);
            ProjectM.projectm_set_beat_sensitivity(_pm, 1.0f);
            ProjectM.projectm_set_aspect_correction(_pm, true);
            ProjectM.projectm_set_preset_switch_requested_event_callback(_pm, &OnSwitchRequested, GCHandle.ToIntPtr(self));
            ProjectM.projectm_set_preset_switch_failed_event_callback(_pm, &OnSwitchFailed, GCHandle.ToIntPtr(self));
            ApplyTiming();

            _presets = new PresetLibrary(PresetPack, AppPaths.PresetsDir);
            _presets.Category = _settings.Current.VisualizerCategory ?? "";
            var categories = _presets.Categories;
            _ui.InvokeAsync(() => Categories = categories);
            if (_presets.Count == 0) Log.Info("Visualizer: no presets found, showing projectM's default");
            LoadPreset(forward: true, smooth: false);

            uint maxSamples = Math.Max(64, ProjectM.projectm_pcm_get_max_samples());
            Gl.timeBeginPeriod(1);
            timerRaised = true;
            var clock = Stopwatch.StartNew();
            double nextFrame = 0;
            double idleSince = -1;
            double lastAudio = 0, audioSince = -1;
            float peak = 0;
            bool levelLogged = false;

            while (!_shutdown)
            {
                gl.PumpMessages();
                var (width, height, clients) = WantedSize();
                if (clients == 0)
                {
                    if (IsRunning) SetRunning(false);
                    listening?.Dispose();
                    listening = null;
                    if (idleSince < 0) idleSince = clock.Elapsed.TotalSeconds;
                    if (clock.Elapsed.TotalSeconds - idleSince > IdleShutdownSeconds)
                    {
                        bool idle;
                        lock (_clientLock) idle = _clients.Count == 0;
                        if (idle) break;
                    }
                    _wake.WaitOne(500);
                    continue;
                }
                idleSince = -1;
                if (!IsRunning) SetRunning(true);
                listening ??= audio.Acquire();
                if (audio.Source != _audioSource)
                {
                    var src = audio.Source;
                    _ui.InvokeAsync(() => AudioSource = src);
                }

                if (width != gl.Width || height != gl.Height)
                {
                    gl.Resize(width, height);
                    ProjectM.projectm_set_window_size(_pm, (nuint)gl.Width, (nuint)gl.Height);
                }

                while (_commands.TryDequeue(out var command))
                {
                    try { command(); }
                    catch (Exception ex) { Log.Error("Visualizer command failed", ex); }
                }

                int frames = audio.Read(pcm, (int)maxSamples);
                double t = clock.Elapsed.TotalSeconds;
                if (frames > 0)
                {
                    lastAudio = t;
                    double gain = OutputGain?.Invoke() ?? 1;
                    if (gain > 1e-5 && gain < 0.95)
                    {
                        float boost = (float)Math.Min(40, 1 / gain);
                        for (int i = 0; i < frames * 2; i++) pcm[i] *= boost;
                    }
                    if (!levelLogged)
                    {
                        for (int i = 0; i < frames * 2; i++) peak = Math.Max(peak, Math.Abs(pcm[i]));
                        if (audioSince < 0) audioSince = t;
                        if (t - audioSince > 5)
                        {
                            Log.Info($"Visualizer audio from {audio.Source}: peak level {peak:0.000}");
                            levelLogged = true;
                        }
                    }
                }
                else if (t - lastAudio > 0.25)
                {
                    // Nothing has come in for a while (stopped, or between stations): let the picture settle.
                    frames = (int)maxSamples;
                    Array.Clear(pcm, 0, frames * 2);
                }
                if (frames > 0)
                    fixed (float* p = pcm) ProjectM.projectm_pcm_add_float(_pm, p, (uint)frames, 2);

                if (_presetFailed)
                {
                    _presetFailed = false;
                    if (_presets.Current is { } broken)
                    {
                        Log.Info($"Visualizer preset failed ({broken.Name}): {_failMessage}");
                        _presets.MarkBroken(broken);
                    }
                    LoadPreset(forward: true, smooth: false);
                }
                if (_switchRequested)
                {
                    _switchRequested = false;
                    if (!_isLocked) LoadPreset(forward: true, smooth: true);
                }

                ProjectM.projectm_opengl_render_frame(_pm);

                int bytes = gl.Width * gl.Height * 4;
                if (_back.Length != bytes) _back = new byte[bytes];
                fixed (byte* b = _back) gl.ReadPixels(b);
                lock (_frameLock)
                {
                    (_front, _back) = (_back, _front);
                    _frontWidth = gl.Width;
                    _frontHeight = gl.Height;
                    _frameId++;
                }

                // pace to the chosen frame rate
                double interval = 1000.0 / Math.Clamp(_settings.Current.VisualizerFps, 15, 120);
                nextFrame += interval;
                double now = clock.Elapsed.TotalMilliseconds;
                if (nextFrame < now - interval) nextFrame = now;
                while (!_shutdown && (now = clock.Elapsed.TotalMilliseconds) < nextFrame)
                {
                    int wait = (int)(nextFrame - now);
                    if (wait >= 2) _wake.WaitOne(wait - 1);
                    else Thread.Yield();
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Log.Error("Visualizer library couldn't be loaded", ex);
            Fail("The visualizer's files are missing or damaged. Reinstall Internet Radio to fix it.");
        }
        catch (Exception ex)
        {
            Log.Error("Visualizer stopped", ex);
            Fail("The visualizer couldn't start: " + ex.Message);
        }
        finally
        {
            listening?.Dispose();
            _presets?.Dispose();
            _presets = null;
            if (_pm != IntPtr.Zero)
            {
                try { ProjectM.projectm_destroy(_pm); } catch { }
                _pm = IntPtr.Zero;
            }
            gl?.Dispose();
            if (timerRaised) Gl.timeEndPeriod(1);
            self.Free();
            SetRunning(false);
            lock (_clientLock)
            {
                _thread = null;
                // A view may have attached while this thread was closing down.
                if (!_shutdown && _error == null && _clients.Count > 0) StartThread();
            }
        }
    }

    private (int Width, int Height, int Clients) WantedSize()
    {
        lock (_clientLock)
        {
            if (_clients.Count == 0) return (0, 0, 0);
            var biggest = _clients.Values.MaxBy(s => s.Width * s.Height);
            int maxSide = Math.Clamp(_settings.Current.VisualizerMaxSize, 256, 2560);
            double scale = Math.Min(1.0, (double)maxSide / Math.Max(biggest.Width, biggest.Height));
            int w = Math.Max(64, (int)(biggest.Width * scale)) & ~3;
            int h = Math.Max(64, (int)(biggest.Height * scale)) & ~3;
            return (w, h, _clients.Count);
        }
    }

    private void SetRunning(bool running) => _ui.InvokeAsync(() => IsRunning = running);

    private void ApplyTiming()
    {
        if (_pm == IntPtr.Zero) return;
        int seconds = _settings.Current.VisualizerPresetSeconds;
        ProjectM.projectm_set_preset_duration(_pm, seconds > 0 ? seconds : 3600);
        ProjectM.projectm_set_preset_locked(_pm, _isLocked || seconds <= 0);
        ProjectM.projectm_set_fps(_pm, Math.Clamp(_settings.Current.VisualizerFps, 15, 120));
    }

    private void LoadPreset(bool forward, bool smooth)
    {
        if (_presets == null || _pm == IntPtr.Zero) return;
        var next = forward ? _presets.Next() : _presets.Previous();
        if (next is not { } preset) return;
        ProjectM.projectm_load_preset_data(_pm, preset.Text, smooth);
        var name = preset.Info.Name;
        var category = preset.Info.Category;
        _ui.InvokeAsync(() =>
        {
            PresetName = name;
            PresetCategory = category;
            PresetChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnSwitchRequested(byte isHardCut, IntPtr user)
    {
        if (GCHandle.FromIntPtr(user).Target is VisualizerService v) v._switchRequested = true;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnSwitchFailed(IntPtr file, IntPtr message, IntPtr user)
    {
        if (GCHandle.FromIntPtr(user).Target is not VisualizerService v) return;
        v._failMessage = Marshal.PtrToStringUTF8(message);
        v._presetFailed = true;
    }

    public void Dispose()
    {
        _shutdown = true;
        _wake.Set();
        Thread? t;
        lock (_clientLock) t = _thread;
        t?.Join(2000);
    }

    private sealed class Lease : IDisposable
    {
        private VisualizerService? _owner;
        private readonly object _client;

        public Lease(VisualizerService owner, object client)
        {
            _owner = owner;
            _client = client;
        }

        public void Dispose()
        {
            _owner?.Detach(_client);
            _owner = null;
        }
    }
}
