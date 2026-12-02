using Microsoft.EntityFrameworkCore;
using XIME.Core.Data;
using XIME.Core.Models;
using XIME.Media;

namespace Musify.Core;

public class LibraryService
{
    private readonly MusifyDbContext _db;
    private readonly AppSettings _settings;
    private readonly LibraryScanner _scanner = new();
    // One DbContext is shared by the whole app; EF Core contexts are not thread-safe, so every call goes through this gate.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public event Action? LibraryChanged;

    public LibraryService(MusifyDbContext db, AppSettings settings)
    {
        _db = db;
        _settings = settings;
    }

    /// <summary>Creates the database and builds EF's model on a background thread so the first real query is fast.</summary>
    public Task WarmUpAsync() => Query(db => db.Tracks.AnyAsync());

    /// <summary>Creates the database if needed, scans the default music folders plus the user's folders, and adds new tracks.</summary>
    public Task<int> InitializeAndSyncAsync() => Task.Run(InitializeAndSyncCoreAsync);

    private async Task<int> InitializeAndSyncCoreAsync()
    {
        var scanned = await Task.Run(() => _scanner.ScanAsync(_settings.MusicFolders));
        var scannedByPath = scanned.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        int added;
        await _gate.WaitAsync();
        try
        {
            await _db.Database.EnsureCreatedAsync();
            var existing = await _db.Tracks.ToListAsync();
            var existingByPath = existing.Where(t => !string.IsNullOrEmpty(t.Path))
                .GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            bool dirty = false;
            // Refresh metadata if a file was replaced in-place at the same path (different size, duration, or tags).
            foreach (var (path, scanTrack) in scannedByPath)
            {
                if (!existingByPath.TryGetValue(path, out var current)) continue;
                if (current.Size != scanTrack.Size || current.Duration != scanTrack.Duration ||
                    !string.Equals(current.Title, scanTrack.Title, StringComparison.Ordinal) ||
                    !string.Equals(current.Artist, scanTrack.Artist, StringComparison.Ordinal))
                {
                    CopyScannedMetadata(current, scanTrack);
                    dirty = true;
                }
            }

            var fresh = scannedByPath.Values.Where(t => !existingByPath.ContainsKey(t.Path)).ToList();
            // XIME's scanner leaves Track.Id empty, and Id is the table key, so a second track would collide.
            // Derive a stable id from the file path instead.
            foreach (var t in fresh.Where(t => string.IsNullOrEmpty(t.Id))) t.Id = StableId(t.Path);
            added = fresh.Count;
            if (added > 0)
            {
                await _db.Tracks.AddRangeAsync(fresh);
                dirty = true;
            }

            // Re-link any playlist entries pointing to replaced/missing files by Title + Artist.
            int reconciled = await ReconcileReplacedTracksAsync(_db, existing, fresh);
            if (reconciled > 0) dirty = true;

            // Prune orphaned DB tracks whose files no longer exist on disk and are not referenced by any playlist.
            int pruned = await PruneOrphanedMissingTracksAsync(_db);
            if (pruned > 0) dirty = true;

            if (dirty)
            {
                await _db.SaveChangesAsync();
                _db.ChangeTracker.Clear();
            }
        }
        finally { _gate.Release(); }
        LibraryChanged?.Invoke();
        return added;
    }

    /// <summary>Result of <see cref="RefreshAllAsync"/>.</summary>
    public readonly record struct RefreshResult(int Updated, int Added, int Missing);

