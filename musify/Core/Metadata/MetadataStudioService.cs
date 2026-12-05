using XIME.Media;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace Musify.Core.Metadata;

public sealed class AudioMetadataModel
{
    public string FilePath { get; set; } = "";
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? AlbumArtist { get; set; }
    public string? Album { get; set; }
    public uint? Year { get; set; }
    public string? Genre { get; set; }
    public uint? TrackNumber { get; set; }
    public uint? TrackCount { get; set; }
    public uint? DiscNumber { get; set; }
    public uint? DiscCount { get; set; }
    public string? Composer { get; set; }
    public string? Comment { get; set; }
    public uint? Bpm { get; set; }
    public string? Isrc { get; set; }
    public string? Lyrics { get; set; }
    public string? SyncedLrc { get; set; }
    public string? ArtworkUrl { get; set; }
    public bool HasEmbeddedArtwork { get; set; }
}

public sealed record MetadataDiffItem(string Field, string CurrentValue, string ProposedValue);

public sealed record LyricsSearchResult(string Title, string Artist, string? PlainLyrics, string? SyncedLyrics);

/// <summary>
/// Full on-device Metadata &amp; Tag Studio:
/// - Read/write all audio tags (Title, Artist, AlbumArtist, Album, Year, Genre, Track/Disc, Credits, Comment, BPM, ISRC)
/// - Automatic audio file backups before editing + Undo
/// - Preserves unchanged metadata and embedded artwork
/// - Online metadata lookup via MusicBrainz and Deezer + field-by-field comparison
/// - Automatic &amp; custom album artwork up to 1200px
/// - Plain and synchronized LRC lyrics search &amp; embed (LRCLIB)
/// - Batch metadata/artwork/track-numbering, filename extraction, and missing-metadata audit
/// </summary>
public sealed class MetadataStudioService
{
    private static readonly HttpClient Http = CreateHttpClient();
    private readonly string _backupDir;
    private readonly Dictionary<string, Stack<string>> _undoStacks = new(StringComparer.OrdinalIgnoreCase);

