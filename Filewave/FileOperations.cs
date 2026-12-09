using System.Diagnostics;
using System.Text;

namespace Voltrix.Filewave;

/// <summary>Copy, move, trash and delete helpers. All methods throw IOException-family errors to the caller.</summary>
internal static class FileOperations
{
    public static string UniquePath(string directory, string name)
    {
        var candidate = Path.Combine(directory, name);
        if (!Exists(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        if (stem.Length == 0) { stem = name; extension = ""; }
        for (var i = 1; ; i++)
        {
            var suffix = i == 1 ? " (copy)" : $" (copy {i})";
            candidate = Path.Combine(directory, stem + suffix + extension);
            if (!Exists(candidate)) return candidate;
        }
    }

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    public static void Copy(string source, string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var link = new FileInfo(source).LinkTarget;
        if (link is not null) { File.CreateSymbolicLink(destination, link); return; }
        if (Directory.Exists(source))
        {
            var normalizedSource = Path.GetFullPath(source).TrimEnd('/') + "/";
            if ((Path.GetFullPath(destination).TrimEnd('/') + "/").StartsWith(normalizedSource, StringComparison.Ordinal))
                throw new IOException("A folder cannot be copied into itself.");
            Directory.CreateDirectory(destination);
            foreach (var entry in Directory.EnumerateFileSystemEntries(source))
                Copy(entry, Path.Combine(destination, Path.GetFileName(entry)), token);
            try { File.SetUnixFileMode(destination, File.GetUnixFileMode(source)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
        }
        else File.Copy(source, destination, overwrite: false);
    }

    /// <summary>Copies like <see cref="Copy"/> but reports every chunk written. A file that is cancelled or fails part way is removed again.</summary>
    public static void CopyWithProgress(string source, string destination, Action<long> written, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var link = new FileInfo(source).LinkTarget;
        if (link is not null) { File.CreateSymbolicLink(destination, link); return; }
        if (Directory.Exists(source))
        {
            var normalizedSource = Path.GetFullPath(source).TrimEnd('/') + "/";
            if ((Path.GetFullPath(destination).TrimEnd('/') + "/").StartsWith(normalizedSource, StringComparison.Ordinal))
                throw new IOException("A folder cannot be copied into itself.");
            Directory.CreateDirectory(destination);
            foreach (var entry in Directory.EnumerateFileSystemEntries(source))
                CopyWithProgress(entry, Path.Combine(destination, Path.GetFileName(entry)), written, token);
            try { File.SetUnixFileMode(destination, File.GetUnixFileMode(source)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
            return;
        }
        var buffer = new byte[1 << 20];
        var created = false;
        var completed = false;
        try
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.None);
            created = true;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
                written(read);
            }
            output.Flush();
            completed = true;
        }
        finally
        {
            // Only remove what this call created; a pre-existing file at the destination is never touched.
            if (created && !completed) { try { File.Delete(destination); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
        try { File.SetUnixFileMode(destination, File.GetUnixFileMode(source)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
    }

    /// <summary>Bytes an item will copy (files, and every file inside a folder); symbolic links count as 0.</summary>
    public static long SizeOf(string path, CancellationToken token)
    {
        if (new FileInfo(path).LinkTarget is not null) return 0;
        if (Directory.Exists(path)) return DirectorySize(path, token);
        return File.Exists(path) ? new FileInfo(path).Length : 0;
    }

    public static void Move(string source, string destination)
    {
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.Ordinal)) return;
        try
        {
            if (Directory.Exists(source) && new FileInfo(source).LinkTarget is null) Directory.Move(source, destination);
            else File.Move(source, destination);
        }
        catch (IOException) when (Exists(source) && !Exists(destination))
        {
            // Different file system: copy then remove.
            Copy(source, destination);
            Delete(source);
        }
    }

    public static void Delete(string path)
    {
        if (new FileInfo(path).LinkTarget is not null || File.Exists(path)) File.Delete(path);
        else if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    public static string TrashRoot
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".local/share");
            return Path.Combine(dataHome, "Trash");
        }
    }

    /// <summary>Moves a path to the XDG trash (freedesktop.org layout) and returns its original and trash paths for Undo/Restore.</summary>
    public static (string OriginalPath, string TrashFilePath, string TrashInfoPath) TrashWithRecord(string path)
    {
        var fullOriginal = Path.GetFullPath(path.TrimEnd('/'));
        var trash = TrashRoot;
        var files = Path.Combine(trash, "files");
        var info = Path.Combine(trash, "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);
        var target = UniquePath(files, Path.GetFileName(fullOriginal));
        var name = Path.GetFileName(target);
        var infoPath = Path.Combine(info, name + ".trashinfo");
        var infoText = new StringBuilder()
            .AppendLine("[Trash Info]")
            .AppendLine("Path=" + Uri.EscapeDataString(fullOriginal).Replace("%2F", "/"))
            .AppendLine("DeletionDate=" + DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss"))
            .ToString();
        File.WriteAllText(infoPath, infoText);
        try { Move(fullOriginal, target); }
        catch { try { File.Delete(infoPath); } catch { } throw; }
        return (fullOriginal, target, infoPath);
    }

    /// <summary>Moves a path to the XDG trash.</summary>
    public static void Trash(string path) => TrashWithRecord(path);

    /// <summary>Reads the original path recorded in a trashed item's .trashinfo metadata file, or null if unavailable.</summary>
    public static string? ReadTrashOriginalPath(string trashFilePath)
    {
        try
        {
            var name = Path.GetFileName(trashFilePath.TrimEnd('/'));
            var infoPath = Path.Combine(TrashRoot, "info", name + ".trashinfo");
            if (!File.Exists(infoPath)) return null;
            foreach (var line in File.ReadLines(infoPath))
            {
                if (!line.StartsWith("Path=", StringComparison.Ordinal)) continue;
                var raw = Uri.UnescapeDataString(line["Path=".Length..].Trim());
                if (string.IsNullOrWhiteSpace(raw)) return null;
                return Path.IsPathRooted(raw)
                    ? raw
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), raw);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UriFormatException) { }
        return null;
    }

    /// <summary>Restores a trashed item back to its original path (or Home if metadata is missing), picking a unique name on conflict.</summary>
    public static string RestoreFromTrash(string trashFilePath, string? explicitOriginalPath = null)
    {
        var original = explicitOriginalPath ?? ReadTrashOriginalPath(trashFilePath);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var destDir = !string.IsNullOrWhiteSpace(original) ? (Path.GetDirectoryName(original.TrimEnd('/')) ?? home) : home;
        var destName = !string.IsNullOrWhiteSpace(original) ? Path.GetFileName(original.TrimEnd('/')) : Path.GetFileName(trashFilePath.TrimEnd('/'));
        if (string.IsNullOrWhiteSpace(destName)) destName = "Restored";
        Directory.CreateDirectory(destDir);
        var destination = Exists(Path.Combine(destDir, destName)) ? UniquePath(destDir, destName) : Path.Combine(destDir, destName);
        Move(trashFilePath, destination);
        try
        {
            var infoPath = Path.Combine(TrashRoot, "info", Path.GetFileName(trashFilePath.TrimEnd('/')) + ".trashinfo");
            if (File.Exists(infoPath)) File.Delete(infoPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return destination;
    }

    public static long DirectorySize(string path, CancellationToken token)
    {
        long total = 0;
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    if (entry.LinkTarget is not null) continue;
                    if (entry is DirectoryInfo) pending.Push(entry.FullName);
                    else if (entry is FileInfo file) total += file.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return total;
    }

    public static void Open(string path)
    {
        var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(path);
        using var process = Process.Start(start);
        if (process is null) throw new IOException("xdg-open could not be started.");
    }

    /// <summary>Runs <paramref name="command"/> inside a Voltrix Terminal (used for "Open with" apps that need a terminal).</summary>
    public static void OpenInTerminal(IReadOnlyList<string> command, string directory)
    {
        var executable = TerminalExecutable();
        var start = executable is not null
            ? new ProcessStartInfo(executable) { UseShellExecute = false }
            : new ProcessStartInfo("kitty") { UseShellExecute = false, WorkingDirectory = directory };
        if (executable is not null)
        {
            start.ArgumentList.Add("--working-directory");
            start.ArgumentList.Add(directory);
        }
        start.ArgumentList.Add(executable is not null ? "-e" : "--");
        foreach (var argument in command) start.ArgumentList.Add(argument);
        Process.Start(start)?.Dispose();
    }

    private static string? TerminalExecutable()
    {
        var baseDirectory = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_TERMINAL_APP"),
            Path.GetFullPath(Path.Combine(baseDirectory, "../terminal/Voltrix.Terminal")),
            Path.GetFullPath(Path.Combine(baseDirectory, "../../../../terminal/bin/Release/net8.0/Voltrix.Terminal"))
        };
        return candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate));
    }

    /// <summary>Opens a Voltrix Terminal (or another terminal as a fallback) in <paramref name="directory"/>.</summary>
    public static void OpenTerminal(string directory)
    {
        var baseDirectory = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_TERMINAL_APP"),
            Path.GetFullPath(Path.Combine(baseDirectory, "../terminal/Voltrix.Terminal")),
            Path.GetFullPath(Path.Combine(baseDirectory, "../../../../terminal/bin/Release/net8.0/Voltrix.Terminal"))
        };
        var executable = candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate));
        ProcessStartInfo start;
        if (executable is not null)
        {
            start = new ProcessStartInfo(executable) { UseShellExecute = false };
            start.ArgumentList.Add("--working-directory");
            start.ArgumentList.Add(directory);
        }
        else
        {
            start = new ProcessStartInfo("kitty") { UseShellExecute = false, WorkingDirectory = directory };
        }
        Process.Start(start)?.Dispose();
    }

    // ------------------------------------------------------------------ Split & Merge (MT Manager style)

    private static readonly System.Text.RegularExpressions.Regex SplitPartRegex =
        new(@"^(?<base>.+?)(?<sep>\.(?:part|split)?)(?<num>\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Formats the output part filename for index <paramref name="partIndex"/> (1-based).
    /// Supports MT Manager / 7-Zip style `.001` (zero-padded to at least 3 digits) and `.part1`.
    /// </summary>
    public static string FormatSplitPartName(string baseFileName, int partIndex, int totalParts, bool dotNumericNaming)
    {
        if (dotNumericNaming)
        {
            var digits = Math.Max(3, totalParts.ToString().Length);
            return $"{baseFileName}.{partIndex.ToString().PadLeft(digits, '0')}";
        }
        return $"{baseFileName}.part{partIndex}";
    }

    /// <summary>
    /// If <paramref name="filePath"/> looks like a split part (e.g. `archive.zip.001`, `video.mp4.part1`),
    /// scans the same directory for all sibling parts with the same base and separator, sorted numerically.
    /// Returns null if fewer than 2 parts exist.
    /// </summary>
    public static (List<string> Parts, string SuggestedOutputName)? DetectSplitSeries(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
        var dir = Path.GetDirectoryName(filePath);
        var name = Path.GetFileName(filePath);
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(name)) return null;

        var m = SplitPartRegex.Match(name);
        if (!m.Success) return null;

        var baseName = m.Groups["base"].Value;
        var sep = m.Groups["sep"].Value;
        var matches = new List<(string Path, long Num)>();
        try
        {
            foreach (var entry in Directory.EnumerateFiles(dir))
            {
                var fn = Path.GetFileName(entry);
                var em = SplitPartRegex.Match(fn);
                if (!em.Success) continue;
                if (!string.Equals(em.Groups["base"].Value, baseName, StringComparison.Ordinal)) continue;
                if (!string.Equals(em.Groups["sep"].Value, sep, StringComparison.OrdinalIgnoreCase)) continue;
                if (long.TryParse(em.Groups["num"].Value, out var n))
                    matches.Add((entry, n));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }

        if (matches.Count < 2) return null;
        matches.Sort((a, b) => a.Num != b.Num ? a.Num.CompareTo(b.Num) : string.CompareOrdinal(a.Path, b.Path));
        return (matches.Select(x => x.Path).ToList(), baseName);
    }

    /// <summary>Suggests a clean output filename for merging an ordered list of files.</summary>
    public static string SuggestMergedName(IReadOnlyList<string> parts)
    {
        if (parts.Count == 0) return "merged.bin";
        var firstName = Path.GetFileName(parts[0]);
        var m = SplitPartRegex.Match(firstName);
        if (m.Success) return m.Groups["base"].Value;
        var stem = Path.GetFileNameWithoutExtension(firstName);
        var ext = Path.GetExtension(firstName);
        return string.IsNullOrEmpty(stem) ? firstName + ".merged" : $"{stem}_merged{ext}";
    }

    /// <summary>Natural numeric filename comparator so `part2` sorts before `part10`.</summary>
    public static int NaturalCompare(string a, string b)
    {
        int ia = 0, ib = 0;
        while (ia < a.Length && ib < b.Length)
        {
            if (char.IsDigit(a[ia]) && char.IsDigit(b[ib]))
            {
                int sa = ia, sb = ib;
                while (ia < a.Length && char.IsDigit(a[ia])) ia++;
                while (ib < b.Length && char.IsDigit(b[ib])) ib++;
                var na = a.AsSpan(sa, ia - sa).TrimStart('0');
                var nb = b.AsSpan(sb, ib - sb).TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                var cmp = na.CompareTo(nb, StringComparison.Ordinal);
                if (cmp != 0) return cmp;
            }
            else
            {
                var cmp = char.ToUpperInvariant(a[ia]).CompareTo(char.ToUpperInvariant(b[ib]));
                if (cmp != 0) return cmp;
                ia++; ib++;
            }
        }
        return a.Length.CompareTo(b.Length);
    }

    /// <summary>
    /// Streams <paramref name="source"/> into sequential part files of size <paramref name="chunkSize"/> bytes.
    /// Removes all partially created parts if cancelled or if an I/O error occurs.
    /// </summary>
    public static List<string> SplitFileWithProgress(
        string source,
        string outputDirectory,
        long chunkSize,
        bool dotNumericNaming,
        Action<string, long> onProgress,
        CancellationToken token)
    {
        if (chunkSize <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSize), "Chunk size must be greater than zero.");
        if (!File.Exists(source)) throw new FileNotFoundException("Source file not found.", source);
        Directory.CreateDirectory(outputDirectory);

        var fileInfo = new FileInfo(source);
        var totalSize = fileInfo.Length;
        var totalParts = totalSize == 0 ? 1 : (int)((totalSize + chunkSize - 1) / chunkSize);
        if (totalParts > 2000) throw new IOException($"Too many output parts ({totalParts}). Choose a larger chunk size (max 2000 parts).");

        var baseName = Path.GetFileName(source);
        var created = new List<string>(totalParts);
        var buffer = new byte[1 << 20]; // 1 MiB streaming buffer
        var completed = false;
        try
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            long remainingTotal = totalSize;
            for (var part = 1; part <= totalParts; part++)
            {
                token.ThrowIfCancellationRequested();
                var partName = FormatSplitPartName(baseName, part, totalParts, dotNumericNaming);
                var partPath = Path.Combine(outputDirectory, partName);
                onProgress(partName, 0);

                using var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.None);
                created.Add(partPath);
                long remainingPart = Math.Min(chunkSize, remainingTotal);
                while (remainingPart > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var toRead = (int)Math.Min(buffer.Length, remainingPart);
                    var read = input.Read(buffer, 0, toRead);
                    if (read <= 0) break;
                    output.Write(buffer, 0, read);
                    remainingPart -= read;
                    remainingTotal -= read;
                    onProgress(partName, read);
                }
                output.Flush();
            }
            completed = true;
            return created;
        }
        finally
        {
            if (!completed)
            {
                foreach (var p in created)
                {
                    try { if (File.Exists(p)) File.Delete(p); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }

    /// <summary>
    /// Streams <paramref name="parts"/> sequentially into <paramref name="outputPath"/>.
    /// Removes the partial output file if cancelled or if an I/O error occurs.
    /// </summary>
    public static void MergeFilesWithProgress(
        IReadOnlyList<string> parts,
        string outputPath,
        Action<string, long> onProgress,
        CancellationToken token)
    {
        if (parts.Count == 0) throw new ArgumentException("No files to merge.", nameof(parts));
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        var buffer = new byte[1 << 20]; // 1 MiB streaming buffer
        var created = false;
        var completed = false;
        try
        {
            using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.None);
            created = true;
            foreach (var part in parts)
            {
                token.ThrowIfCancellationRequested();
                var partName = Path.GetFileName(part);
                onProgress(partName, 0);
                using var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    onProgress(partName, read);
                }
            }
            output.Flush();
            completed = true;
        }
        finally
        {
            if (created && !completed)
            {
                try { if (File.Exists(outputPath)) File.Delete(outputPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
