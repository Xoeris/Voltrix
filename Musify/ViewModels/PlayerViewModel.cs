using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Musify.Core;
using XIME.Core.Models;
using XIME.Media;

namespace Musify.ViewModels;

public partial class PlayerViewModel : ViewModelBase
{
    private const string Svg = "avares://Musify/resources/svg/";
    private readonly LibraryService _library;
    private IMediaManager? _media;
    // Opening the player and its library can take a moment. It starts on a background thread at launch;
    // anything that needs it awaits this task instead of blocking the window from appearing.
    private readonly Task<IMediaManager> _mediaReady;
    /// <summary>Completes once the player is up (the splash screen waits for it).</summary>
    public Task MediaReady => _mediaReady;

    [ObservableProperty] private Track? _currentTrack;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private long _position;
    [ObservableProperty] private long _duration;
    [ObservableProperty] private bool _isShuffleEnabled;
    [ObservableProperty] private RepeatMode _repeatMode = RepeatMode.Off;
    [ObservableProperty] private string _formattedPosition = "0:00";
    [ObservableProperty] private string _formattedRemaining = "-0:00";
    [ObservableProperty] private bool _isCurrentLiked;
    [ObservableProperty] private bool _isRemoteMuted;
    /// <summary>0..1 while a track-change crossfade runs, -1 otherwise (drawn under the seek bar).</summary>
    [ObservableProperty] private double _crossfadeProgress = -1;
    /// <summary>Length of the crossfade that is running, in ms.</summary>
    [ObservableProperty] private long _activeCrossfadeMs;
    /// <summary>Half the crossfade setting in ms: the end-of-song zone where the old song fades out.</summary>
    [ObservableProperty] private long _crossfadeSettingMs;
    [ObservableProperty] private LyricsData? _currentLyrics;

    public ObservableCollection<Track> Queue { get; } = new();

    /// <summary>Raised when the user jumps to a new position, so the system media controls can move their seek bar.</summary>
    public event Action<long>? Seeked;

    private long _pendingSeekTargetMs = -1;
    private long _seekSuppressUntil = 0;

    public string PlayPauseIcon => Svg + (IsPlaying ? "xoeris_pause.svg" : "xoeris_play.svg");
    public string RepeatIcon => Svg + (RepeatMode == RepeatMode.RepeatOne ? "xoeris_repeat_one.svg" : "xoeris_repeat.svg");
    public string LikeIcon => Svg + (IsCurrentLiked ? "xoeris_heart_filled.svg" : "xoeris_heart.svg");
    public bool HasTrack => CurrentTrack != null;
    public Avalonia.Media.IBrush LikeBrush => IsCurrentLiked ? LikedBrush : UnlikedBrush;
    private static readonly Avalonia.Media.IBrush LikedBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#2F7BFF"));
    private static readonly Avalonia.Media.IBrush UnlikedBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#888899"));
    /// <summary>Seek-bar maximum; 1 while nothing is loaded so an empty bar sits at the start instead of looking full.</summary>
    public double SeekMaximum => Duration > 0 ? Duration : 1;

    private readonly AppSettings _settings;

