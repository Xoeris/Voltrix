using System.Formats.Tar;
using System.IO.Compression;

namespace VoltArx.Services;

public enum OverwriteMode { Overwrite, Skip }

/// <summary>
/// Listing and extracting every format VoltArx understands (zip/jar/apk, tar/tar.gz/tgz, ISO 9660) behind one interface,
/// so the viewer, "open from archive" and drag-out share the same zip-slip-safe extraction.
/// </summary>
public static class ArchiveReader
{
    public static bool IsIso(string path) => path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where files dragged out of an archive are staged until the window closes.</summary>
    public static string TempRoot => Path.Combine(Path.GetTempPath(), "VoltArx", "Drag");

    public static List<ArchiveEntryModel> ReadEntries(string path)
    {
        if (IsIso(path)) return IsoReader.ReadEntries(path);
        if (SevenZipReader.Handles(path)) return SevenZipReader.ReadEntries(path);
        return ArchiveOps.IsTar(path) ? ReadTar(path) : ReadZip(path);
    }

    private static List<ArchiveEntryModel> ReadZip(string path)
    {
        var list = new List<ArchiveEntryModel>();
        using var zip = ZipFile.OpenRead(path);
        foreach (var e in zip.Entries)
            list.Add(new ArchiveEntryModel
            {
                FullName = e.FullName, Name = e.Name, Size = e.Length, Packed = e.CompressedLength, Modified = e.LastWriteTime.DateTime,
                Crc32 = e.Crc32.ToString("X8"), IsFolder = string.IsNullOrEmpty(e.Name) || e.FullName.EndsWith('/'),
            });
        return list;
    }

    // ---- tar -------------------------------------------------------------------------

    public static Stream OpenTar(string path)
    {
        var file = File.OpenRead(path);
        return ArchiveOps.IsTarGz(path) ? new GZipStream(file, CompressionMode.Decompress) : file;
    }

    /// <summary>The entry name the viewer uses: forward slashes, no leading "./" or "/", folders end with '/'.</summary>
    public static string TarName(TarEntry entry)
    {
        var name = entry.Name.Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
        name = name.TrimStart('/');
        if (entry.EntryType == TarEntryType.Directory && name.Length > 0 && !name.EndsWith('/')) name += "/";
        return name;
    }

    private static bool IsFileEntry(TarEntry entry) => entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile;

    /// <summary>
    /// The entries of a tar stream in order. The data of an entry the caller did not read is drained here, because
    /// <c>TarReader</c>'s own skip misparses the following header on a gzip stream (observed with small entries), which
    /// showed up as bogus "PaxHeaders" entries and "Unable to parse number" errors. Seekable streams are skipped by seeking.
    /// </summary>
    public static IEnumerable<TarEntry> Entries(TarReader reader)
    {
        var buffer = new byte[1 << 16];
        TarEntry? entry;
        while ((entry = reader.GetNextEntry(copyData: false)) is not null)
        {
            var data = entry.DataStream;      // captured first: a caller may swap in its own stream (and dispose it) while handling the entry
            yield return entry;
            if (data is { CanRead: true, CanSeek: false })
                while (data.Read(buffer, 0, buffer.Length) > 0) { }
        }
    }

    private static List<ArchiveEntryModel> ReadTar(string path)
    {
        var list = new List<ArchiveEntryModel>();
        using var stream = OpenTar(path);
        using var reader = new TarReader(stream);
        foreach (var entry in Entries(reader))
        {
            bool dir = entry.EntryType == TarEntryType.Directory;
            if (!dir && !IsFileEntry(entry)) continue;          // links, devices and the like are not shown
            var name = TarName(entry);
            if (name.Length == 0) continue;
            list.Add(new ArchiveEntryModel
            {
                FullName = name, Name = Path.GetFileName(name.TrimEnd('/')), Size = dir ? 0 : entry.Length, Packed = dir ? 0 : entry.Length,
                Modified = entry.ModificationTime.LocalDateTime, Crc32 = "-", IsFolder = dir,
            });
        }
        return list;
    }

    // ---- extraction ------------------------------------------------------------------

    private static string RootOf(string dest) => Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