    /// <summary>
    /// Re-reads every song from disk, as if each file had just been replaced: title, artist, album, genre, year, track
    /// number, composer, cover art, length, bitrate and size are measured again. New files in the music folders are added.
    /// Likes, play counts, last played, date added and language are kept. Songs whose file was replaced at a different path
    /// or format are re-matched by Title + Artist so playlists stay intact. Songs whose file is gone with no replacement are
    /// left in place (imported playlists may hold songs that live on another device) and only counted.
    /// </summary>
    public Task<RefreshResult> RefreshAllAsync() => Task.Run(async () =>
    {
        var scanned = await _scanner.ScanAsync(_settings.MusicFolders);
        var scannedByPath = scanned.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var metadata = new MetadataService();
        int updated = 0, missing = 0, added = 0;

        await _gate.WaitAsync();
        try
        {
            await _db.Database.EnsureCreatedAsync();
            var existing = await _db.Tracks.ToListAsync();
            foreach (var track in existing)
            {
                // Songs outside the music folders (added from a playlist import) aren't in the scan: read them directly.
                var fresh = scannedByPath.GetValueOrDefault(track.Path)
                            ?? (!string.IsNullOrEmpty(track.Path) && File.Exists(track.Path) ? metadata.ExtractMetadata(track.Path) : null);
                if (fresh == null) { missing++; continue; }
                CopyScannedMetadata(track, fresh);
                updated++;
            }

            var known = existing.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var newTracks = scannedByPath.Values.Where(t => !known.Contains(t.Path)).ToList();
            foreach (var t in newTracks.Where(t => string.IsNullOrEmpty(t.Id))) t.Id = StableId(t.Path);
            added = newTracks.Count;
            if (added > 0) await _db.Tracks.AddRangeAsync(newTracks);

            // Re-match replaced/missing tracks to live library tracks by Title + Artist so playlists don't break.
            int reconciled = await ReconcileReplacedTracksAsync(_db, existing, newTracks);
            missing = Math.Max(0, missing - reconciled);
            updated += reconciled;

            await PruneOrphanedMissingTracksAsync(_db);

            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();
        }
        finally { _gate.Release(); }
        LibraryChanged?.Invoke();
        return new RefreshResult(updated, added, missing);
    });

    private static void CopyScannedMetadata(Track target, Track source)
    {
        target.Title = source.Title;
        target.Artist = source.Artist;
        target.Album = source.Album;
        target.Duration = source.Duration;
        target.AlbumArt = source.AlbumArt;
        target.Genre = source.Genre;
        target.Year = source.Year;
        target.TrackNumber = source.TrackNumber;
        target.Composer = source.Composer;
        target.Bitrate = source.Bitrate;
        target.Size = source.Size;
    }

    /// <summary>
    /// When a music file is replaced (e.g. different extension, renamed, moved, or re-encoded), the old Track row's
    /// file path no longer exists while the replacement is scanned under a new Track.Id. Re-point every playlist link
    /// from the dead Track.Id to the live Track matched by Title + Artist (not file metadata) and remove the dead row.
    /// </summary>
    private static async Task<int> ReconcileReplacedTracksAsync(MusifyDbContext db, List<Track> existing, List<Track> newTracks)
    {
        var missingTracks = existing.Where(t => string.IsNullOrWhiteSpace(t.Path) || !File.Exists(t.Path)).ToList();
        if (missingTracks.Count == 0) return 0;

        var liveTracks = existing.Where(t => !string.IsNullOrWhiteSpace(t.Path) && File.Exists(t.Path))
            .Concat(newTracks)
            .ToList();
        if (liveTracks.Count == 0) return 0;

        var replacements = new Dictionary<string, (Track Old, Track Replacement)>(StringComparer.Ordinal);
        foreach (var old in missingTracks)
        {
            var match = FindBestReplacement(old, liveTracks);
            if (match == null || string.Equals(match.Id, old.Id, StringComparison.Ordinal)) continue;

            // Preserve user state onto the replacement track.
            if (old.IsLiked) match.IsLiked = true;
            if (old.PlayCount > 0) match.PlayCount += old.PlayCount;
            if (old.LastPlayedAt.HasValue && (!match.LastPlayedAt.HasValue || old.LastPlayedAt > match.LastPlayedAt))
                match.LastPlayedAt = old.LastPlayedAt;
            if (string.IsNullOrWhiteSpace(match.Language) && !string.IsNullOrWhiteSpace(old.Language))
                match.Language = old.Language;
            if (old.DateAdded > 0 && (match.DateAdded <= 0 || old.DateAdded < match.DateAdded))
                match.DateAdded = old.DateAdded;

            replacements[old.Id] = (old, match);
        }

        if (replacements.Count == 0) return 0;

        var oldIds = replacements.Keys.ToList();
        var affectedLinks = await db.PlaylistTracks.Where(pt => oldIds.Contains(pt.TrackId)).ToListAsync();
        if (affectedLinks.Count > 0)
        {
            var affectedPlaylistIds = affectedLinks.Select(pt => pt.PlaylistId).Distinct().ToList();
            var existingPairs = (await db.PlaylistTracks
                    .Where(pt => affectedPlaylistIds.Contains(pt.PlaylistId))
                    .Select(pt => new { pt.PlaylistId, pt.TrackId })
                    .ToListAsync())
                .Select(x => (x.PlaylistId, x.TrackId))
                .ToHashSet();

            foreach (var link in affectedLinks)
            {
                var replacementId = replacements[link.TrackId].Replacement.Id;
                if (existingPairs.Contains((link.PlaylistId, replacementId)))
                {
                    db.PlaylistTracks.Remove(link);
                }
                else
                {
                    link.TrackId = replacementId;
                    existingPairs.Add((link.PlaylistId, replacementId));
                }
            }
        }

        foreach (var entry in replacements.Values)
            db.Tracks.Remove(entry.Old);

        return replacements.Count;
    }

