using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Voltrix.Showcaser;

/// <summary>
/// The soundtrack, played by an mpv child process that follows the film clock.
/// SHOWCASER_MUSIC is the file; nothing plays without it. The system volume is never touched.
/// </summary>
internal sealed class Music : IDisposable
{
    // V2 is cut to a different track, from a different point.
    private static float Offset => Program.V2 ? 47.33f + Film.V2Skip : 34;
    private readonly string? _file = Environment.GetEnvironmentVariable("SHOWCASER_MUSIC");
    private Process? _player;
    private float _last;
    private bool _playing;

    private readonly PosixSignalRegistration[] _signals;

    public Music()
    {
        // The player must never outlive the film, however the film is ended.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
        _signals = new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP }
            .Select(signal => PosixSignalRegistration.Create(signal, _ => Stop())).ToArray();
    }

    /// <summary>Call every frame. Restarts the track after a seek, a pause or a loop.</summary>
    public void Follow(float time, bool playing)
    {
        var jumped = time < _last - .25f || time > _last + 1;
        _last = time;
        if (!playing) { Stop(); _playing = false; return; }
        if (_playing && !jumped) return;
        _playing = true;
        Play(time);
    }

    private void Play(float time)
    {
        Stop();
        if (string.IsNullOrEmpty(_file) || !File.Exists(_file)) return;
        var info = new ProcessStartInfo("mpv") { UseShellExecute = false };
        foreach (var argument in new[] { "--no-config", "--no-video", "--really-quiet",
                     "--start=" + (Offset + time).ToString("0.00", CultureInfo.InvariantCulture) })
            info.ArgumentList.Add(argument);
        if (Environment.GetEnvironmentVariable("SHOWCASER_MUTE") == "1") info.ArgumentList.Add("--mute=yes");
        if (Environment.GetEnvironmentVariable("SHOWCASER_AO") is { Length: > 0 } output) info.ArgumentList.Add("--ao=" + output);
        info.ArgumentList.Add("--");
        info.ArgumentList.Add(_file);
        try { _player = Process.Start(info); }
        catch (Exception ex) { Console.WriteLine("No music: " + ex.Message); }
    }

    private void Stop()
    {
        try { if (_player is { HasExited: false }) _player.Kill(); }
        catch (InvalidOperationException) { }
        _player?.Dispose();
        _player = null;
    }

    public void Dispose() => Stop();
}