    /// <summary>
    /// Where an entry lands under <paramref name="dest"/>, with <paramref name="basePath"/> (a "a/b/" folder prefix) removed from
    /// its name. Returns null for names that would escape the destination (zip-slip) or are empty after stripping.
    /// </summary>
    private static string? Resolve(string root, string dest, string fullName, string basePath)
    {
        var rel = basePath.Length > 0 && fullName.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) ? fullName[basePath.Length..] : fullName;
        if (rel.Length == 0) return null;
        var target = Path.GetFullPath(Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar)));
        return target.StartsWith(root, StringComparison.Ordinal) ? target : null;
    }

    /// <summary>How many of the files would replace something that already exists in <paramref name="dest"/>.</summary>
    public static int CountExisting(IEnumerable<ArchiveEntryModel> entries, string dest, string basePath = "")
    {
        var root = RootOf(dest);
        return entries.Count(e => !e.IsFolder && Resolve(root, dest, e.FullName, basePath) is { } target && File.Exists(target));
    }

    private static bool Prepare(string target, OverwriteMode mode)
    {
        if (mode == OverwriteMode.Skip && File.Exists(target)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        return true;
    }

    /// <summary>Writes the entries (folders included, so empty ones survive) under <paramref name="dest"/>; returns how many files were written.</summary>
    public static int Extract(string archive, IReadOnlyCollection<ArchiveEntryModel> entries, string dest, OverwriteMode mode = OverwriteMode.Overwrite,
        string basePath = "", IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(dest);
        var root = RootOf(dest);
        var count = 0;

        foreach (var folder in entries.Where(e => e.IsFolder))
        {
            cancel.ThrowIfCancellationRequested();
            if (Resolve(root, dest, folder.FullName, basePath) is { } directory) Directory.CreateDirectory(directory);
        }
        var files = entries.Where(e => !e.IsFolder).ToList();

        if (IsIso(archive))
        {
            foreach (var e in files)
            {
                cancel.ThrowIfCancellationRequested();
                if (Resolve(root, dest, e.FullName, basePath) is not { } target || !Prepare(target, mode)) continue;
                IsoReader.ExtractFile(archive, e.Offset, e.Size, target);
                count++; progress?.Report(count);
            }
        }
        else if (SevenZipReader.Handles(archive))
        {
            var staging = Path.Combine(dest, $".voltarx-{Guid.NewGuid():N}");
            try
            {
                SevenZipReader.ExtractTo(archive, files.Select(e => e.FullName), staging, cancel);
                var stagingRoot = RootOf(staging);
                foreach (var e in files)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (Resolve(stagingRoot, staging, e.FullName, "") is not { } source) continue;
                    var info = new FileInfo(source);
                    if (!info.Exists || info.LinkTarget is not null) continue;       // links are not written out
                    if (Resolve(root, dest, e.FullName, basePath) is not { } target || !Prepare(target, mode)) continue;
                    File.Move(source, target, true);
                    count++; progress?.Report(count);
                }
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }      // only our own staging folder
        }
        else if (ArchiveOps.IsTar(archive))
        {
            var wanted = new HashSet<string>(files.Select(e => e.FullName), StringComparer.Ordinal);
            using var stream = OpenTar(archive);
            using var reader = new TarReader(stream);
            foreach (var entry in Entries(reader))
            {
                if (wanted.Count == 0) break;
                cancel.ThrowIfCancellationRequested();
                if (!IsFileEntry(entry) || !wanted.Remove(TarName(entry))) continue;
                if (Resolve(root, dest, TarName(entry), basePath) is not { } target || !Prepare(target, mode)) continue;
                entry.ExtractToFile(target, true);
                count++; progress?.Report(count);
            }
        }
        else
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var e in files)
            {
                cancel.ThrowIfCancellationRequested();
                if (zip.GetEntry(e.FullName) is not { } entry) continue;
                if (Resolve(root, dest, e.FullName, basePath) is not { } target || !Prepare(target, mode)) continue;
                entry.ExtractToFile(target, true);
                count++; progress?.Report(count);
            }
        }
        return count;
    }

    /// <summary>Removes drag-out staging folders left behind by earlier sessions (older than a day).</summary>
    public static void PurgeOldTemp()
    {
        try
        {
            if (!Directory.Exists(TempRoot)) return;
            foreach (var directory in Directory.EnumerateDirectories(TempRoot))
                if (Directory.GetLastWriteTimeUtc(directory) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(directory, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
