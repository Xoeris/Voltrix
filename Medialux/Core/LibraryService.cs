using Microsoft.EntityFrameworkCore;
using XIME.Core.Data;
using XIME.Core.Models;
using XIME.Media;

namespace Medialux.Core;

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
        int added;
        await _gate.WaitAsync();
        try
        {
            await _db.Database.EnsureCreatedAsync();
            var existing = (await _db.Tracks.Select(t => t.Path).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fresh = scanned.Where(t => !existing.Contains(t.Path)).GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            // XIME's scanner leaves Track.Id empty, and Id is the table key, so a second track would collide.
            // Derive a stable id from the file path instead.
            foreach (var t in fresh.Where(t => string.IsNullOrEmpty(t.Id))) t.Id = StableId(t.Path);
            added = fresh.Count;
            if (added > 0)
            {
                await _db.Tracks.AddRangeAsync(fresh);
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
    /// Likes, play counts, last played, date added and language are kept. Songs whose file is gone are left in place
    /// (imported playlists may hold songs that live on another device) and only counted.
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
                            ?? (File.Exists(track.Path) ? metadata.ExtractMetadata(track.Path) : null);
                if (fresh == null) { missing++; continue; }
                track.Title = fresh.Title;
                track.Artist = fresh.Artist;
                track.Album = fresh.Album;
                track.Duration = fresh.Duration;
                track.AlbumArt = fresh.AlbumArt;
                track.Genre = fresh.Genre;
                track.Year = fresh.Year;
                track.TrackNumber = fresh.TrackNumber;
                track.Composer = fresh.Composer;
                track.Bitrate = fresh.Bitrate;
                track.Size = fresh.Size;
                updated++;
            }

            var known = existing.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var newTracks = scannedByPath.Values.Where(t => !known.Contains(t.Path)).ToList();
            foreach (var t in newTracks.Where(t => string.IsNullOrEmpty(t.Id))) t.Id = StableId(t.Path);
            added = newTracks.Count;
            if (added > 0) await _db.Tracks.AddRangeAsync(newTracks);

            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();
        }
        finally { _gate.Release(); }
        LibraryChanged?.Invoke();
        return new RefreshResult(updated, added, missing);
    });

    public Task<List<Track>> GetAllTracksAsync() => Query(db => db.Tracks.AsNoTracking().OrderBy(t => t.Title).ToListAsync());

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

    public Task<List<Track>> GetLikedTracksAsync() => Query(db => db.Tracks.AsNoTracking().Where(t => t.IsLiked).ToListAsync());

    public Task<List<Track>> GetRecentlyPlayedAsync(int limit = 50) =>
        Query(db => db.Tracks.AsNoTracking().Where(t => t.LastPlayedAt.HasValue).OrderByDescending(t => t.LastPlayedAt).Take(limit).ToListAsync());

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
