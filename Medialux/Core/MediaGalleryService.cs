using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Media.Imaging;

namespace Medialux.Core;

public sealed class MediaItemModel
{
    public string Id { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string FileName { get; init; } = "";
    public string AlbumName { get; init; } = "";
    public string FolderPath { get; init; } = "";
    public string Extension { get; init; } = "";
    public DateTime DateTaken { get; init; }
    public long FileSizeBytes { get; init; }
    public bool IsVideo { get; init; }
    public bool IsFavorite { get; set; }
    public string DurationText { get; set; } = "";

    public string FormattedSize => FileSizeBytes switch
    {
        >= 1024L * 1024 * 1024 => $"{FileSizeBytes / (1024.0 * 1024 * 1024):0.##} GB",
        >= 1024L * 1024 => $"{FileSizeBytes / (1024.0 * 1024):0.#} MB",
        >= 1024L => $"{FileSizeBytes / 1024.0:0.#} KB",
        _ => $"{FileSizeBytes} B"
    };

    public string FormattedDate => DateTaken.ToString("MMMM d, yyyy · HH:mm");

    public string DateGroupKey
    {
        get
        {
            var today = DateTime.Today;
            var d = DateTaken.Date;
            if (d == today) return "Today";
            if (d == today.AddDays(-1)) return "Yesterday";
            if (d.Year == today.Year) return d.ToString("MMMM d");
            return d.ToString("MMMM d, yyyy");
        }
    }
}

public sealed class MediaAlbumModel
{
    public string Name { get; init; } = "";
    public string Key { get; init; } = "";
    public string FolderPath { get; init; } = "";
    public bool IsSmart { get; init; }
    public MediaItemModel? CoverItem { get; init; }
    public List<MediaItemModel> Items { get; init; } = new();
    public int ItemCount => Items.Count;
    public int PhotoCount => Items.Count(i => !i.IsVideo);
    public int VideoCount => Items.Count(i => i.IsVideo);
    public string Subtitle => VideoCount > 0 && PhotoCount > 0
        ? $"{PhotoCount} photos · {VideoCount} videos"
        : VideoCount > 0
            ? $"{VideoCount} video{(VideoCount == 1 ? "" : "s")}"
            : $"{PhotoCount} photo{(PhotoCount == 1 ? "" : "s")}";
}

/// <summary>
/// Local photo and video library scanner, favorites store, and async thumbnail cache for Medialux desktop.
/// </summary>
public sealed class MediaGalleryService
{
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".ico", ".tif", ".tiff"
    };

    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".mov", ".avi", ".m4v", ".wmv", ".flv", ".3gp", ".ts"
    };

    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Medialux");
    private static readonly string FavoritesPath = Path.Combine(AppDataDir, "favorites.json");
    private static readonly string ThumbsDir = Path.Combine(AppDataDir, "thumbs");

    private readonly AppSettings _settings;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _thumbGate = new(4, 4);
    private readonly ConcurrentDictionary<string, Bitmap?> _thumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _thumbOrder = new();
    private const int MaxCachedThumbs = 450;

    private List<MediaItemModel> _items = new();
    private HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);

    public event Action? LibraryChanged;

    public bool IsScanning { get; private set; }
    public int TotalCount => _items.Count;
    public int PhotoCount => _items.Count(i => !i.IsVideo);
    public int VideoCount => _items.Count(i => i.IsVideo);

    public MediaGalleryService(AppSettings settings)
    {
        _settings = settings;
        LoadFavorites();
    }

    /// <summary>The photos and videos in a file's folder, sorted by name, and the item for the file itself (null if it
    /// is not a supported photo or video).</summary>
    public static (List<MediaItemModel> List, MediaItemModel? Item) ForFile(string path)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full) ?? "/";
        bool Supported(string f) => ImageExts.Contains(Path.GetExtension(f)) || VideoExts.Contains(Path.GetExtension(f));
        if (!Supported(full) || !File.Exists(full)) return (new(), null);
        string[] files;
        try { files = Directory.GetFiles(dir).Where(Supported).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { files = [full]; }
        var list = files.Select(file =>
        {
            var fi = new FileInfo(file);
            var ext = fi.Extension;
            var isVid = VideoExts.Contains(ext);
            return new MediaItemModel
            {
                Id = file, FilePath = file, FileName = fi.Name, AlbumName = Path.GetFileName(dir), FolderPath = dir,
                Extension = ext.TrimStart('.').ToUpperInvariant(), DateTaken = fi.LastWriteTime, FileSizeBytes = fi.Length,
                IsVideo = isVid, DurationText = isVid ? ext.TrimStart('.').ToUpperInvariant() : "",
            };
        }).ToList();
        return (list, list.FirstOrDefault(i => i.FilePath == full));
    }

    /// <summary>Marks the items the user has favorited (for lists built outside the library scan).</summary>
    public void ApplyFavorites(IEnumerable<MediaItemModel> items)
    {
        lock (_lock)
            foreach (var item in items) item.IsFavorite = _favorites.Contains(item.FilePath);
    }

    public IReadOnlyList<MediaItemModel> GetAllItems()
    {
        lock (_lock) return _items.ToList();
    }

    public IReadOnlyList<MediaItemModel> GetFiltered(string filter, string? query = null)
    {
        IEnumerable<MediaItemModel> seq = GetAllItems();
        seq = filter switch
        {
            "Photos" => seq.Where(i => !i.IsVideo),
            "Videos" => seq.Where(i => i.IsVideo),
            "Favorites" => seq.Where(i => i.IsFavorite),
            _ => seq
        };
        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            seq = seq.Where(i =>
                i.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.AlbumName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Extension.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.DateGroupKey.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        return seq.ToList();
    }

    public (List<MediaAlbumModel> Pinned, List<MediaAlbumModel> Folders) GetCollections()
    {
        var all = GetAllItems();
        var pinned = new List<MediaAlbumModel>();

        var favs = all.Where(i => i.IsFavorite).ToList();
        pinned.Add(new MediaAlbumModel
        {
            Name = "Favorites",
            Key = "__smart_favorites",
            IsSmart = true,
            CoverItem = favs.FirstOrDefault(),
            Items = favs
        });

        var vids = all.Where(i => i.IsVideo).ToList();
        pinned.Add(new MediaAlbumModel
        {
            Name = "Videos",
            Key = "__smart_videos",
            IsSmart = true,
            CoverItem = vids.FirstOrDefault(),
            Items = vids
        });

        var screenshots = all.Where(i =>
            i.AlbumName.Contains("screenshot", StringComparison.OrdinalIgnoreCase) ||
            i.FileName.Contains("screenshot", StringComparison.OrdinalIgnoreCase)).ToList();
        pinned.Add(new MediaAlbumModel
        {
            Name = "Screenshots",
            Key = "__smart_screenshots",
            IsSmart = true,
            CoverItem = screenshots.FirstOrDefault(),
            Items = screenshots
        });

        var recent = all.Where(i => i.DateTaken >= DateTime.Now.AddDays(-30)).ToList();
        pinned.Add(new MediaAlbumModel
        {
            Name = "Recent (30 days)",
            Key = "__smart_recent",
            IsSmart = true,
            CoverItem = recent.FirstOrDefault(),
            Items = recent
        });

        var folders = all
            .GroupBy(i => i.FolderPath, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var list = g.OrderByDescending(x => x.DateTaken).ToList();
                var name = list[0].AlbumName;
                return new MediaAlbumModel
                {
                    Name = name,
                    Key = g.Key,
                    FolderPath = g.Key,
                    IsSmart = false,
                    CoverItem = list.FirstOrDefault(x => !x.IsVideo) ?? list.FirstOrDefault(),
                    Items = list
                };
            })
            .OrderByDescending(a => a.Items[0].DateTaken)
            .ToList();

        return (pinned, folders);
    }

    public List<string> GetScanRoots()
    {
        var roots = new List<string>();
        void AddIfExists(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            try
            {
                var full = Path.GetFullPath(p);
                if (Directory.Exists(full) && !roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                    roots.Add(full);
            }
            catch { }
        }

        AddIfExists(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        AddIfExists(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            AddIfExists(Path.Combine(home, "Pictures"));
            AddIfExists(Path.Combine(home, "Videos"));
            AddIfExists(Path.Combine(home, "Downloads"));
        }
        foreach (var custom in _settings.MediaFolders)
            AddIfExists(custom);

        return roots;
    }

    public async Task<int> ScanAsync()
    {
        if (IsScanning) return _items.Count;
        IsScanning = true;
        try
        {
            var found = await Task.Run(() =>
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var result = new List<MediaItemModel>();
                var opts = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
                };

                foreach (var root in GetScanRoots())
                {
                    IEnumerable<string> files;
                    try { files = Directory.EnumerateFiles(root, "*.*", opts); }
                    catch { continue; }

                    foreach (var file in files)
                    {
                        var ext = Path.GetExtension(file);
                        bool isImg = ImageExts.Contains(ext);
                        bool isVid = !isImg && VideoExts.Contains(ext);
                        if (!isImg && !isVid) continue;
                        if (!seen.Add(file)) continue;

                        // Skip tiny cache/icon files under hidden or node_modules directories
                        if (file.Contains("/.", StringComparison.Ordinal) ||
                            file.Contains("\\.", StringComparison.Ordinal) ||
                            file.Contains("node_modules", StringComparison.OrdinalIgnoreCase))
                            continue;

                        try
                        {
                            var fi = new FileInfo(file);
                            if (fi.Length == 0) continue;
                            var dir = fi.DirectoryName ?? root;
                            var album = Path.GetFileName(dir);
                            if (string.IsNullOrWhiteSpace(album)) album = "Library";
                            result.Add(new MediaItemModel
                            {
                                Id = ComputeShortHash(file),
                                FilePath = file,
                                FileName = fi.Name,
                                AlbumName = album,
                                FolderPath = dir,
                                Extension = ext.TrimStart('.').ToUpperInvariant(),
                                DateTaken = fi.LastWriteTime,
                                FileSizeBytes = fi.Length,
                                IsVideo = isVid,
                                IsFavorite = _favorites.Contains(file),
                                DurationText = isVid ? ext.TrimStart('.').ToUpperInvariant() : ""
                            });
                        }
                        catch { }
                    }
                }

                result.Sort((a, b) => b.DateTaken.CompareTo(a.DateTaken));
                return result;
            });

            lock (_lock) _items = found;
            LibraryChanged?.Invoke();
            return found.Count;
        }
        finally
        {
            IsScanning = false;
        }
    }

    public bool ToggleFavorite(MediaItemModel item)
    {
        item.IsFavorite = !item.IsFavorite;
        lock (_lock)
        {
            if (item.IsFavorite) _favorites.Add(item.FilePath);
            else _favorites.Remove(item.FilePath);
        }
        SaveFavorites();
        LibraryChanged?.Invoke();
        return item.IsFavorite;
    }

    public async Task<Bitmap?> LoadThumbnailAsync(MediaItemModel item, int decodeWidth = 340, CancellationToken ct = default)
    {
        if (_thumbCache.TryGetValue(item.FilePath, out var cached))
            return cached;

        await _thumbGate.WaitAsync(ct);
        try
        {
            if (_thumbCache.TryGetValue(item.FilePath, out cached))
                return cached;

            Bitmap? bmp = await Task.Run(() =>
            {
                try
                {
                    if (!item.IsVideo)
                    {
                        using var fs = File.OpenRead(item.FilePath);
                        return Bitmap.DecodeToWidth(fs, decodeWidth, BitmapInterpolationMode.MediumQuality);
                    }
                    else
                    {
                        var thumbPath = EnsureVideoThumbnail(item);
                        if (thumbPath != null && File.Exists(thumbPath))
                        {
                            using var fs = File.OpenRead(thumbPath);
                            return Bitmap.DecodeToWidth(fs, decodeWidth, BitmapInterpolationMode.MediumQuality);
                        }
                    }
                }
                catch { }
                return null;
            }, ct);

            if (bmp != null)
            {
                _thumbCache[item.FilePath] = bmp;
                _thumbOrder.Enqueue(item.FilePath);
                while (_thumbOrder.Count > MaxCachedThumbs && _thumbOrder.TryDequeue(out var oldKey))
                {
                    _thumbCache.TryRemove(oldKey, out _);
                }
            }
            return bmp;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _thumbGate.Release();
        }
    }

    private static string? EnsureVideoThumbnail(MediaItemModel item)
    {
        try
        {
            Directory.CreateDirectory(ThumbsDir);
            var outPath = Path.Combine(ThumbsDir, $"{item.Id}.jpg");
            if (File.Exists(outPath)) return outPath;

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = $"-y -ss 00:00:01 -i \"{item.FilePath}\" -vframes 1 -vf \"scale=360:-1\" -q:v 4 \"{outPath}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            if (!proc.WaitForExit(4500))
            {
                try { proc.Kill(); } catch { }
                return null;
            }
            return File.Exists(outPath) && new FileInfo(outPath).Length > 0 ? outPath : null;
        }
        catch
        {
            return null;
        }
    }

    public static void OpenExternally(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux())
                Process.Start(new ProcessStartInfo("xdg-open", $"\"{path}\"") { UseShellExecute = false });
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open", $"\"{path}\"") { UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch { }
    }

    public static void RevealInFolder(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(dir)) return;
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open", $"-R \"{path}\"") { UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo("xdg-open", $"\"{dir}\"") { UseShellExecute = false });
        }
        catch { }
    }

    public static void PlayVideoWithSpeed(string path, double speed = 1.0)
    {
        try
        {
            if (OperatingSystem.IsLinux() && Math.Abs(speed - 1.0) > 0.01)
            {
                var setpts = (1.0 / speed).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                var atempo = Math.Clamp(speed, 0.5, 2.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                var psi = new ProcessStartInfo
                {
                    FileName = "ffplay",
                    Arguments = $"-autoexit -window_title \"Medialux Video\" -vf \"setpts={setpts}*PTS\" -af \"atempo={atempo}\" \"{path}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                if (Process.Start(psi) != null) return;
            }
        }
        catch { }
        OpenExternally(path);
    }

    private void LoadFavorites()
    {
        try
        {
            if (File.Exists(FavoritesPath))
            {
                var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FavoritesPath));
                if (list != null) _favorites = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
    }

    private void SaveFavorites()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            List<string> snapshot;
            lock (_lock) snapshot = _favorites.ToList();
            File.WriteAllText(FavoritesPath, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes.AsSpan(0, 8)).ToLowerInvariant();
    }
}
