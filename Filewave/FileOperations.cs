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
}