    public PlayerViewModel(LibraryService library, AppSettings settings)
    {
        _library = library;
        _settings = settings;
        // Restore the shuffle / repeat of the context played last (the fields, so nothing is re-saved while starting up).
        var modes = settings.ModesFor(settings.PlayContext);
        _isShuffleEnabled = modes.Shuffle;
        _repeatMode = modes.Repeat;
        _crossfadeSettingMs = settings.CrossfadeSeconds * 500L; // the old song fades out over the last half
        _mediaReady = Task.Run(() =>
        {
            var appVersion = typeof(PlayerViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
            IMediaManager media = new MediaManager("com.xoeris.musify", appVersion, "musify");
            media.CrossfadeDuration = settings.CrossfadeSeconds;
            media.NormalizationEnabled = settings.NormalizationEnabled;
            media.MasterVolume = settings.EffectiveVolume;
            media.InAppVolume = settings.EffectiveInAppVolume;
            media.ShuffleEnabled = modes.Shuffle;
            media.Repeat = modes.Repeat;
            media.PlaybackStatusChanged += playing => Dispatcher.UIThread.Post(() => IsPlaying = playing);
            media.TrackChanged += track => Dispatcher.UIThread.Post(() => OnTrackChanged(track));
            media.CrossfadeProgress += (t, ms) => Dispatcher.UIThread.Post(() =>
            {
                CrossfadeProgress = t;
                if (ms > 0) ActiveCrossfadeMs = ms;
            });
            media.PositionChanged += pos => Dispatcher.UIThread.Post(() =>
            {
                if (_pendingSeekTargetMs >= 0)
                {
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (now < _seekSuppressUntil)
                    {
                        // Ignore stale events emitted before the player finishes seeking to target
                        if (Math.Abs(pos - _pendingSeekTargetMs) > 600) return;
                    }
                    _pendingSeekTargetMs = -1;
                }

                Position = pos;
                // While playing, save the spot every few seconds so even a crash or power cut resumes close to it.
                if (IsPlaying && DateTime.UtcNow - _lastSessionSave > SessionSaveInterval) SaveSession(pos);
                // The new song's real length arrives once the player has opened it; replace the library's estimate.
                if (Duration <= 0 && media.Duration > 0) Duration = media.Duration;
                UpdateTimes();
            });
            return media;
        });
        _mediaReady.ContinueWith(t => { if (t.IsCompletedSuccessfully) _media = t.Result; }, TaskScheduler.Default);
    }

    /// <summary>Runs <paramref name="action"/> on the media player once the player is up (immediately if it already is).</summary>
    public async void WithMedia(Action<IMediaManager> action)
    {
        try { action(await _mediaReady); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[Musify] media: " + ex.Message); }
    }

    public IReadOnlyList<Track> GetFullQueue() => _media?.Queue.ToList() ?? new List<Track>();

    public void ReplaceQueue(IReadOnlyList<Track> newQueue, Track? current)
    {
        if (_media == null || newQueue.Count == 0) return;
        _media.ReplaceQueue(newQueue, current);
        Queue.Clear();
        int idx = current != null ? _media.Queue.FindIndex(t => t.Path == current.Path) : -1;
        foreach (var t in _media.Queue.Skip(Math.Max(0, idx + 1)).Take(50))
            Queue.Add(t);
    }

    /// <summary>Something asked this device to play; the sync service then makes it the active device.</summary>
    public event Action? PlayRequested;

    public void SetRemoteMuted(bool muted)
    {
        if (IsRemoteMuted != muted)
            Dispatcher.UIThread.Post(() => IsRemoteMuted = muted);
        WithMedia(m => m.SetRemoteMuted(muted));
    }

    partial void OnDurationChanged(long value) => OnPropertyChanged(nameof(SeekMaximum));
    partial void OnIsPlayingChanged(bool value)
    {
        XIME.Media.Spectrum.Spectrum.Instance.IsPlaybackActive = value;
        OnPropertyChanged(nameof(PlayPauseIcon));
        if (!value) SaveSession(); // paused or stopped: keep the exact spot
    }
    partial void OnRepeatModeChanged(RepeatMode value) => OnPropertyChanged(nameof(RepeatIcon));
    partial void OnIsCurrentLikedChanged(bool value)
    {
        OnPropertyChanged(nameof(LikeIcon));
        OnPropertyChanged(nameof(LikeBrush));
    }
    partial void OnCurrentTrackChanged(Track? value)
    {
        OnPropertyChanged(nameof(HasTrack));
        LoadLyrics(value);
    }

    private CancellationTokenSource? _lyricsFetchCts;

    public void LoadLyrics(Track? track)
    {
        _lyricsFetchCts?.Cancel();
        _lyricsFetchCts = null;

        if (track == null)
        {
            CurrentLyrics = null;
            return;
        }

        string? rawLyrics = track.Lyrics;
        if (string.IsNullOrWhiteSpace(rawLyrics) && !string.IsNullOrEmpty(track.Path))
        {
            rawLyrics = LyricsData.TryFindLrcFile(track.Path);
            if (string.IsNullOrWhiteSpace(rawLyrics))
            {
                try
                {
                    using var tf = TagLib.File.Create(track.Path);
                    rawLyrics = tf.Tag?.Lyrics;
                    if (!string.IsNullOrWhiteSpace(rawLyrics)) track.Lyrics = rawLyrics;
                }
                catch { }
            }
        }
        CurrentLyrics = !string.IsNullOrWhiteSpace(rawLyrics) ? LyricsData.Parse(rawLyrics) : null;

        // Default Word-by-Word online retrieval (matches Musify Android's LyricsSystem):
        // if local lyrics are missing OR only line-synced, retrieve Word-by-Word Enhanced LRC asynchronously.
        if (!SmartLyricsRetriever.IsWordByWordLrc(rawLyrics) && !string.IsNullOrWhiteSpace(track.Title))
        {
            var cts = new CancellationTokenSource();
            _lyricsFetchCts = cts;
            var targetTrack = track;
            bool hadLocal = !string.IsNullOrWhiteSpace(rawLyrics);
            int durationSec = targetTrack.Duration > 0 ? (int)(targetTrack.Duration / 1000L) : 0;

            _ = Task.Run(async () =>
            {
                try
                {
                    var fetched = await SmartLyricsRetriever.FetchLyricsAsync(
                        targetTrack.Title, targetTrack.Artist, targetTrack.Album, durationSec, cts.Token);
                    if (cts.IsCancellationRequested || string.IsNullOrWhiteSpace(fetched)) return;
                    if (hadLocal && !SmartLyricsRetriever.IsWordByWordLrc(fetched)) return;

                    targetTrack.Lyrics = fetched;
                    // If a local sidecar .lrc cache exists with only line-synced lyrics, replace it with word-by-word lyrics
                    if (SmartLyricsRetriever.IsWordByWordLrc(fetched) && !string.IsNullOrEmpty(targetTrack.Path))
                    {
                        try
                        {
                            var lrcPath = System.IO.Path.ChangeExtension(targetTrack.Path, ".lrc");
                            if (!string.IsNullOrEmpty(lrcPath) && System.IO.File.Exists(lrcPath))
                                System.IO.File.WriteAllText(lrcPath, fetched);
                        }
                        catch { }
                    }
                    var parsed = LyricsData.Parse(fetched);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!cts.IsCancellationRequested && ReferenceEquals(CurrentTrack, targetTrack))
                            CurrentLyrics = parsed;
                    });
                }
                catch { }
            }, cts.Token);
        }
    }

    private async void OnTrackChanged(Track? track)
    {
        CurrentTrack = track;
        IsCurrentLiked = track?.IsLiked ?? false;
        // Reset the position first: lowering Duration below the old position would otherwise clamp the seek bar.
        Position = 0;
        Duration = _media is { Duration: > 0 } m ? m.Duration : track?.Duration ?? 0;
        UpdateTimes();

        Queue.Clear();
        if (_media != null) foreach (var t in _media.Queue.Skip(Math.Max(0, _media.CurrentIndex + 1)).Take(50)) Queue.Add(t);

        LoadLyrics(track);

        SaveSession();
        // The song restored from the last session isn't a new play; it counts once it is actually started.
        if (track != null && track.Path == _cuedPath) { _cuedPath = null; return; }
        if (track != null) await _library.RecordPlayAsync(track);
    }

    // ── Last session (resume where Musify was closed, like Musify Android) ──
    private static readonly TimeSpan SessionSaveInterval = TimeSpan.FromSeconds(5);
    private DateTime _lastSessionSave;
    private string? _cuedPath;

    /// <summary>Saves the queue, song and position to playback.json. Called on track change, pause, seek, every few
    /// seconds while playing, and on exit.</summary>
    public void SaveSession(long? positionMs = null)
    {
        var media = _media;
        if (media?.CurrentTrack == null) return;
        _lastSessionSave = DateTime.UtcNow;
        var session = new PlaybackSession
        {
            Queue = media.Queue.Select(t => t.Path).ToList(),
            CurrentPath = media.CurrentTrack.Path,
            PositionMs = Math.Max(0, positionMs ?? Position),
        };
        _ = Task.Run(() => { try { session.Save(); } catch { } });
    }

    /// <summary>After File -> Refresh: shows the playing song's re-read title, artist, cover and length.</summary>
    public async Task ReloadCurrentTrackAsync()
    {
        if (CurrentTrack is not { } playing) return;
        var byPath = (await _library.GetAllTracksAsync()).GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        if (_media is { } media)
        {
            var queue = media.Queue;
            for (int i = 0; i < queue.Count; i++)
                if (byPath.TryGetValue(queue[i].Path, out var q)) queue[i] = q; // same songs and order, fresh details
            for (int i = 0; i < Queue.Count; i++)
                if (byPath.TryGetValue(Queue[i].Path, out var q)) Queue[i] = q;
        }
        if (!byPath.TryGetValue(playing.Path, out var fresh)) return;
        CurrentTrack = fresh;
        IsCurrentLiked = fresh.IsLiked;
        if (_media is not { Duration: > 0 }) Duration = fresh.Duration; // the player's own length wins once it is known
        UpdateTimes();
    }

    /// <summary>Loads the last session's song and queue, paused at the saved position. Does nothing if something is
    /// already playing or the saved song is no longer in the library.</summary>
    public async Task RestoreSessionAsync(Task libraryReady)
    {
        try
        {
            var session = PlaybackSession.Load();
            if (session?.CurrentPath == null) return;
            var media = await _mediaReady;
            await libraryReady;
            var byPath = (await _library.GetAllTracksAsync()).GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            if (!byPath.TryGetValue(session.CurrentPath, out var current)) return;
            var queue = session.Queue.Select(p => byPath.GetValueOrDefault(p)).OfType<Track>().ToList();
            if (media.CurrentTrack != null) return; // the user already started something
            _cuedPath = current.Path;
            CurrentTrack = current;
            LoadLyrics(current);
            media.Cue(current, queue, session.PositionMs);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[Musify] restore session: " + ex.Message); }
    }

    private long _lastFormattedSec = -1;
    private long _lastFormattedDurSec = -1;

    private void UpdateTimes()
    {
        long posSec = Position / 1000;
        long durSec = Duration / 1000;
        if (posSec == _lastFormattedSec && durSec == _lastFormattedDurSec) return;
        _lastFormattedSec = posSec;
        _lastFormattedDurSec = durSec;
        var current = TimeSpan.FromSeconds(Math.Max(0, posSec));
        var remaining = TimeSpan.FromSeconds(Math.Max(0, durSec - posSec));
        FormattedPosition = $"{(int)current.TotalMinutes}:{current.Seconds:D2}";
        FormattedRemaining = $"-{(int)remaining.TotalMinutes}:{remaining.Seconds:D2}";
    }

    [RelayCommand]
    private void PlayPause()
    {
        if (CurrentTrack == null) return;
        bool playing = IsPlaying;
        if (!playing) PlayRequested?.Invoke();
        WithMedia(m => { if (playing) m.Pause(); else m.Resume(); });
    }

    /// <summary>Resumes if paused (used by the system media controls' separate Play button).</summary>
    public void Resume()
    {
        if (CurrentTrack == null) return;
        PlayRequested?.Invoke();
        if (!IsPlaying) WithMedia(m => m.Resume());
    }

    /// <summary>Pauses if playing (used by the system media controls' separate Pause button).</summary>
    public void Pause()
    {
        if (IsPlaying) WithMedia(m => m.Pause());
    }

    /// <summary>Stop (the Stop media key): pauses where the song is, like Pause.</summary>
    public void Stop() => Pause();

    [RelayCommand] private void Next() { PlayRequested?.Invoke(); WithMedia(m => m.Next()); }
    [RelayCommand] private void Previous() { PlayRequested?.Invoke(); WithMedia(m => m.Previous()); }

    [RelayCommand]
    private void ToggleShuffle()
    {
        IsShuffleEnabled = !IsShuffleEnabled;
        bool shuffle = IsShuffleEnabled;
        WithMedia(m => m.ShuffleEnabled = shuffle);
        SaveModes();
    }

    [RelayCommand]
    private void ToggleRepeat()
    {
        RepeatMode = RepeatMode switch
        {
            RepeatMode.Off => RepeatMode.RepeatAll,
            RepeatMode.RepeatAll => RepeatMode.RepeatOne,
            _ => RepeatMode.Off,
        };
        var mode = RepeatMode;
        WithMedia(m => m.Repeat = mode);
        SaveModes();
    }

    /// <summary>Where the current queue was started from (<see cref="PlayContexts"/>); shuffle and repeat belong to it.</summary>
    public string PlayContext => _settings.PlayContext;

    /// <summary>Stores the current shuffle / repeat as this context's own.</summary>
    private void SaveModes()
    {
        _settings.PlayModesByContext[_settings.PlayContext] = new PlayModes { Shuffle = IsShuffleEnabled, Repeat = RepeatMode };
        _settings.Save();
    }

    /// <summary>
    /// Makes <paramref name="context"/> current and shows its own shuffle / repeat, like Musify Android: every playlist, and
    /// the Library, remembers its own. Called when music starts from a context, and when a playlist is opened while nothing
    /// is playing (so its buttons show what it will use; browsing never changes music that is playing).
    /// </summary>
    public void SwitchContext(string context)
    {
        if (context == _settings.PlayContext) return;
        _settings.PlayContext = context;
        _settings.Save();
        var modes = _settings.ModesFor(context);
        IsShuffleEnabled = modes.Shuffle;
        RepeatMode = modes.Repeat;
        WithMedia(m => { m.ShuffleEnabled = modes.Shuffle; m.Repeat = modes.Repeat; });
    }

    [RelayCommand]
    private async Task ToggleLike()
    {
        if (CurrentTrack == null) return;
        await _library.ToggleLikeAsync(CurrentTrack);
        IsCurrentLiked = CurrentTrack.IsLiked;
    }

    public void SeekTo(long positionMs)
    {
        if (CurrentTrack == null || Duration <= 0) return;
        var target = Math.Clamp(positionMs, 0, Duration);
        _pendingSeekTargetMs = target;
        _seekSuppressUntil = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 0.75);
        Position = target;
        UpdateTimes();
        WithMedia(m => m.Position = target);
        Seeked?.Invoke(target);
        SaveSession(target);
    }

    /// <param name="playContext">Where the songs come from (<see cref="PlayContexts"/>); the Library when not given.</param>
    public void Play(Track track, IEnumerable<Track>? context = null, string? playContext = null)
    {
        _ = PlayLoggedAsync(track, context, playContext);
    }

    private async Task PlayLoggedAsync(Track track, IEnumerable<Track>? context, string? playContext)
    {
        try { await PlayAsync(track, context, playContext); }
        catch (Exception ex)
        {
            // Fire-and-forget would swallow this; keep a trace so a silent "play does nothing" can be diagnosed.
            try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("HOME") is { } h ? Path.Combine(h, ".local/share/Musify/x") : "/tmp/x")!, "play-errors.log"), $"{DateTime.Now:s} {track.Path}\n{ex}\n"); } catch { }
        }
    }

    public async Task PlayAsync(Track track, IEnumerable<Track>? context = null, string? playContext = null)
    {
        PlayRequested?.Invoke();
        var list = context?.ToList();

        // If the requested track (or any track in the queue) was replaced on disk, resolve live tracks by Title + Artist
        // before handing them to the player so playback never gets stuck on a missing path.
        var target = track;
        bool targetMissing = string.IsNullOrWhiteSpace(target.Path) || !File.Exists(target.Path);
        bool anyListMissing = list != null && list.Any(t => string.IsNullOrWhiteSpace(t.Path) || !File.Exists(t.Path));
        if (targetMissing || anyListMissing)
        {
            var live = (await _library.GetAllTracksAsync())
                .Where(t => !string.IsNullOrWhiteSpace(t.Path) && File.Exists(t.Path))
                .ToList();

            if (targetMissing)
            {
                var resolved = LibraryService.FindBestReplacement(target, live);
                if (resolved == null) return;
                target = resolved;
            }

            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var item = list[i];
                    if (string.Equals(item.Id, track.Id, StringComparison.Ordinal) ||
                        string.Equals(item.Path, track.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        list[i] = target;
                    }
                    else if (string.IsNullOrWhiteSpace(item.Path) || !File.Exists(item.Path))
                    {
                        if (LibraryService.FindBestReplacement(item, live) is { } rep)
                            list[i] = rep;
                    }
                }
            }
        }

        var media = await _mediaReady;
        string selectedContext = playContext ?? PlayContexts.Library;
        if (selectedContext != _settings.PlayContext)
        {
            _settings.PlayContext = selectedContext;
            _settings.Save();
        }
        var modes = _settings.ModesFor(selectedContext);
        IsShuffleEnabled = modes.Shuffle;
        RepeatMode = modes.Repeat;
        media.ShuffleEnabled = modes.Shuffle;
        media.Repeat = modes.Repeat;
        media.Play(target, list);
    }

    public async Task PauseAsync() => (await _mediaReady).Pause();
    public async Task ResumeAsync() { PlayRequested?.Invoke(); (await _mediaReady).Resume(); }
    public async Task StopAsync() => (await _mediaReady).Stop();
    public async Task NextAsync() { PlayRequested?.Invoke(); (await _mediaReady).Next(); }
    public async Task PreviousAsync() { PlayRequested?.Invoke(); (await _mediaReady).Previous(); }

    public async Task SetVolumeAsync(int volume)
    {
        _settings.Volume = Math.Clamp(volume, 0, 200);
        _settings.Save();
        (await _mediaReady).MasterVolume = _settings.EffectiveVolume;
    }

    public async Task SetInAppVolumeAsync(int volume)
    {
        _settings.InAppVolume = Math.Clamp(volume, 0, 100);
        _settings.Save();
        (await _mediaReady).InAppVolume = _settings.EffectiveInAppVolume;
    }

    public async Task SetShuffleAsync(bool enabled)
    {
        IsShuffleEnabled = enabled;
        (await _mediaReady).ShuffleEnabled = enabled;
        SaveModes();
    }

    public async Task SetRepeatAsync(RepeatMode mode)
    {
        RepeatMode = mode;
        (await _mediaReady).Repeat = mode;
        SaveModes();
    }

    public async Task EnqueueAsync(Track track)
    {
        var media = await _mediaReady;
        if (CurrentTrack == null)
        {
            media.Play(track, new[] { track });
            return;
        }
        media.Queue.Add(track);
        var tail = media.Queue.Skip(Math.Max(0, media.CurrentIndex + 1)).Take(50).ToList();
        Queue.Clear();
        foreach (var queued in tail) Queue.Add(queued);
    }

    /// <summary>Jumps to a song from the current queue, keeping the queue.</summary>
    public void PlayFromQueue(Track track) => WithMedia(m => m.Play(track, m.Queue.ToList()));

    /// <summary>Appends a song to the end of the current queue (right-click -&gt; Add to queue).
    /// Starts playing it when nothing is loaded yet.</summary>
    public void Enqueue(Track track)
    {
        if (CurrentTrack == null) { Play(track, new[] { track }); return; }
        WithMedia(m =>
        {
            m.Queue.Add(track);
            var tail = m.Queue.Skip(Math.Max(0, m.CurrentIndex + 1)).Take(50).ToList();
            Dispatcher.UIThread.Post(() => { Queue.Clear(); foreach (var t in tail) Queue.Add(t); });
        });
    }

    /// <summary>Queues a song right after the current one (right-click -&gt; Play next).
    /// Starts playing it when nothing is loaded yet.</summary>
    public void PlayNext(Track track)
    {
        if (CurrentTrack == null) { Play(track, new[] { track }); return; }
        WithMedia(m =>
        {
            m.Queue.Insert(Math.Clamp(m.CurrentIndex + 1, 0, m.Queue.Count), track);
            var tail = m.Queue.Skip(Math.Max(0, m.CurrentIndex + 1)).Take(50).ToList();
            Dispatcher.UIThread.Post(() => { Queue.Clear(); foreach (var t in tail) Queue.Add(t); });
        });
    }
}
