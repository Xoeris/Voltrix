using System.Globalization;
using Musify.Core;
using XIME.Core.Data;
using XIME.Core.Models;
using XIME.Media;

namespace Musify.Cli;

/// <summary>Runs Musify's library and LibVLC player without initializing Avalonia or requiring a display server.</summary>
internal sealed class HeadlessMusifyServer : IDisposable
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly MusifyDbContext _db = new();
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly Timer _saveTimer;
    private DateTime _lastTrackRecord = DateTime.MinValue;

    public LibraryService Library { get; }
    public IMediaManager Player { get; }

    private HeadlessMusifyServer()
    {
        Library = new LibraryService(_db, _settings);
        Library.WarmUpAsync().GetAwaiter().GetResult();
        var appVersion = typeof(HeadlessMusifyServer).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        Player = new MediaManager("com.xoeris.musify", appVersion, "musify")
        {
            CrossfadeDuration = _settings.CrossfadeSeconds,
            NormalizationEnabled = _settings.NormalizationEnabled,
            MasterVolume = _settings.EffectiveVolume,
            InAppVolume = _settings.EffectiveInAppVolume,
            ShuffleEnabled = _settings.ModesFor(_settings.PlayContext).Shuffle,
            Repeat = _settings.ModesFor(_settings.PlayContext).Repeat,
        };
        Player.TrackChanged += OnTrackChanged;
        Player.PositionChanged += _ => SaveSessionIfDue();
        RestoreSession();
        _saveTimer = new Timer(_ => SaveSessionIfDue(force: true), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public static async Task<HeadlessMusifyServer> StartAsync()
    {
        var server = new HeadlessMusifyServer();
        await server.Library.WarmUpAsync();
        return server;
    }

    public async Task<SingleInstance.CommandResponse> ExecuteAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            return Ok("Headless Musify player ready. Commands: play, status, pause, resume, stop, next, previous, seek, volume, shuffle, repeat, queue, search.");

        await _commandLock.WaitAsync();
        try
        {
            string verb = args[0].ToLowerInvariant();
            string tail = string.Join(' ', args.Skip(1));
            switch (verb)
            {
                case "__show": return Fail("Musify is running headlessly; start a graphical session to open its window.");
                case "status":
                    return Ok(Player.CurrentTrack is { } now
                        ? $"{(Player.IsPlaying ? "Playing" : "Paused")}: {now.Artist} — {now.Title}\nPosition: {FormatTime(Player.Position)} / {FormatTime(Player.Duration)}\nVolume: {_settings.Volume}%\nIn-app volume: {_settings.EffectiveInAppVolume}%"
                        : "Nothing is playing.");
                case "play":
                    if (args.Length >= 3 && args[1].Equals("playlist", StringComparison.OrdinalIgnoreCase))
                        return await PlayPlaylistAsync(string.Join(' ', args.Skip(2)));
                    if (string.IsNullOrWhiteSpace(tail)) return Fail("Usage: musify play \"artist,title\" (or a title/path)");
                    var matches = await ResolveTracksAsync(tail);
                    if (matches.Count == 0) return Fail($"No track matched '{tail}'. Try: musify search \"{tail}\"");
                    if (matches.Count > 1 && Score(matches[0], tail) == Score(matches[1], tail))
                        return Fail("Several tracks matched. Be more specific:\n" + FormatTracks(matches.Take(10)));
                    var all = await Library.GetAllTracksAsync();
                    ApplyLibraryModes();
                    Player.Play(matches[0], all);
                    return Ok($"Playing {matches[0].Artist} — {matches[0].Title}");
                case "pause": case "playback" when tail.Equals("pause", StringComparison.OrdinalIgnoreCase):
                    Player.Pause(); return Ok("Paused.");
                case "resume": case "playback" when tail.Equals("resume", StringComparison.OrdinalIgnoreCase):
                    Player.Resume(); return Ok("Resumed.");
                case "stop": Player.Stop(); SaveSession(force: true); return Ok("Stopped.");
                case "next": Player.Next(); return Ok("Skipped to the next track.");
                case "previous": case "prev": Player.Previous(); return Ok("Returned to the previous track.");
                case "seek":
                    if (!TryParseTime(tail, out long seekMs)) return Fail("Usage: musify seek <seconds|mm:ss|hh:mm:ss>");
                    Player.Position = Math.Clamp(seekMs, 0, Math.Max(0, Player.Duration));
                    SaveSession(force: true);
                    return Ok($"Seeked to {FormatTime(Player.Position)}.");
                case "volume":
                    if (!int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out int volume) || volume is < 0 or > 200)
                        return Fail("Usage: musify volume <0-200>");
                    _settings.Volume = volume; _settings.Save(); Player.MasterVolume = _settings.EffectiveVolume;
                    return Ok($"Volume set to {volume}%.");
                case "in-app-volume": case "app-volume":
                    if (!int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out int inAppVolume) || inAppVolume is < 0 or > 100)
                        return Fail("Usage: musify in-app-volume <0-100>");
                    _settings.InAppVolume = inAppVolume; _settings.Save(); Player.InAppVolume = _settings.EffectiveInAppVolume;
                    return Ok($"In-app volume set to {inAppVolume}%.");
                case "shuffle":
                    bool shuffle = tail.ToLowerInvariant() switch { "on" or "true" or "1" => true, "off" or "false" or "0" => false, "" or "toggle" => !Player.ShuffleEnabled, _ => throw new ArgumentException("Usage: musify shuffle [on|off|toggle]") };
                    Player.ShuffleEnabled = shuffle; SaveModes();
                    return Ok($"Shuffle {(shuffle ? "on" : "off")}.");
                case "repeat":
                    RepeatMode repeat = tail.ToLowerInvariant() switch { "off" => RepeatMode.Off, "all" or "on" => RepeatMode.RepeatAll, "one" => RepeatMode.RepeatOne, _ => (RepeatMode)(-1) };
                    if ((int)repeat < 0) return Fail("Usage: musify repeat <off|all|one>");
                    Player.Repeat = repeat; SaveModes(); return Ok($"Repeat {tail.ToLowerInvariant()}.");
                case "search":
                    var found = await SearchAsync(tail);
                    return Ok(found.Count == 0 ? "No matching tracks." : FormatTracks(found.Take(30)));
                case "queue":
                    if (args.Length > 1 && args[1].Equals("add", StringComparison.OrdinalIgnoreCase))
                    {
                        string query = string.Join(' ', args.Skip(2));
                        var queued = await ResolveTracksAsync(query);
                        if (queued.Count == 0) return Fail($"No track matched '{query}'.");
                        Player.Queue.Add(queued[0]); SaveSession(force: true);
                        return Ok($"Queued {queued[0].Artist} — {queued[0].Title}");
                    }
                    return Ok(Player.Queue.Count == 0 ? "Queue is empty." : FormatTracks(Player.Queue));
                case "scan":
                    int added = await Library.InitializeAndSyncAsync();
                    string suffix = added == 1 ? "" : "s";
                    return Ok($"Library scan complete. Added {added} track{suffix}.");
                case "like":
                    if (Player.CurrentTrack == null) return Fail("No current track to like.");
                    bool liked = !Player.CurrentTrack.IsLiked;
                    await Library.ToggleLikeAsync(Player.CurrentTrack);
                    return Ok(liked ? "Track liked." : "Track unliked.");
                default: return Fail($"Command '{verb}' is unavailable in headless mode. Playback, status, search, queue, scan and like are supported.");
            }
        }
        catch (ArgumentException ex) { return Fail(ex.Message); }
        catch (Exception ex) { return Fail(ex.Message); }
        finally { _commandLock.Release(); }
    }

    private void ApplyLibraryModes()
    {
        _settings.PlayContext = PlayContexts.Library;
        var modes = _settings.ModesFor(PlayContexts.Library);
        Player.ShuffleEnabled = modes.Shuffle;
        Player.Repeat = modes.Repeat;
        SaveModes();
    }

    private async Task<SingleInstance.CommandResponse> PlayPlaylistAsync(string name)
    {
        var lists = await Library.GetPlaylistsAsync();
        var playlist = lists.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (playlist == null) return Fail($"Playlist not found: {name}");
        if (playlist.Tracks.Count == 0) return Fail($"Playlist '{playlist.Name}' is empty.");
        _settings.PlayContext = PlayContexts.ForPlaylist(playlist.Id);
        var modes = _settings.ModesFor(_settings.PlayContext);
        Player.ShuffleEnabled = modes.Shuffle; Player.Repeat = modes.Repeat;
        SaveModes();
        Player.Play(playlist.Tracks[0], playlist.Tracks);
        return Ok($"Playing playlist '{playlist.Name}' ({playlist.Tracks.Count} tracks).");
    }

    private async Task<List<Track>> ResolveTracksAsync(string query)
    {
        if (File.Exists(query))
        {
            string path = Path.GetFullPath(query);
            var metadata = new MetadataService().ExtractMetadata(path);
            await Library.AddTrackAsync(metadata);
            return new List<Track> { metadata };
        }
        var all = await Library.GetAllTracksAsync();
        var fields = query.Split(',', 2, StringSplitOptions.TrimEntries);
        string artist = fields.Length == 2 ? fields[0] : "";
        string title = fields.Length == 2 ? fields[1] : fields[0];
        return all.Where(t => t.Title.Contains(title, StringComparison.OrdinalIgnoreCase) &&
                              (artist.Length == 0 || t.Artist.Contains(artist, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(t => Score(t, query)).ThenBy(t => t.Title).ToList();
    }

    private async Task<List<Track>> SearchAsync(string query)
    {
        var all = await Library.GetAllTracksAsync();
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return all.Where(t => terms.All(term => t.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                                t.Artist.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                                t.Album.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(t => t.Title).ToList();
    }

    private void OnTrackChanged(Track? track)
    {
        SaveSession(force: true);
        if (track != null) _ = Library.RecordPlayAsync(track);
    }

    private void RestoreSession()
    {
        try
        {
            var session = PlaybackSession.Load();
            if (session?.CurrentPath == null) return;
            var tracks = Library.GetAllTracksAsync().GetAwaiter().GetResult();
            var current = tracks.FirstOrDefault(t => t.Path.Equals(session.CurrentPath, StringComparison.OrdinalIgnoreCase));
            if (current == null) return;
            var queue = session.Queue.Select(path => tracks.FirstOrDefault(t => t.Path.Equals(path, StringComparison.OrdinalIgnoreCase))).OfType<Track>().ToList();
            Player.Cue(current, queue, session.PositionMs);
        }
        catch { }
    }

    private void SaveModes()
    {
        _settings.PlayModesByContext[_settings.PlayContext] = new PlayModes { Shuffle = Player.ShuffleEnabled, Repeat = Player.Repeat };
        _settings.Save();
    }

    private void SaveSessionIfDue(bool force = false)
    {
        if (Player.CurrentTrack == null || (!force && DateTime.UtcNow - _lastTrackRecord < TimeSpan.FromSeconds(5))) return;
        SaveSession(force: true);
    }

    private void SaveSession(bool force)
    {
        if (Player.CurrentTrack == null) return;
        if (!force && DateTime.UtcNow - _lastTrackRecord < TimeSpan.FromSeconds(5)) return;
        _lastTrackRecord = DateTime.UtcNow;
        new PlaybackSession
        {
            Queue = Player.Queue.Select(t => t.Path).ToList(),
            CurrentPath = Player.CurrentTrack.Path,
            PositionMs = Math.Max(0, Player.Position),
        }.Save();
    }

    private static int Score(Track track, string query)
    {
        var fields = query.Split(',', 2, StringSplitOptions.TrimEntries);
        string artist = fields.Length == 2 ? fields[0] : "";
        string title = fields.Length == 2 ? fields[1] : fields[0];
        return (track.Title.Equals(title, StringComparison.OrdinalIgnoreCase) ? 4 : 0) +
               (track.Artist.Equals(artist, StringComparison.OrdinalIgnoreCase) ? 4 : 0);
    }

    private static string FormatTracks(IEnumerable<Track> tracks) => string.Join(Environment.NewLine, tracks.Select(t => $"{t.Artist} — {t.Title} [{t.FormattedDuration}]"));
    private static string FormatTime(long milliseconds) => TimeSpan.FromMilliseconds(Math.Max(0, milliseconds)).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
    private static bool TryParseTime(string value, out long milliseconds)
    {
        if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var time)) { milliseconds = Math.Max(0, (long)time.TotalMilliseconds); return true; }
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0) { milliseconds = (long)(seconds * 1000); return true; }
        milliseconds = 0; return false;
    }

    private static SingleInstance.CommandResponse Ok(string message) => new(true, message);
    private static SingleInstance.CommandResponse Fail(string message) => new(false, message);
    public void Dispose() { _saveTimer.Dispose(); SaveSession(force: true); (Player as IDisposable)?.Dispose(); _db.Dispose(); _commandLock.Dispose(); }
}
