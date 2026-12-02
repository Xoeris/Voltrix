using System.Formats.Tar;
using System.IO.Compression;

namespace VoltArx.Services;

/// <summary>
/// Creating, rewriting (add, delete) and testing archives. Zip-style files (.zip, .jar, .apk) and tar files
/// (.tar, .tar.gz, .tgz) can be created, added to, trimmed and tested. ISO images are read-only.
/// </summary>
public static class ArchiveOps
{
    public static readonly string[] ZipExtensions = [".zip", ".jar", ".apk"];

    public static bool IsZip(string path) => ZipExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static bool IsTarGz(string path)
    {
        var lower = path.ToLowerInvariant();
        return lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal);
    }

    public static bool IsTar(string path) => IsTarGz(path) || path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase);

    /// <summary>Archives that can be added to, trimmed and tested in place (everything except ISO images).</summary>
    public static bool CanModify(string path) => IsZip(path) || IsTar(path);

    public static bool IsSupported(string path) => CanModify(path) || ArchiveReader.IsIso(path) || SevenZipReader.Handles(path);

    /// <summary>Every file under the given files and folders, with the entry name it gets (a folder keeps its own name as the top folder).</summary>
    public static List<(string Path, string Name)> Expand(IEnumerable<string> sources)
    {
        var result = new List<(string Path, string Name)>();
        foreach (var source in sources)
        {
            var full = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
            if (File.Exists(full)) { result.Add((full, Path.GetFileName(full))); continue; }
            if (!Directory.Exists(full)) continue;
            var parent = Path.GetDirectoryName(full) ?? "";
            foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
                result.Add((file, Path.GetRelativePath(parent, file).Replace(Path.DirectorySeparatorChar, '/')));
        }
        return result;
    }

    /// <summary>Creates a new archive; the format follows the file name (.zip, or .tar.gz / .tgz).</summary>
    public static void Create(string output, IReadOnlyList<(string Path, string Name)> files, Action<string>? progress = null)
    {
        var temporary = output + ".part";
        try
        {
            if (IsTar(output))
            {
                using var file = File.Create(temporary);
                using var sink = IsTarGz(output) ? new GZipStream(file, CompressionLevel.Optimal) : (Stream)file;
                using var tar = new TarWriter(sink, TarEntryFormat.Pax);
                foreach (var (path, name) in files)
                {
                    progress?.Invoke(name);
                    tar.WriteEntry(path, name);
                }
            }
            else
            {
                using var zip = ZipFile.Open(temporary, ZipArchiveMode.Create);
                foreach (var (path, name) in files)
                {
                    progress?.Invoke(name);
                    zip.CreateEntryFromFile(path, name, CompressionLevel.Optimal);
                }
            }
            File.Move(temporary, output, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>
    /// Rewrites a zip archive: keeps the entries <paramref name="keep"/> accepts and appends <paramref name="add"/>.
    /// The new file is written beside the old one and only then replaces it, so a failure leaves the archive as it was.
    /// </summary>
    public static void RewriteZip(string archive, Func<string, bool> keep, IReadOnlyList<(string Path, string Name)> add, Action<string>? progress = null)
    {
        var temporary = archive + ".part";
        try
        {
            using (var source = ZipFile.OpenRead(archive))
            using (var target = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                foreach (var entry in source.Entries)
                {
                    if (!keep(entry.FullName)) continue;
                    progress?.Invoke(entry.FullName);
                    if (entry.FullName.EndsWith('/')) { target.CreateEntry(entry.FullName); continue; }
                    var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    copy.LastWriteTime = entry.LastWriteTime;
                    using var input = entry.Open();
                    using var output = copy.Open();
                    input.CopyTo(output);
                }
                foreach (var (path, name) in add)
                {
                    progress?.Invoke(name);
                    target.CreateEntryFromFile(path, name, CompressionLevel.Optimal);
                }
            }
            File.Move(temporary, archive, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>Rewrites any modifiable archive (zip-style or tar/tar.gz) the same way: keep what <paramref name="keep"/> accepts, append <paramref name="add"/>.</summary>
    public static void Rewrite(string archive, Func<string, bool> keep, IReadOnlyList<(string Path, string Name)> add, Action<string>? progress = null)
    {
        if (IsZip(archive)) RewriteZip(archive, keep, add, progress);
        else if (IsTar(archive)) RewriteTar(archive, keep, add, progress);
        else throw new InvalidOperationException("This archive type cannot be modified");
    }

    public static void RewriteTar(string archive, Func<string, bool> keep, IReadOnlyList<(string Path, string Name)> add, Action<string>? progress = null)
    {
        var temporary = archive + ".part";
        try
        {
            using (var input = ArchiveReader.OpenTar(archive))
            using (var reader = new TarReader(input))
            using (var file = File.Create(temporary))
            using (var sink = IsTarGz(archive) ? new GZipStream(file, CompressionLevel.Optimal) : (Stream)file)
            using (var writer = new TarWriter(sink, TarEntryFormat.Pax))
            {
                foreach (var entry in ArchiveReader.Entries(reader))
                {
                    var name = ArchiveReader.TarName(entry);
                    if (name.Length == 0 || !keep(name)) continue;
                    progress?.Invoke(name);
                    if (entry.DataStream is { CanSeek: false } data && !sink.CanSeek)
                    {
                        // A gzip stream cannot hand a gzip stream its data directly; spool the entry through a temporary file.
                        using var spool = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
                        data.CopyTo(spool);
                        spool.Position = 0;
                        entry.DataStream = spool;
                        writer.WriteEntry(entry);
                    }
                    else writer.WriteEntry(entry);
                }
                foreach (var (path, name) in add)
                {
                    progress?.Invoke(name);
                    writer.WriteEntry(path, name);
                }
            }
            File.Move(temporary, archive, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>Tests whichever kind of archive it is.</summary>
    public static List<string> TestAny(string archive, Action<string>? progress = null) => IsTar(archive) ? TestTar(archive, progress) : Test(archive, progress);

    /// <summary>Reads every tar entry to its end (a damaged or truncated gzip stream fails here) and returns one message per problem.</summary>
    public static List<string> TestTar(string archive, Action<string>? progress = null)
    {
        var problems = new List<string>();
        var buffer = new byte[1 << 16];
        try
        {
            using var input = ArchiveReader.OpenTar(archive);
            using var reader = new TarReader(input);
            foreach (var entry in ArchiveReader.Entries(reader))
            {
                progress?.Invoke(entry.Name);
                if (entry.DataStream is { } data)
                    while (data.Read(buffer, 0, buffer.Length) > 0) { }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { problems.Add(ex.Message); }
        return problems;
    }

    /// <summary>Reads every entry in full (which checks each CRC) and returns one message per problem; empty when the archive is intact.</summary>
    public static List<string> Test(string archive, Action<string>? progress = null)
    {
        var problems = new List<string>();
        using var zip = ZipFile.OpenRead(archive);
        var buffer = new byte[1 << 16];
        foreach (var entry in zip.Entries)
        {
            progress?.Invoke(entry.FullName);
            try
            {
                using var input = entry.Open();
                while (input.Read(buffer, 0, buffer.Length) > 0) { }
            }
            catch (InvalidDataException ex) { problems.Add($"{entry.FullName}: {ex.Message}"); }
            catch (IOException ex) { problems.Add($"{entry.FullName}: {ex.Message}"); }
        }
        return problems;
    }
}
