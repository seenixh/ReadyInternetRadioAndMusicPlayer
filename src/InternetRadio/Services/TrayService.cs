using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using InternetRadio.Views;
using WinForms = System.Windows.Forms;

namespace InternetRadio.Services;

/// <summary>Notification-area icon with quick controls, so the radio can keep playing with no windows open.</summary>
public sealed class TrayService : IDisposable
{
    private readonly App _app;
    private readonly WinForms.NotifyIcon _icon;
    private Window? _menuHost;
    private Action? _balloonClicked;

    public TrayService(App app)
    {
        _app = app;
        _icon = new WinForms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = App.AppName,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) app.ShowMainWindow();
        };
        // The same menu as the rest of the app, rather than an old-style Windows one
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Right) ShowMenu();
        };
        _icon.BalloonTipClicked += (_, _) => (_balloonClicked ?? app.ShowMainWindow)();
        _icon.BalloonTipClosed += (_, _) => _balloonClicked = null;
    }

    private void ShowMenu()
    {
        var app = _app;
        var player = app.Player;
        var station = player.CurrentStation;
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };

        menu.Items.Add(WidgetMenu.Heading(station == null ? "Nothing playing"
            : Truncate(player.NowPlaying != null ? $"{station.Name} — {player.NowPlaying}" : station.Name, 60)));
        menu.Items.Add(WidgetMenu.Command(player.IsActive ? "Stop" : "Play", player.IsActive ? "\uE71A" : "\uE768", player.TogglePlayStop));
        menu.Items.Add(WidgetMenu.Command("Next station", "\uE893", player.Next));
        menu.Items.Add(WidgetMenu.Command("Previous station", "\uE892", player.Previous));
        var timer = app.SleepTimer;
        var sleep = WidgetMenu.Submenu("Sleep timer", "\uE708", timer.IsActive ? $"{timer.RemainingText} left" : "Off");
        sleep.Items.Add(WidgetMenu.Heading("Stop playing in"));
        foreach (var (label, minutes) in new[] { ("15 minutes", 15), ("30 minutes", 30), ("45 minutes", 45), ("1 hour", 60), ("1½ hours", 90), ("2 hours", 120) })
        {
            int m = minutes;
            sleep.Items.Add(WidgetMenu.Command(label, null, () => timer.Start(m)));
        }
        WidgetMenu.Section(sleep);
        var off = WidgetMenu.Command("Turn off", "\uE711", timer.Cancel);
        off.IsEnabled = timer.IsActive;
        sleep.Items.Add(off);
        menu.Items.Add(sleep);

        WidgetMenu.Section(menu);
        var open = WidgetMenu.Command("Open library", "\uE8F1", app.ShowMainWindow);
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        menu.Items.Add(WidgetMenu.Command(app.IsWidgetVisible ? "Hide radio widget" : "Show radio widget", "\uE704", app.ToggleWidget));
        WidgetMenu.Section(menu);
        menu.Items.Add(WidgetMenu.Command($"Exit {App.AppName}", "\uE7E8", app.ExitApp));

        // A menu only closes when you click elsewhere if one of our windows is in front, so open it from a
        // tiny invisible one at the pointer (Windows lets an app come to the front when its tray icon is clicked).
        var host = _menuHost ??= new Window
        {
            Title = $"{App.AppName} menu",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = true,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            Width = 1,
            Height = 1,
        };
        host.Show();
        var cursor = WinForms.Cursor.Position;
        var hwnd = new WindowInteropHelper(host).Handle;
        SetWindowPos(hwnd, IntPtr.Zero, cursor.X, cursor.Y, 1, 1, SwpNoZOrder | SwpNoActivate);
        SetForegroundWindow(hwnd);
        host.Activate();
        menu.PlacementTarget = host;
        menu.Closed += (_, _) => host.Hide();
        menu.IsOpen = true;
    }

    private const uint SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public void UpdateTooltip(string? station, string? track, bool active)
    {
        string text = station == null ? App.AppName
            : !active ? $"{App.AppName} — {station} (stopped)"
            : track == null ? station : $"{station}\n{track}";
        _icon.Text = Truncate(text, 127);
    }

    public void Notify(string title, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            _balloonClicked = null;
            _icon.ShowBalloonTip(4000, Truncate(title, 60), Truncate(text, 250), WinForms.ToolTipIcon.None);
        }
        catch (Exception ex)
        {
            Log.Error("Tray notification failed", ex);
        }
    }

    /// <summary>A weather alert: with the warning sign, and clicking it opens what <paramref name="clicked"/> shows.</summary>
    public void NotifyAlert(string title, string text, Action clicked)
    {
        try
        {
            _balloonClicked = clicked;
            _icon.ShowBalloonTip(10000, Truncate(title, 60), Truncate(text, 250), WinForms.ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            Log.Error("Tray notification failed", ex);
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static Icon LoadIcon()
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/radio.ico"));
            if (info != null)
            {
                using var stream = info.Stream;
                return new Icon(stream, WinForms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not load tray icon", ex);
        }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menuHost?.Close();
    }
}