    public MetadataStudioService(string? backupDir = null)
    {
        _backupDir = backupDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Musify", "tag-backups");
        Directory.CreateDirectory(_backupDir);
    }

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Musify", "2.0"));
        return c;
    }

    public AudioMetadataModel ReadTags(string filePath)
    {
        using var tf = TagLib.File.Create(filePath);
        var tag = tf.Tag;
        return new AudioMetadataModel
        {
            FilePath = filePath,
            Title = tag.Title,
            Artist = tag.JoinedPerformers,
            AlbumArtist = tag.JoinedAlbumArtists,
            Album = tag.Album,
            Year = tag.Year > 0 ? tag.Year : null,
            Genre = tag.JoinedGenres,
            TrackNumber = tag.Track > 0 ? tag.Track : null,
            TrackCount = tag.TrackCount > 0 ? tag.TrackCount : null,
            DiscNumber = tag.Disc > 0 ? tag.Disc : null,
            DiscCount = tag.DiscCount > 0 ? tag.DiscCount : null,
            Composer = tag.JoinedComposers,
            Comment = tag.Comment,
            Bpm = tag.BeatsPerMinute > 0 ? tag.BeatsPerMinute : null,
            Isrc = tag.ISRC,
            Lyrics = tag.Lyrics,
            HasEmbeddedArtwork = tag.Pictures is { Length: > 0 },
        };
    }

    /// <summary>Updates only non-null fields in <paramref name="patch"/> while preserving unchanged tags and artwork. Creates an automatic backup first.</summary>
    public void ApplyEdit(string filePath, AudioMetadataModel patch, byte[]? newArtworkBytes = null, bool createBackup = true)
    {
        if (createBackup) CreateBackup(filePath);

        using var tf = TagLib.File.Create(filePath);
        var tag = tf.Tag;
        if (patch.Title is not null) tag.Title = patch.Title;
        if (patch.Artist is not null) tag.Performers = SplitTagList(patch.Artist);
        if (patch.AlbumArtist is not null) tag.AlbumArtists = SplitTagList(patch.AlbumArtist);
        if (patch.Album is not null) tag.Album = patch.Album;
        if (patch.Year.HasValue) tag.Year = patch.Year.Value;
        if (patch.Genre is not null) tag.Genres = SplitTagList(patch.Genre);
        if (patch.TrackNumber.HasValue) tag.Track = patch.TrackNumber.Value;
        if (patch.TrackCount.HasValue) tag.TrackCount = patch.TrackCount.Value;
        if (patch.DiscNumber.HasValue) tag.Disc = patch.DiscNumber.Value;
        if (patch.DiscCount.HasValue) tag.DiscCount = patch.DiscCount.Value;
        if (patch.Composer is not null) tag.Composers = SplitTagList(patch.Composer);
        if (patch.Comment is not null) tag.Comment = patch.Comment;
        if (patch.Bpm.HasValue) tag.BeatsPerMinute = patch.Bpm.Value;
        if (patch.Isrc is not null) tag.ISRC = patch.Isrc;
        if (patch.Lyrics is not null) tag.Lyrics = patch.Lyrics;

        if (newArtworkBytes is { Length: > 0 })
        {
            var normalized = ResizeArtworkUpTo(newArtworkBytes, 1200);
            tag.Pictures =
            [
                new TagLib.Picture(new TagLib.ByteVector(normalized))
                {
                    Type = TagLib.PictureType.FrontCover,
                    MimeType = "image/jpeg",
                    Description = "Cover",
                }
            ];
        }

        tf.Save();

        if (!string.IsNullOrWhiteSpace(patch.SyncedLrc))
        {
            var lrcPath = Path.ChangeExtension(filePath, ".lrc");
            File.WriteAllText(lrcPath, patch.SyncedLrc);
        }
    }

    public string CreateBackup(string filePath)
    {
        Directory.CreateDirectory(_backupDir);
        var backupName = $"{Path.GetFileNameWithoutExtension(filePath)}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}{Path.GetExtension(filePath)}";
        var backupPath = Path.Combine(_backupDir, backupName);
        File.Copy(filePath, backupPath, overwrite: true);
        lock (_undoStacks)
        {
            if (!_undoStacks.TryGetValue(filePath, out var stack))
            {
                stack = new Stack<string>();
                _undoStacks[filePath] = stack;
            }
            stack.Push(backupPath);
        }
        return backupPath;
    }

    public bool UndoLastEdit(string filePath)
    {
        string? backup = null;
        lock (_undoStacks)
        {
            if (_undoStacks.TryGetValue(filePath, out var stack) && stack.Count > 0)
                backup = stack.Pop();
        }
        if (backup == null || !File.Exists(backup)) return false;
        File.Copy(backup, filePath, overwrite: true);
        return true;
    }

    public int BatchEdit(IEnumerable<string> filePaths, AudioMetadataModel patch, byte[]? artworkBytes = null)
    {
        int count = 0;
        foreach (var path in filePaths)
        {
            if (!File.Exists(path)) continue;
            ApplyEdit(path, patch, artworkBytes, createBackup: true);
            count++;
        }
        return count;
    }

    public int BatchNumberTracks(IReadOnlyList<string> orderedFilePaths, uint startAt = 1, uint? discNumber = null)
    {
        uint total = (uint)orderedFilePaths.Count;
        int count = 0;
        for (int i = 0; i < orderedFilePaths.Count; i++)
        {
            var path = orderedFilePaths[i];
            if (!File.Exists(path)) continue;
            ApplyEdit(path, new AudioMetadataModel
            {
                TrackNumber = startAt + (uint)i,
                TrackCount = total,
                DiscNumber = discNumber,
            }, createBackup: true);
            count++;
        }
        return count;
    }

    /// <summary>Extracts TrackNumber, Artist, and Title from common filename patterns like "01 - Artist - Title.mp3" or "Artist - Title.flac".</summary>
    public static AudioMetadataModel ExtractFromFilename(string filePath)
    {
        var stem = Path.GetFileNameWithoutExtension(filePath).Trim();
        var model = new AudioMetadataModel { FilePath = filePath };
        var mNum = Regex.Match(stem, @"^(?<num>\d{1,3})\s*[-._]\s*(?<rest>.+)$");
        if (mNum.Success && uint.TryParse(mNum.Groups["num"].Value, out var num))
        {
            model.TrackNumber = num;
            stem = mNum.Groups["rest"].Value.Trim();
        }
        var parts = stem.Split(" - ", 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 2)
        {
            model.Artist = parts[0];
            model.Title = parts[1];
        }
        else
        {
            model.Title = stem;
        }
        return model;
    }

    public List<(string FilePath, List<string> MissingFields)> FindIncompleteMetadata(IEnumerable<string> filePaths)
    {
        var issues = new List<(string, List<string>)>();
        foreach (var path in filePaths)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var m = ReadTags(path);
                var missing = new List<string>();
                if (string.IsNullOrWhiteSpace(m.Title)) missing.Add("Title");
                if (string.IsNullOrWhiteSpace(m.Artist)) missing.Add("Artist");
                if (string.IsNullOrWhiteSpace(m.Album)) missing.Add("Album");
                if (!m.Year.HasValue) missing.Add("Year");
                if (!m.HasEmbeddedArtwork) missing.Add("Artwork");
                if (missing.Count > 0) issues.Add((path, missing));
            }
            catch { }
        }
        return issues;
    }

    public static List<MetadataDiffItem> CompareMetadata(AudioMetadataModel current, AudioMetadataModel proposed)
    {
        var diffs = new List<MetadataDiffItem>();
        void Check(string name, string? cur, string? prop)
        {
            if (string.IsNullOrWhiteSpace(prop)) return;
            if (!string.Equals(cur?.Trim(), prop.Trim(), StringComparison.Ordinal))
                diffs.Add(new MetadataDiffItem(name, cur ?? "", prop));
        }
        Check("Title", current.Title, proposed.Title);
        Check("Artist", current.Artist, proposed.Artist);
        Check("AlbumArtist", current.AlbumArtist, proposed.AlbumArtist);
        Check("Album", current.Album, proposed.Album);
        Check("Year", current.Year?.ToString(), proposed.Year?.ToString());
        Check("Genre", current.Genre, proposed.Genre);
        Check("TrackNumber", current.TrackNumber?.ToString(), proposed.TrackNumber?.ToString());
        Check("ISRC", current.Isrc, proposed.Isrc);
        return diffs;
    }

    public async Task<List<AudioMetadataModel>> SearchDeezerAsync(string query, CancellationToken ct = default)
    {
        var url = $"https://api.deezer.com/search?q={Uri.EscapeDataString(query)}&limit=10";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        var results = new List<AudioMetadataModel>();
        if (!doc.RootElement.TryGetProperty("data", out var data)) return results;
        foreach (var item in data.EnumerateArray())
        {
            var title = item.TryGetProperty("title", out var t) ? t.GetString() : null;
            var artist = item.TryGetProperty("artist", out var a) && a.TryGetProperty("name", out var an) ? an.GetString() : null;
            var album = item.TryGetProperty("album", out var al) && al.TryGetProperty("title", out var alt) ? alt.GetString() : null;
            var artUrl = item.TryGetProperty("album", out var al2) && al2.TryGetProperty("cover_xl", out var cov) ? cov.GetString() : null;
            results.Add(new AudioMetadataModel { Title = title, Artist = artist, Album = album, ArtworkUrl = artUrl });
        }
        return results;
    }

    public async Task<List<AudioMetadataModel>> SearchMusicBrainzAsync(string query, CancellationToken ct = default)
    {
        var url = $"https://musicbrainz.org/ws/2/recording/?query={Uri.EscapeDataString(query)}&fmt=json&limit=10";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        var results = new List<AudioMetadataModel>();
        if (!doc.RootElement.TryGetProperty("recordings", out var recs)) return results;
        foreach (var rec in recs.EnumerateArray())
        {
            var title = rec.TryGetProperty("title", out var t) ? t.GetString() : null;
            string? artist = null;
            if (rec.TryGetProperty("artist-credit", out var ac) && ac.GetArrayLength() > 0)
                artist = string.Join(", ", ac.EnumerateArray().Select(x => x.TryGetProperty("name", out var n) ? n.GetString() : null).Where(s => !string.IsNullOrEmpty(s)));
            string? album = null;
            uint? year = null;
            if (rec.TryGetProperty("releases", out var rels) && rels.GetArrayLength() > 0)
            {
                var r0 = rels[0];
                album = r0.TryGetProperty("title", out var rt) ? rt.GetString() : null;
                if (r0.TryGetProperty("date", out var d) && d.GetString() is { Length: >= 4 } ds && uint.TryParse(ds[..4], out var y))
                    year = y;
            }
            string? isrc = null;
            if (rec.TryGetProperty("isrcs", out var isrcs) && isrcs.GetArrayLength() > 0)
                isrc = isrcs[0].GetString();
            results.Add(new AudioMetadataModel { Title = title, Artist = artist, Album = album, Year = year, Isrc = isrc });
        }
        return results;
    }

    public async Task<List<LyricsSearchResult>> SearchLyricsAsync(string title, string artist, CancellationToken ct = default)
    {
        var results = new List<LyricsSearchResult>();
        // Prioritize Word-by-Word Enhanced LRC by default
        try
        {
            var smart = await SmartLyricsRetriever.FetchLyricsAsync(title, artist, null, 0, ct);
            if (!string.IsNullOrWhiteSpace(smart))
            {
                string label = SmartLyricsRetriever.IsWordByWordLrc(smart) ? $"{title} (Word-by-Word)" : title;
                results.Add(new LyricsSearchResult(label, artist, SmartLyricsRetriever.StripTimestamps(smart), smart.Trim()));
            }
        }
        catch { }

        try
        {
            var url = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return results;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                results.Add(new LyricsSearchResult(
                    item.TryGetProperty("trackName", out var tn) ? tn.GetString() ?? title : title,
                    item.TryGetProperty("artistName", out var an) ? an.GetString() ?? artist : artist,
                    item.TryGetProperty("plainLyrics", out var pl) ? pl.GetString() : null,
                    item.TryGetProperty("syncedLyrics", out var sl) ? sl.GetString() : null));
            }
        }
        catch { }
        return results;
    }

    public async Task<byte[]?> DownloadArtworkAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var bytes = await Http.GetByteArrayAsync(url, ct);
        return ResizeArtworkUpTo(bytes, 1200);
    }

    /// <summary>Resizes artwork proportionally so its longest side does not exceed <paramref name="maxPx"/> (up to 1200px).</summary>
    public static byte[] ResizeArtworkUpTo(byte[] rawBytes, int maxPx = 1200)
    {
        try
        {
            using var bmp = SKBitmap.Decode(rawBytes);
            if (bmp == null) return rawBytes;
            int maxDim = Math.Max(bmp.Width, bmp.Height);
            if (maxDim <= maxPx) return rawBytes;
            float scale = (float)maxPx / maxDim;
            int w = Math.Max(1, (int)Math.Round(bmp.Width * scale));
            int h = Math.Max(1, (int)Math.Round(bmp.Height * scale));
            using var resized = bmp.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            if (resized == null) return rawBytes;
            using var img = SKImage.FromBitmap(resized);
            using var data = img.Encode(SKEncodedImageFormat.Jpeg, 92);
            return data.ToArray();
        }
        catch
        {
            return rawBytes;
        }
    }

    private static string[] SplitTagList(string value) =>
        value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
