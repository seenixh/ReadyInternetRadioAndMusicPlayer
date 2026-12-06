using System.ComponentModel;
using System.Windows.Threading;
using SmtcButton = global::Windows.Media.SystemMediaTransportControlsButton;
using SmtcControls = global::Windows.Media.SystemMediaTransportControls;
using SmtcStatus = global::Windows.Media.MediaPlaybackStatus;
using SmtcType = global::Windows.Media.MediaPlaybackType;
using WinMediaPlayer = global::Windows.Media.Playback.MediaPlayer;
using StreamReference = global::Windows.Storage.Streams.RandomAccessStreamReference;

namespace InternetRadio.Services;

/// <summary>
/// Hooks into Windows' System Media Transport Controls: keyboard media keys work,
/// and the station / song appear in the Windows volume flyout and lock screen.
/// </summary>
public sealed class MediaControlsService : IDisposable
{
    private readonly PlayerService _player;
    private readonly Dispatcher _ui;
    private readonly WinMediaPlayer _winPlayer;
    private readonly SmtcControls _smtc;
    private string? _thumbnailFor;

    private MediaControlsService(PlayerService player)
    {
        _player = player;
        _ui = Dispatcher.CurrentDispatcher;
        _winPlayer = new WinMediaPlayer();
        _winPlayer.CommandManager.IsEnabled = false;
        _smtc = _winPlayer.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsStopEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.ButtonPressed += OnButtonPressed;
        _player.PropertyChanged += OnPlayerChanged;
        Update();
    }

    public static MediaControlsService? TryCreate(PlayerService player)
    {
        try { return new MediaControlsService(player); }
        catch (Exception ex)
        {
            Log.Error("Windows media controls unavailable", ex);
            return null;
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.State) or nameof(PlayerService.NowPlaying) or nameof(PlayerService.CurrentStation))
            Update();
    }

    private void OnButtonPressed(SmtcControls sender, global::Windows.Media.SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        _ui.InvokeAsync(() =>
        {
            switch (button)
            {
                case SmtcButton.Play:
                    if (!_player.IsActive) _player.TogglePlayStop();
                    break;
                case SmtcButton.Pause:
                case SmtcButton.Stop:
                    if (_player.IsActive) _player.Stop();
                    break;
                case SmtcButton.Next:
                    _player.Next();
                    break;
                case SmtcButton.Previous:
                    _player.Previous();
                    break;
            }
        });
    }

    private void Update()
    {
        try
        {
            var station = _player.CurrentStation;
            _smtc.PlaybackStatus = _player.State switch
            {
                PlaybackState.Playing => SmtcStatus.Playing,
                PlaybackState.Connecting or PlaybackState.Buffering => SmtcStatus.Changing,
                _ => station == null ? SmtcStatus.Closed : SmtcStatus.Paused,
            };

            var display = _smtc.DisplayUpdater;
            display.Type = SmtcType.Music;
            if (station != null)
            {
                display.MusicProperties.Title = _player.NowPlaying ?? station.Name;
                display.MusicProperties.Artist = _player.NowPlaying != null ? station.Name : station.TagsDisplay;
                display.MusicProperties.AlbumTitle = App.AppName;
                if (_thumbnailFor != station.FaviconUrl)
                {
                    _thumbnailFor = station.FaviconUrl;
                    display.Thumbnail = Uri.TryCreate(station.FaviconUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                        ? StreamReference.CreateFromUri(uri)
                        : null;
                }
            }
            display.Update();
        }
        catch (Exception ex)
        {
            Log.Error("Updating Windows media controls failed", ex);
        }
    }

    public void Dispose()
    {
        _player.PropertyChanged -= OnPlayerChanged;
        try
        {
            _smtc.ButtonPressed -= OnButtonPressed;
            _smtc.IsEnabled = false;
            _winPlayer.Dispose();
        }
        catch { }
    }
}
