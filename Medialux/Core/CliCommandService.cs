using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Medialux.ViewModels;
using XIME.Core.Models;
using XIME.Media;

namespace Medialux.Core;

public sealed class CliCommandService
{
    private readonly LibraryService _library;
    private readonly PlayerViewModel _player;
    private readonly PlaylistsViewModel _playlists;
    private readonly AppSettings _settings;

    public CliCommandService(LibraryService library, PlayerViewModel player, PlaylistsViewModel playlists, AppSettings settings)
    {
        _library = library;
        _player = player;
        _playlists = playlists;
        _settings = settings;
    }

    public async Task<SingleInstance.CommandResponse> ExecuteAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            return Ok(Help);

        string verb = args[0].ToLowerInvariant();
        string tail = string.Join(' ', args.Skip(1));
        await App.LibraryWarmUp;

        switch (verb)
        {
            case "status":
                return Ok(_player.CurrentTrack is { } current
                    ? $"{( _player.IsPlaying ? "Playing" : "Paused")}: {current.Artist} — {current.Title}\nPosition: {TimeSpan.FromMilliseconds(_player.Position):hh\\:mm\\:ss} / {TimeSpan.FromMilliseconds(_player.Duration):hh\\:mm\\:ss}\nVolume: {_settings.Volume}%\nIn-app volume: {_settings.EffectiveInAppVolume}%"
                    : "Nothing is playing.");

            case "search":
            {
                if (string.IsNullOrWhiteSpace(tail)) return Fail("Usage: medialux search <terms>");
                var matches = await SearchTracksAsync(tail);
                return Ok(matches.Count == 0 ? "No matching tracks." : FormatTracks(matches.Take(30)));
            }

            case "play":
            {
                if (args.Length >= 3 && args[1].Equals("playlist", StringComparison.OrdinalIgnoreCase))
                    return await PlayPlaylistAsync(string.Join(' ', args.Skip(2)));
                if (string.IsNullOrWhiteSpace(tail)) return Fail("Usage: medialux play \"artist,title\" (or a title/path)");
                var tracks = await ResolveTracksAsync(tail);
                if (tracks.Count == 0) return Fail($"No track matched '{tail}'. Try: medialux search \"{tail}\"");
                var chosen = tracks[0];
                if (tracks.Count > 1 && Score(tracks[0], tail) == Score(tracks[1], tail))
                    return Fail("Several tracks matched. Be more specific:\n" + FormatTracks(tracks.Take(10)));
                var all = await _library.GetAllTracksAsync();
                await _player.PlayAsync(chosen, all, PlayContexts.Library);
                return Ok($"Playing {chosen.Artist} — {chosen.Title}");
            }

            case "pause": await _player.PauseAsync(); return Ok("Paused.");
            case "resume": await _player.ResumeAsync(); return Ok("Resumed.");
            case "playback":
                if (tail.Equals("pause", StringComparison.OrdinalIgnoreCase)) { await _player.PauseAsync(); return Ok("Paused."); }
                if (tail.Equals("resume", StringComparison.OrdinalIgnoreCase)) { await _player.ResumeAsync(); return Ok("Resumed."); }
                return Fail("Usage: medialux playback <pause|resume>");
            case "stop": await _player.StopAsync(); return Ok("Stopped.");
            case "next": await _player.NextAsync(); return Ok("Skipped to the next track.");
            case "previous": case "prev": await _player.PreviousAsync(); return Ok("Returned to the previous track.");

            case "seek":
                if (!TryParseTime(tail, out var seekMs)) return Fail("Usage: medialux seek <seconds|mm:ss|hh:mm:ss>");
                _player.SeekTo(seekMs);
                return Ok($"Seeked to {TimeSpan.FromMilliseconds(seekMs).ToString(@"hh\\:mm\\:ss", CultureInfo.InvariantCulture)}.");

            case "volume":
                if (!int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out int volume) || volume is < 0 or > 200)
                    return Fail("Usage: medialux volume <0-200>");
                await _player.SetVolumeAsync(volume);
                return Ok($"Volume set to {volume}%.");

