using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InternetRadio.Services;
using InternetRadio.Services.Visualizer;

namespace InternetRadio.Views;

/// <summary>
/// The projectM visualizer filling a screen, with what's playing along the bottom. The controls and the mouse
/// pointer fade away after a few seconds; moving the mouse brings them back.
/// </summary>
public partial class VisualizerWindow : Window
{
    private readonly App _app = App.Instance;
    private readonly PlayerService _player;
    private readonly AlbumArtService _art;
    private readonly VisualizerService _vis;
    private readonly DispatcherTimer _hideTimer;
    private readonly Rect _screen;
    private Point _lastMouse = new(double.NaN, double.NaN);
    private bool _overlayShown = true;

    /// <param name="near">A window on the screen the visualizer should fill.</param>
    public VisualizerWindow(Window? near)
    {
        InitializeComponent();
        _player = _app.Player;
        _art = _app.AlbumArt;
        _vis = _app.Visualizer;

        // Open on the same screen as the window that asked for it, then go full screen there.
        _screen = ScreenOf(near);
        Left = _screen.Left + (_screen.Width - Width) / 2;
        Top = _screen.Top + (_screen.Height - Height) / 2;
        SourceInitialized += (_, _) => WindowState = WindowState.Maximized;

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _hideTimer.Tick += (_, _) => HideOverlay();

        _player.PropertyChanged += OnChanged;
        _art.PropertyChanged += OnChanged;
        _vis.PropertyChanged += OnChanged;
        UpdateInfo();
        UpdatePreset();

        Loaded += (_, _) =>
        {
            Activate();
            ShowOverlay();
        };
        KeyDown += OnKeyDown;
    }

    protected override void OnClosed(EventArgs e)
    {
        _hideTimer.Stop();
        _player.PropertyChanged -= OnChanged;
        _art.PropertyChanged -= OnChanged;
        _vis.PropertyChanged -= OnChanged;
        base.OnClosed(e);
    }

    private static Rect ScreenOf(Window? window)
    {
        // WPF has no screen API; the monitor under the window's center comes from Win32.
        if (window != null && PresentationSource.FromVisual(window) is HwndSource source)
        {
            var monitor = MonitorFromWindow(source.Handle, 2 /* MONITOR_DEFAULTTONEAREST */);
            var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                var m = source.CompositionTarget!.TransformFromDevice;
                var topLeft = m.Transform(new Point(info.Monitor.Left, info.Monitor.Top));
                var bottomRight = m.Transform(new Point(info.Monitor.Right, info.Monitor.Bottom));
                return new Rect(topLeft, bottomRight);
            }
        }
        return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
    }

    // ------------------------------------------------------------------ what's shown

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is VisualizerService) UpdatePreset();
        else UpdateInfo();
    }

    private void UpdateInfo()
    {
        var station = _player.CurrentStation;
        bool song = station != null && _player.State == PlaybackState.Playing && _art.HasSong;
        if (song)
        {
            TitleText.Text = _art.Title;
            SubtitleText.Text = _art.Artist ?? "";
            ContextText.Text = _art.AlbumLine is { } album ? $"{station!.Name}  ·  {album}" : station!.Name;
        }
        else if (station != null)
        {
            TitleText.Text = station.Name;
            SubtitleText.Text = _player.State == PlaybackState.Playing && !string.IsNullOrEmpty(_player.NowPlaying)
                ? _player.NowPlaying
                : _player.StatusText;
            ContextText.Text = _player.IsActive ? "Now playing" : "";
        }
        else
        {
            TitleText.Text = App.AppName;
            SubtitleText.Text = "Press Space to play the radio";
            ContextText.Text = "";
        }
        ArtImage.Source = _art.Art;
        Logo.Url = station?.FaviconUrl;
        Logo.Text = station?.Name ?? "Internet Radio";
        PlayButton.Content = _player.IsActive ? "" : "";
        PlayButton.ToolTip = _player.IsActive ? "Stop (Space)" : "Play (Space)";
    }

    private void UpdatePreset()
    {
        if (!_vis.IsAvailable)
        {
            PresetText.Text = "Visualizer unavailable";
            PresetDetail.Text = _vis.Error ?? "";
        }
        else
        {
            PresetText.Text = _vis.PresetName ?? "Starting the visualizer…";
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(_vis.PresetCategory)) parts.Add(_vis.PresetCategory!);
            if (_vis.IsLocked) parts.Add("kept on this preset");
            parts.Add($"listening to {_vis.AudioSource}");
            PresetDetail.Text = string.Join("  ·  ", parts);
        }
        LockButton.Content = _vis.IsLocked ? "" : "";
        LockButton.ToolTip = _vis.IsLocked ? "Let presets change again (L)" : "Keep this preset (L)";
    }

    private void ShowOverlay()
    {
        _hideTimer.Stop();
        _hideTimer.Start();
        Cursor = null;
        if (_overlayShown) return;
        _overlayShown = true;
        Overlay.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
    }

    private void HideOverlay()
    {
        _hideTimer.Stop();
        if (Overlay.IsMouseOver && Mouse.DirectlyOver is System.Windows.Controls.Button) return; // still using a button
        _overlayShown = false;
        Cursor = Cursors.None;
        Overlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(600)));
    }

    // ------------------------------------------------------------------ input

    private void Root_MouseMove(object sender, MouseEventArgs e)
    {
        // Ignore the synthetic move Windows sends when the pointer is hidden.
        var p = e.GetPosition(this);
        if (!double.IsNaN(_lastMouse.X) && (p - _lastMouse).Length < 3) return;
        _lastMouse = p;
        ShowOverlay();
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) Close();
        else ShowOverlay();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
            case Key.F11:
                Close();
                return;
            case Key.Right: _vis.NextPreset(); break;
            case Key.Left: _vis.PreviousPreset(); break;
            case Key.L: _vis.IsLocked = !_vis.IsLocked; break;
            case Key.Space: _player.TogglePlayStop(); break;
            case Key.Up: _player.Volume += 5; break;
            case Key.Down: _player.Volume -= 5; break;
            case Key.PageDown: _player.Next(); break;
            case Key.PageUp: _player.Previous(); break;
            default: return;
        }
        e.Handled = true;
        ShowOverlay();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Lock_Click(object sender, RoutedEventArgs e) => _vis.IsLocked = !_vis.IsLocked;
    private void NextPreset_Click(object sender, RoutedEventArgs e) => _vis.NextPreset();
    private void PrevPreset_Click(object sender, RoutedEventArgs e) => _vis.PreviousPreset();
    private void Play_Click(object sender, RoutedEventArgs e) => _player.TogglePlayStop();
    private void NextStation_Click(object sender, RoutedEventArgs e) => _player.Next();
    private void PrevStation_Click(object sender, RoutedEventArgs e) => _player.Previous();

    // ------------------------------------------------------------------ Win32

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
