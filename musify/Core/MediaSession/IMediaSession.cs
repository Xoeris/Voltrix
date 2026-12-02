using XIME.Core.Models;

namespace Musify.Core.MediaSession;

/// <summary>What the operating system's media controls show.</summary>
public sealed record MediaState(Track? Track, bool IsPlaying, long PositionMs, long DurationMs);

/// <summary>What the operating system's media controls can ask Musify to do. Every callback is marshalled to the UI thread.</summary>
public sealed class MediaCommands
{
    public required Action Play { get; init; }
    public required Action Pause { get; init; }
    public required Action PlayPause { get; init; }
    public required Action Stop { get; init; }
    public required Action Next { get; init; }
    public required Action Previous { get; init; }
    public required Action<long> SeekTo { get; init; }
}

/// <summary>One operating system's media-controls integration (Windows SMTC, Linux MPRIS, macOS Now Playing).</summary>
public interface IMediaSession : IDisposable
{
    /// <summary>The track, play state or duration changed.</summary>
    void Update(MediaState state);

    /// <summary>The user jumped to a new position inside the song.</summary>
    void Seeked(long positionMs);

    /// <summary>Called about once a second while playing, for systems that draw their own seek bar.</summary>
    void Tick(long positionMs) { }
}