            case "in-app-volume": case "app-volume":
                if (!int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out int inAppVolume) || inAppVolume is < 0 or > 100)
                    return Fail("Usage: medialux in-app-volume <0-100>");
                await _player.SetInAppVolumeAsync(inAppVolume);
                return Ok($"In-app volume set to {inAppVolume}%.");

            case "shuffle":
            {
                bool enabled = tail.ToLowerInvariant() switch
                {
                    "on" or "true" or "1" => true,
                    "off" or "false" or "0" => false,
                    "" or "toggle" => !_player.IsShuffleEnabled,
                    _ => _player.IsShuffleEnabled
                };
                if (tail.Length > 0 && tail.ToLowerInvariant() is not ("on" or "true" or "1" or "off" or "false" or "0" or "toggle"))
                    return Fail("Usage: medialux shuffle [on|off|toggle]");
                await _player.SetShuffleAsync(enabled);
                return Ok($"Shuffle {(enabled ? "on" : "off")}.");
            }

            case "repeat":
            {
                RepeatMode mode = tail.ToLowerInvariant() switch
                {
                    "off" => RepeatMode.Off,
                    "all" or "on" => RepeatMode.RepeatAll,
                    "one" => RepeatMode.RepeatOne,
                    _ => (RepeatMode)(-1)
                };
                if ((int)mode < 0) return Fail("Usage: medialux repeat <off|all|one>");
                await _player.SetRepeatAsync(mode);
                return Ok($"Repeat {tail.ToLowerInvariant()}.");
            }

            case "like":
                if (_player.CurrentTrack == null) return Fail("No current track to like.");
                bool liked = !_player.CurrentTrack.IsLiked;
                await _library.ToggleLikeAsync(_player.CurrentTrack);
                return Ok(liked ? "Track liked." : "Track unliked.");

            case "queue":
                if (args.Length > 1 && args[1].Equals("add", StringComparison.OrdinalIgnoreCase))
                {
                    string query = string.Join(' ', args.Skip(2));
                    if (query.Length == 0) return Fail("Usage: medialux queue add \"artist,title\"");
                    var matches = await ResolveTracksAsync(query);
                    if (matches.Count == 0) return Fail($"No track matched '{query}'.");
                    if (matches.Count > 1 && Score(matches[0], query) == Score(matches[1], query)) return Fail("Several tracks matched:\n" + FormatTracks(matches.Take(10)));
                    await _player.EnqueueAsync(matches[0]);
                    return Ok($"Queued {matches[0].Artist} — {matches[0].Title}");
                }
                return Ok(_player.Queue.Count == 0 ? "Queue is empty." : FormatTracks(_player.Queue));

            case "scan":
            {
                int added = await _library.InitializeAndSyncAsync();
                string suffix = added == 1 ? "" : "s";
                return Ok($"Library scan complete. Added {added} track{suffix}.");
            }

            case "refresh":
            {
                var refreshed = await _library.RefreshAllAsync();
                return Ok($"Library refreshed: {refreshed.Updated} updated, {refreshed.Added} added, {refreshed.Missing} missing.");
            }

            case "folders":
                return Ok(_settings.MusicFolders.Count == 0 ? "No additional music folders configured." : string.Join(Environment.NewLine, _settings.MusicFolders));

            case "folder":
                return await HandleFolderAsync(args);

            case "playlists": case "playlist":
                return await HandlePlaylistAsync(args);

            default:
                return Fail($"Unknown Medialux command: {args[0]}\n\n{Help}");
        }
    }

    private async Task<SingleInstance.CommandResponse> HandleFolderAsync(string[] args)
    {
        if (args.Length < 2 || args[1].Equals("list", StringComparison.OrdinalIgnoreCase))
            return Ok(_settings.MusicFolders.Count == 0 ? "No additional music folders configured." : string.Join(Environment.NewLine, _settings.MusicFolders));
        if (args.Length < 3) return Fail("Usage: medialux folder add|remove <path>");
        string path = Path.GetFullPath(string.Join(' ', args.Skip(2)));
        if (args[1].Equals("add", StringComparison.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(path)) return Fail($"Folder does not exist: {path}");
            if (!_settings.MusicFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) _settings.MusicFolders.Add(path);
            _settings.Save();
            int added = await _library.InitializeAndSyncAsync();
            return Ok($"Added folder and scanned it. {added} new tracks.");
        }
        if (args[1].Equals("remove", StringComparison.OrdinalIgnoreCase))
        {
            int removed = _settings.MusicFolders.RemoveAll(folder => string.Equals(Path.GetFullPath(folder), path, StringComparison.OrdinalIgnoreCase));
            _settings.Save();
            return Ok(removed == 0 ? "Folder was not configured." : "Removed folder from the scan list.");
        }
        return Fail("Usage: medialux folder add|remove <path>");
    }

    private async Task<SingleInstance.CommandResponse> HandlePlaylistAsync(string[] args)
    {
        if (args.Length == 1 || args[1].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            var lists = await _library.GetPlaylistsAsync();
            return Ok(lists.Count == 0 ? "No playlists." : string.Join(Environment.NewLine, lists.Select(p => $"{p.Name} ({p.TrackCount} tracks) [id:{p.Id}]")));
        }
        string action = args[1].ToLowerInvariant();
        string rest = string.Join(' ', args.Skip(2));
        if (action == "play")
        {
            if (args.Length < 3) return Fail("Usage: medialux playlist play <name>");
            var lists = await _library.GetPlaylistsAsync();
            var target = FindPlaylist(lists, rest);
            return target == null ? Fail($"Playlist not found: {rest}") : await PlayPlaylistAsync(target.Name);
        }
        if (action == "create")
        {
            if (string.IsNullOrWhiteSpace(rest)) return Fail("Usage: medialux playlist create <name>");
            var created = await _library.AddPlaylistAsync(rest, null, Array.Empty<Track>());
            return Ok($"Created playlist '{created.Name}'.");
        }
        if ((action is "rename" or "delete") && args.Length >= 3)
        {
            string oldName = args[2];
            var lists = await _library.GetPlaylistsAsync();
            var target = FindPlaylist(lists, oldName);
            if (target == null) return Fail($"Playlist not found: {oldName}");
            if (action == "delete")
            {
                await _library.DeletePlaylistAsync(target.Id);
                _settings.ForgetContext(PlayContexts.ForPlaylist(target.Id));
                return Ok($"Deleted playlist '{target.Name}'.");
            }
            if (args.Length < 4) return Fail("Usage: medialux playlist rename <current-name> <new-name>");
            return await _library.RenamePlaylistAsync(target.Id, string.Join(' ', args.Skip(3)))
                ? Ok($"Renamed playlist '{target.Name}'.") : Fail("Could not rename playlist.");
        }
        if (action == "add" && args.Length >= 4)
        {
            var lists = await _library.GetPlaylistsAsync();
            var target = FindPlaylist(lists, args[2]);
            if (target == null) return Fail($"Playlist not found: {args[2]}");
            string query = string.Join(' ', args.Skip(3));
            var matches = await ResolveTracksAsync(query);
            if (matches.Count == 0) return Fail($"No track matched '{query}'.");
            return await _library.AddTrackToPlaylistAsync(target.Id, matches[0])
                ? Ok($"Added {matches[0].Artist} — {matches[0].Title} to '{target.Name}'.")
                : Fail("Track is already in that playlist.");
        }
        if (action == "import" && args.Length == 3)
            return Ok(await _playlists.ImportAsync(args[2]));
        if (action == "export")
        {
            string path = args.Length >= 3 ? string.Join(' ', args.Skip(2)) : Path.Combine(Environment.CurrentDirectory, "Medialux-playlists.xmpx");
            await _playlists.LoadAsync();
            return Ok(await _playlists.ExportAllAsync(path));
        }
        return Fail("Usage: medialux playlist list|play|create|rename|delete|add|import|export ...");
    }

    private async Task<SingleInstance.CommandResponse> PlayPlaylistAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Fail("Usage: medialux play playlist <name>");
        var lists = await _library.GetPlaylistsAsync();
        var playlist = FindPlaylist(lists, name);
        if (playlist == null) return Fail($"Playlist not found: {name}");
        if (playlist.Tracks.Count == 0) return Fail($"Playlist '{playlist.Name}' is empty.");
        await _player.PlayAsync(playlist.Tracks[0], playlist.Tracks, PlayContexts.ForPlaylist(playlist.Id));
        return Ok($"Playing playlist '{playlist.Name}' ({playlist.Tracks.Count} tracks).");
    }

    private async Task<List<Track>> ResolveTracksAsync(string query)
    {
        if (File.Exists(query))
        {
            string full = Path.GetFullPath(query);
            var known = await _library.GetAllTracksAsync();
            var existing = known.FirstOrDefault(t => string.Equals(t.Path, full, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return new List<Track> { existing };
            try
            {
                var metadata = new MetadataService().ExtractMetadata(full);
                await _library.AddTrackAsync(metadata);
                return new List<Track> { metadata };
            }
            catch { return new List<Track>(); }
        }
        var all = await _library.GetAllTracksAsync();
        var fields = query.Split(',', 2, StringSplitOptions.TrimEntries);
        string artist = fields.Length == 2 ? fields[0] : "";
        string title = fields.Length == 2 ? fields[1] : fields[0];
        return all.Where(t =>
                (string.IsNullOrWhiteSpace(title) || t.Title.Contains(title, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(artist) || t.Artist.Contains(artist, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(t => Score(t, query)).ThenBy(t => t.Title).ToList();
    }

    private async Task<List<Track>> SearchTracksAsync(string query)
    {
        var all = await _library.GetAllTracksAsync();
        string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return all.Where(t => terms.All(term =>
            t.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            t.Artist.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            t.Album.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            t.Path.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(t => t.Title).ToList();
    }

    private static int Score(Track track, string query)
    {
        var fields = query.Split(',', 2, StringSplitOptions.TrimEntries);
        string title = fields.Length == 2 ? fields[1] : fields[0];
        string artist = fields.Length == 2 ? fields[0] : "";
        int score = 0;
        if (track.Title.Equals(title, StringComparison.OrdinalIgnoreCase)) score += 4;
        if (track.Title.StartsWith(title, StringComparison.OrdinalIgnoreCase)) score += 2;
        if (artist.Length > 0 && track.Artist.Equals(artist, StringComparison.OrdinalIgnoreCase)) score += 4;
        if (artist.Length > 0 && track.Artist.StartsWith(artist, StringComparison.OrdinalIgnoreCase)) score += 2;
        return score;
    }

    private static Playlist? FindPlaylist(IEnumerable<Playlist> playlists, string name) =>
        playlists.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
        playlists.FirstOrDefault(p => p.Name.Contains(name, StringComparison.OrdinalIgnoreCase));

    private static string FormatTracks(IEnumerable<Track> tracks) => string.Join(Environment.NewLine,
        tracks.Select(t => $"{t.Artist} — {t.Title} [{t.FormattedDuration}]{(t.IsLiked ? " ♥" : "")}"));

    private static bool TryParseTime(string value, out long milliseconds)
    {
        if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var time))
        {
            milliseconds = Math.Max(0, (long)time.TotalMilliseconds);
            return true;
        }
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
        {
            milliseconds = (long)(seconds * 1000);
            return true;
        }
        milliseconds = 0;
        return false;
    }

    private static SingleInstance.CommandResponse Ok(string message) => new(true, message);
    private static SingleInstance.CommandResponse Fail(string message) => new(false, message);

    private const string Help = "Usage: medialux <command>\n  play \"artist,title\" | play playlist <name> | play <file>\n  pause | resume | playback pause|resume | stop | next | previous | status\n  search <terms> | queue [add \"artist,title\"] | seek <seconds|mm:ss> | volume <0-200> | in-app-volume <0-100>\n  shuffle [on|off|toggle] | repeat <off|all|one> | like\n  scan | refresh | folders | folder add|remove <path>\n  playlist list|create|rename|delete|add|import|export ...";
}
