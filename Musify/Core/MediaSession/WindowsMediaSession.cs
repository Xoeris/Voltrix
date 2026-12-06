#if WINDOWS
using System.Runtime.Versioning;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Musify.Core.MediaSession;

/// <summary>
/// Windows System Media Transport Controls: the media flyout by the volume indicator, quick settings and the lock
/// screen, plus the keyboard's media keys while Musify is in the background. A desktop app gets its own SMTC through
/// a Windows.Media.Playback.MediaPlayer with its automatic handling switched off; that player never plays audio, XIME does.
/// </summary>
[SupportedOSPlatform("windows10.0.17763.0")]
internal sealed class WindowsMediaSession : IMediaSession
{
    private readonly Windows.Media.Playback.MediaPlayer _host = new();
    private readonly SystemMediaTransportControls _smtc;
    private readonly MediaCommands _commands;
    private string? _shownTrackPath;
    private long _duration;

    public WindowsMediaSession(MediaCommands commands)
    {
        _commands = commands;
        _host.CommandManager.IsEnabled = false;
        _smtc = _host.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsStopEnabled = true; // the Stop media key (on many laptops Fn+End)
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
        _smtc.ButtonPressed += OnButtonPressed;
        _smtc.PlaybackPositionChangeRequested += OnPositionRequested;
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e)
    {
        switch (e.Button)
        {
            case SystemMediaTransportControlsButton.Play: _commands.Play(); break;
            case SystemMediaTransportControlsButton.Pause: _commands.Pause(); break;
            case SystemMediaTransportControlsButton.Stop: _commands.Stop(); break;
            case SystemMediaTransportControlsButton.Next: _commands.Next(); break;
            case SystemMediaTransportControlsButton.Previous: _commands.Previous(); break;
        }
    }

    private void OnPositionRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs e) =>
        _commands.SeekTo((long)e.RequestedPlaybackPosition.TotalMilliseconds);

    public void Update(MediaState state)
    {
        _duration = state.DurationMs;
        if (state.Track == null)
        {
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.DisplayUpdater.ClearAll();
            _smtc.DisplayUpdater.Update();
            _shownTrackPath = null;
            return;
        }

        _smtc.PlaybackStatus = state.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        if (_shownTrackPath != state.Track.Path)
        {
            _shownTrackPath = state.Track.Path;
            _ = ShowTrackAsync(state.Track);
        }
        Tick(state.PositionMs);
    }

    private async Task ShowTrackAsync(XIME.Core.Models.Track track)
    {
        var display = _smtc.DisplayUpdater;
        display.ClearAll();
        display.Type = MediaPlaybackType.Music;
        display.MusicProperties.Title = track.Title ?? "";
        display.MusicProperties.Artist = track.Artist ?? "";
        display.MusicProperties.AlbumTitle = track.Album ?? "";
        try
        {
            if (!string.IsNullOrEmpty(track.AlbumArt) && File.Exists(track.AlbumArt))
                display.Thumbnail = RandomAccessStreamReference.CreateFromFile(await StorageFile.GetFileFromPathAsync(Path.GetFullPath(track.AlbumArt)));
        }
        catch { /* no cover art: the flyout shows the app icon */ }
        // A newer song may have started while the cover loaded; only show this one if it is still current.
        if (_shownTrackPath == track.Path) display.Update();
    }

    public void Seeked(long positionMs) => Tick(positionMs);

    public void Tick(long positionMs)
    {
        if (_duration <= 0) return;
        _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            EndTime = TimeSpan.FromMilliseconds(_duration),
            MaxSeekTime = TimeSpan.FromMilliseconds(_duration),
            Position = TimeSpan.FromMilliseconds(Math.Clamp(positionMs, 0, _duration)),
        });
    }

    public void Dispose()
    {
        _smtc.ButtonPressed -= OnButtonPressed;
        _smtc.PlaybackPositionChangeRequested -= OnPositionRequested;
        _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
        _smtc.IsEnabled = false;
        _host.Dispose();
    }
}
#endif
