using System.ComponentModel;
using Avalonia.Threading;
using Musify.ViewModels;

namespace Musify.Core.MediaSession;

/// <summary>
/// Connects the player to the operating system's media controls: the Windows media flyout and lock screen,
/// MPRIS on Linux (GNOME/KDE widgets, playerctl) and Now Playing on macOS. The keyboard's media keys reach Musify
/// through these even while another app has focus. If the integration can't start, Musify simply runs without it.
/// </summary>
public sealed class MediaSessionService : IDisposable
{
    private readonly PlayerViewModel _player;
    private readonly IMediaSession? _session;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromSeconds(1) };

    public MediaSessionService(PlayerViewModel player)
    {
        _player = player;
        var commands = new MediaCommands
        {
            Play = () => Ui(player.Resume),
            Pause = () => Ui(player.Pause),
            PlayPause = () => Ui(() => player.PlayPauseCommand.Execute(null)),
            Stop = () => Ui(player.Stop),
            Next = () => Ui(() => player.NextCommand.Execute(null)),
            Previous = () => Ui(() => player.PreviousCommand.Execute(null)),
            SeekTo = ms => Ui(() => player.SeekTo(ms)),
        };

        try { _session = Create(commands, () => player.Position); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[Musify] media controls unavailable: " + ex.Message); }
        if (_session == null) return;

        player.PropertyChanged += OnPlayerChanged;
        player.Seeked += OnSeeked;
        _ticker.Tick += (_, _) => { if (_player.IsPlaying) Safe(s => s.Tick(_player.Position)); };
        _ticker.Start();
        Push();
    }

    private static IMediaSession? Create(MediaCommands commands, Func<long> position)
    {
#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return new WindowsMediaSession(commands);
#endif
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD()) return new MprisMediaSession(commands, position);
        if (OperatingSystem.IsMacOS()) return new MacMediaSession(commands);
        return null;
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.CurrentTrack) or nameof(PlayerViewModel.IsPlaying) or nameof(PlayerViewModel.Duration))
            Push();
    }

    private void OnSeeked(long ms) => Safe(s => s.Seeked(ms));

    private void Push() => Safe(s => s.Update(new MediaState(_player.CurrentTrack, _player.IsPlaying, _player.Position, _player.Duration)));

    private void Safe(Action<IMediaSession> action)
    {
        if (_session == null) return;
        try { action(_session); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[Musify] media controls: " + ex.Message); }
    }

    private static void Ui(Action action) => Dispatcher.UIThread.Post(action);

    public void Dispose()
    {
        _ticker.Stop();
        _player.PropertyChanged -= OnPlayerChanged;
        _player.Seeked -= OnSeeked;
        _session?.Dispose();
    }
}