    /// <summary>Finds a live (on-disk) replacement for a missing track by Title + Artist, including multi-artist / feat. variants.</summary>
    public async Task<Track?> FindLiveReplacementAsync(Track track)
    {
        if (!string.IsNullOrWhiteSpace(track.Path) && File.Exists(track.Path)) return track;
        var all = await GetAllTracksAsync();
        var live = all.Where(t => !string.IsNullOrWhiteSpace(t.Path) && File.Exists(t.Path)).ToList();
        return FindBestReplacement(track, live);
    }

    internal static Track? FindBestReplacement(Track target, IReadOnlyList<Track> candidates)
        => FindBestReplacement(target.Title, target.Artist, target.Id, candidates);

    internal static Track? FindBestReplacement(string? rawTitle, string? rawArtist, string? excludeId, IReadOnlyList<Track> candidates)
    {
        if (candidates.Count == 0) return null;
        var (effTitle, effArtist) = EffectiveTitleAndArtist(rawTitle, rawArtist);
        var normTitle = NormalizeText(effTitle);
        var baseTitle = BaseTitle(effTitle);
        if (string.IsNullOrEmpty(normTitle) && string.IsNullOrEmpty(baseTitle)) return null;

        var targetArtistNorm = IsUnknownArtist(effArtist) ? "" : NormalizeText(effArtist);
        var targetTokens = ArtistTokens(effArtist);

        Track? best = null;
        int bestScore = 0;

        foreach (var cand in candidates)
        {
            if (excludeId != null && string.Equals(cand.Id, excludeId, StringComparison.Ordinal)) continue;
            var (cTitle, cArtist) = EffectiveTitleAndArtist(cand.Title, cand.Artist);
            var cNormTitle = NormalizeText(cTitle);
            var cBaseTitle = BaseTitle(cTitle);

            bool exactTitle = !string.IsNullOrEmpty(normTitle) && string.Equals(normTitle, cNormTitle, StringComparison.Ordinal);
            bool sameBaseTitle = !string.IsNullOrEmpty(baseTitle) && string.Equals(baseTitle, cBaseTitle, StringComparison.Ordinal);
            if (!exactTitle && !sameBaseTitle) continue;

            var cArtistNorm = IsUnknownArtist(cArtist) ? "" : NormalizeText(cArtist);
            var cTokens = ArtistTokens(cArtist);

            int score = 0;
            if (exactTitle && targetArtistNorm.Length > 0 && string.Equals(targetArtistNorm, cArtistNorm, StringComparison.Ordinal))
            {
                return cand; // Tier 1: exact normalized title + exact normalized artist
            }
            if (exactTitle && HasArtistOverlap(targetTokens, cTokens))
            {
                score = 300; // Tier 2: exact title + overlapping artist (e.g. "Alan Walker" <-> "Alan Walker, AuRa, Tomine Harket")
            }
            else if (sameBaseTitle && HasArtistOverlap(targetTokens, cTokens))
            {
                score = 200; // Tier 3: base title (ignoring feat./parens) + overlapping artist
            }
            else if ((targetTokens.Count == 0 || cTokens.Count == 0) && (exactTitle || sameBaseTitle))
            {
                score = exactTitle ? 110 : 100; // Tier 4: one side has unknown artist, title matches
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = cand;
            }
        }

        return best;
    }

    private static (string Title, string Artist) EffectiveTitleAndArtist(string? title, string? artist)
    {
        var t = title?.Trim() ?? "";
        var a = artist?.Trim() ?? "";
        if (IsUnknownArtist(a))
        {
            var dash = t.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && dash + 3 < t.Length)
            {
                a = t[..dash].Trim();
                t = t[(dash + 3)..].Trim();
            }
        }
        return (t, a);
    }

    private static bool IsUnknownArtist(string? artist) =>
        string.IsNullOrWhiteSpace(artist) ||
        artist.Trim().Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase) ||
        artist.Trim().Equals("<unknown>", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return System.Text.RegularExpressions.Regex.Replace(value.Trim().ToLowerInvariant(), @"\s+", " ");
    }

    private static string BaseTitle(string? title)
    {
        var s = NormalizeText(title);
        if (s.Length == 0) return "";
        // Strip parenthesized / bracketed qualifiers like (feat. AuRa), [Official Video], (Lyrics), (Audio), etc.
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*[\(\[][^\)\]]*(feat\.?|ft\.?|featuring|official|audio|video|lyric|hd|hq|remaster|version|edit)[^\)\]]*[\)\]]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // Strip trailing "feat. ..." / "ft. ..." without brackets
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+(feat\.?|ft\.?|featuring)\s+.*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return NormalizeText(s);
    }

    private static HashSet<string> ArtistTokens(string? artist)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (IsUnknownArtist(artist)) return result;
        var parts = System.Text.RegularExpressions.Regex.Split(
            artist!.ToLowerInvariant(),
            @"\s*(?:,|;|&|/|\+|\||\bfeat\.?\b|\bft\.?\b|\bfeaturing\b|\band\b|\bx\b|\bwith\b|\bvs\.?\b)\s*");
        foreach (var raw in parts)
        {
            var tok = NormalizeText(raw);
            if (tok.Length > 0 && !IsUnknownArtist(tok)) result.Add(tok);
        }
        return result;
    }

    private static bool HasArtistOverlap(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return false;
        foreach (var tok in a)
        {
            if (b.Contains(tok)) return true;
        }
        return false;
    }

    private static bool IsExistingFile(Track? track) =>
        track != null && !string.IsNullOrWhiteSpace(track.Path) && File.Exists(track.Path);

    /// <summary>
    /// Removes DB track rows whose files no longer exist on disk unless still referenced by a playlist
    /// (playlist-referenced ghost tracks remain in DB only for future reconciliation and are hidden from Library queries).
    /// </summary>
    private static async Task<int> PruneOrphanedMissingTracksAsync(MusifyDbContext db)
    {
        var linkedIds = (await db.PlaylistTracks.Select(pt => pt.TrackId).Distinct().ToListAsync())
            .ToHashSet(StringComparer.Ordinal);
        var dead = db.Tracks.Local
            .Where(t => db.Entry(t).State != EntityState.Deleted && !IsExistingFile(t) && !linkedIds.Contains(t.Id))
            .ToList();
        if (dead.Count == 0) return 0;
        db.Tracks.RemoveRange(dead);
        return dead.Count;
    }

    public Task<List<Track>> GetAllTracksAsync() => Query(async db =>
    {
        var all = await db.Tracks.AsNoTracking().OrderBy(t => t.Title).ToListAsync();
        return all.Where(IsExistingFile).ToList();
    });

    public Task AddTrackAsync(Track track) => Query(async db =>
    {
        await db.Database.EnsureCreatedAsync();
        if (string.IsNullOrEmpty(track.Id)) track.Id = StableId(track.Path);
        if (!await db.Tracks.AnyAsync(t => t.Id == track.Id))
        {
            if (track.DateAdded <= 0) track.DateAdded = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await db.Tracks.AddAsync(track);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            LibraryChanged?.Invoke();
        }
        return true;
    });

    public Task<List<Track>> GetLikedTracksAsync() => Query(async db =>
    {
        var liked = await db.Tracks.AsNoTracking().Where(t => t.IsLiked).ToListAsync();
        return liked.Where(IsExistingFile).ToList();
    });

    public Task<List<Track>> GetRecentlyPlayedAsync(int limit = 50) => Query(async db =>
    {
        var played = await db.Tracks.AsNoTracking().Where(t => t.LastPlayedAt.HasValue).OrderByDescending(t => t.LastPlayedAt).ToListAsync();
        return played.Where(IsExistingFile).Take(limit).ToList();
    });

    public async Task ToggleLikeAsync(Track track)
    {
        await Mutate(() => track.IsLiked = !track.IsLiked, track);
        LibraryChanged?.Invoke();
    }

    // ── Playlists (stored in the DbPlaylist / DbPlaylistTrack tables) ──────

    public Task<List<Playlist>> GetPlaylistsAsync() => Query(async db =>
    {
        var rows = await db.Playlists.Include(p => p.Tracks).ThenInclude(pt => pt.Track).AsNoTracking().OrderBy(p => p.Name).ToListAsync();
        return rows.Select(p =>
        {
            var tracks = p.Tracks.OrderBy(pt => pt.Order).Select(pt => pt.Track).Where(t => t != null).ToList();
            return new Playlist
            {
                Id = p.Id.ToString(),
                Name = p.Name,
                Description = p.Description,
                BackgroundImageUri = p.CoverImagePath,
                Tracks = tracks,
                TrackCount = tracks.Count,
            };
        }).ToList();
    });

    /// <summary>Saves a new playlist with its tracks in order. Returns the stored playlist.</summary>
    public Task<Playlist> AddPlaylistAsync(string name, string? description, IReadOnlyList<Track> tracks) => Query(async db =>
    {
        var row = new DbPlaylist { Name = name, Description = description };
        for (int i = 0; i < tracks.Count; i++) 
        {
            var track = tracks[i];
            // Ensure ghost tracks (or any unknown tracks) exist in the DB to satisfy foreign keys
            if (await db.Tracks.FindAsync(track.Id) == null)
            {
                db.Tracks.Add(track);
            }
            row.Tracks.Add(new DbPlaylistTrack { TrackId = track.Id, Order = i });
        }
        db.Playlists.Add(row);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new Playlist { Id = row.Id.ToString(), Name = name, Description = description, Tracks = tracks.ToList(), TrackCount = tracks.Count, CreatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds() };
    });

    public Task DeletePlaylistAsync(string id) => Query(async db =>
    {
        if (int.TryParse(id, out var key) && await db.Playlists.FindAsync(key) is { } row)
        {
            db.Playlists.Remove(row);
            await db.SaveChangesAsync();
        }
        db.ChangeTracker.Clear();
        return true;
    });

    public Task<bool> RenamePlaylistAsync(string id, string newName) => Query(async db =>
    {
        if (int.TryParse(id, out var key) && await db.Playlists.FindAsync(key) is { } row)
        {
            row.Name = newName;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return true;
        }
        return false;
    });

    /// <summary>Adds <paramref name="track"/> to the end of a playlist. Returns false when the
    /// playlist is missing or already contains the song (matched by Track.Id).</summary>
    public Task<bool> AddTrackToPlaylistAsync(string playlistId, Track track) => Query(async db =>
    {
        if (!int.TryParse(playlistId, out var key)) return false;
        var row = await db.Playlists.Include(p => p.Tracks).FirstOrDefaultAsync(p => p.Id == key);
        if (row == null) return false;
        if (row.Tracks.Any(pt => pt.TrackId == track.Id)) return false;
        // Ghost / unknown songs must exist in Tracks to satisfy the FK (same as AddPlaylistAsync).
        if (await db.Tracks.FindAsync(track.Id) == null) db.Tracks.Add(track);
        int order = row.Tracks.Count > 0 ? row.Tracks.Max(pt => pt.Order) + 1 : 0;
        row.Tracks.Add(new DbPlaylistTrack { TrackId = track.Id, Order = order });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return true;
    });

    /// <summary>Removes one song from a playlist. Returns false when it wasn't there.</summary>
    public Task<bool> RemoveTrackFromPlaylistAsync(string playlistId, string trackId) => Query(async db =>
    {
        if (!int.TryParse(playlistId, out var key)) return false;
        var link = await db.PlaylistTracks.FirstOrDefaultAsync(pt => pt.PlaylistId == key && pt.TrackId == trackId);
        if (link == null) return false;
        db.PlaylistTracks.Remove(link);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return true;
    });

    public Task RecordPlayAsync(Track track) => Mutate(() => { track.PlayCount++; track.LastPlayedAt = DateTime.Now; }, track);

    private static string StableId(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToLowerInvariant())));

    // Every call runs on the thread pool: the first EF call builds its model synchronously and would otherwise freeze the window.
    private Task<T> Query<T>(Func<MusifyDbContext, Task<T>> run) => Task.Run(() => QueryCore(run));

    private async Task<T> QueryCore<T>(Func<MusifyDbContext, Task<T>> run)
    {
        await _gate.WaitAsync();
        try
        {
            await _db.Database.EnsureCreatedAsync();
            return await run(_db);
        }
        finally { _gate.Release(); }
    }

    private Task Mutate(Action change, Track track) => Task.Run(() => MutateCore(change, track));

    private async Task MutateCore(Action change, Track track)
    {
        await _gate.WaitAsync();
        try
        {
            // Reads are untracked, so the same song can exist as several objects (library, playlist, queue); attach only this one.
            _db.ChangeTracker.Clear();
            change();
            _db.Tracks.Update(track);
            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();
        }
        finally { _gate.Release(); }
    }
}
