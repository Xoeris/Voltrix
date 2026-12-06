using System.Diagnostics;
using System.Text.Json;

namespace Voltrix.Filewave;

/// <summary>
/// The Voltrix apps Filewave can open things with, next to whatever the desktop entries offer: XCU (the Voltrix terminal),
/// VoltDoc (IDE, for text/code files), VoltArx (the archiver), VoltMsc (Musify), and Filewave itself (a new window). Each
/// app is found beside this one in the install tree (/usr/lib/voltrix/{terminal,ide,arx,msc,filewave}), or through
/// VOLTRIX_TERMINAL_APP / VOLTRIX_IDE_APP / VOLTRIX_ARX_APP / VOLTRIX_MSC_APP.
/// </summary>
internal static class VoltrixApps
{
    private static readonly string[] PackageSuffixes = [".pkg.tar.zst", ".pkg.tar.xz", ".pkg.tar.gz", ".pkg.tar.bz2", ".pkg.tar.lz4", ".pkg.tar.lzo", ".pkg.tar", ".deb", ".rpm"];

    public static bool IsPackage(string path) =>
        PackageSuffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] ArchiveSuffixes = [".xoarx", ".7z", ".zip", ".jar", ".apk", ".tar", ".tar.gz", ".tgz", ".iso"];

    public static bool IsArchive(string path) =>
        !IsPackage(path) && ArchiveSuffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] AudioSuffixes = [".mp3", ".flac", ".ogg", ".oga", ".opus", ".wav", ".m4a", ".aac", ".wma", ".aiff", ".ape", ".mka"];

    public static bool IsAudio(string path) =>
        AudioSuffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    public static string? IdeExecutable() => Find("VOLTRIX_HIDE_APP", "hide", "HIDE");

    /// <summary>HIDE (Voltrix code editor / IDE) opens text/code files straight away, one tab each.</summary>
    public static void OpenInIde(IEnumerable<string> paths)
    {
        var ide = IdeExecutable() ?? throw new IOException("HIDE is not installed.");
        var start = new ProcessStartInfo(ide) { UseShellExecute = false };
        foreach (var path in paths) start.ArgumentList.Add(path);
        Process.Start(start)?.Dispose();
    }

    public static string? MscExecutable() => Find("VOLTRIX_MSC_APP", "msc", "VoltMsc");

    /// <summary>VoltMsc (Musify on Voltrix) plays the files: the first now, the rest queued.</summary>
    public static void OpenInMsc(IEnumerable<string> paths)
    {
        var msc = MscExecutable() ?? throw new IOException("VoltMsc is not installed.");
        var start = new ProcessStartInfo(msc) { UseShellExecute = false };
        foreach (var path in paths) start.ArgumentList.Add(path);
        Process.Start(start)?.Dispose();
    }

    public static string? ArxExecutable() => Find("VOLTRIX_ARX_APP", "arx", "VoltArx");
    public static string? TerminalExecutable() => Find("VOLTRIX_TERMINAL_APP", "terminal", "Voltrix.Terminal");

    private static string? Find(string environmentVariable, string folder, string executable)
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable(environmentVariable),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", folder, executable)),
            Path.Combine("/usr/lib/voltrix", folder, executable),
        };
        return candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate));
    }

    // ------------------------------------------------------------------ Filewave itself

    /// <summary>A new Filewave window: a folder opens as it is, a file opens its folder with the file selected.</summary>
    public static void OpenInFilewave(string path)
    {
        var self = Environment.ProcessPath ?? throw new IOException("Filewave could not find its own program.");
        var start = new ProcessStartInfo(self) { UseShellExecute = false };
        // Started through "dotnet Filewave.dll" (development), the host is dotnet and the library is the first argument.
        if (Path.GetFileNameWithoutExtension(self) == "dotnet") start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Filewave.dll"));
        start.ArgumentList.Add(path);
        Process.Start(start)?.Dispose();
    }

    // ------------------------------------------------------------------ VoltArx

    public static void OpenInArx(string path)
    {
        var arx = ArxExecutable() ?? throw new IOException("VoltArx is not installed.");
        var start = new ProcessStartInfo(arx) { UseShellExecute = false };
        start.ArgumentList.Add(path);
        Process.Start(start)?.Dispose();
    }

    /// <summary>Launches VoltArx in compress mode for the selected files and folders.</summary>
    public static bool CompressInArx(IEnumerable<string> paths)
    {
        var arx = ArxExecutable();
        if (arx is null) return false;
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p))).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count == 0) return false;
        var start = new ProcessStartInfo(arx) { UseShellExecute = false };
        start.ArgumentList.Add("--compress");
        foreach (var path in list) start.ArgumentList.Add(path);
        Process.Start(start)?.Dispose();
        return true;
    }

    /// <summary>Launches VoltArx in extract mode ("to", "here", or "here-delete") for the selected archive(s).</summary>
    public static bool ExtractInArx(IEnumerable<string> archives, string mode)
    {
        var arx = ArxExecutable();
        if (arx is null) return false;
        var list = archives.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count == 0) return false;
        var flag = mode switch
        {
            "here" => "--extract-here",
            "here-delete" => "--extract-here-delete",
            _ => "--extract-to",
        };
        var start = new ProcessStartInfo(arx) { UseShellExecute = false };
        start.ArgumentList.Add(flag);
        foreach (var path in list) start.ArgumentList.Add(path);
        Process.Start(start)?.Dispose();
        return true;
    }

    /// <summary>Extracts specific archive entries into <paramref name="destination"/> headlessly using VoltArx.</summary>
    public static async Task<(bool Ok, int Written, string? Error)> ExtractFromArxAsync(
        string archive, string baseFolder, IReadOnlyList<string> entries, string destination, CancellationToken cancel = default)
    {
        var arx = ArxExecutable();
        if (arx is null) return (false, 0, "VoltArx is not installed.");

        var manifestPath = Path.Combine(Path.GetTempPath(), $"filewave-arx-extract-{Guid.NewGuid():N}.json");
        try
        {
            var payload = JsonSerializer.Serialize(new { archive, baseFolder, destination, entries });
            await File.WriteAllTextAsync(manifestPath, payload, cancel);

            var start = new ProcessStartInfo(arx)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("--extract-manifest");
            start.ArgumentList.Add(manifestPath);

            using var process = Process.Start(start);
            if (process is null) return (false, 0, "Failed to start VoltArx.");

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancel);
            var stderrTask = process.StandardError.ReadToEndAsync(cancel);
            await process.WaitForExitAsync(cancel);
            var stdout = (await stdoutTask).Trim();
            var stderr = (await stderrTask).Trim();

            if (process.ExitCode != 0)
                return (false, 0, string.IsNullOrEmpty(stderr) ? $"VoltArx exited with code {process.ExitCode}" : stderr);

            return (true, int.TryParse(stdout, out var written) ? written : entries.Count, null);
        }
        finally
        {
            try { if (File.Exists(manifestPath)) File.Delete(manifestPath); } catch { }
        }
    }

    // ------------------------------------------------------------------ XCU

    /// <summary>
    /// A folder opens a terminal there. A program runs in the terminal and waits for a key when it ends, so its output stays
    /// readable. Any other text file is read with <c>xcu read</c> through the pager and leaves a shell in its folder; a binary
    /// file just gets a terminal in its folder.
    /// </summary>
    public static void OpenInXcu(string path)
    {
        if (Directory.Exists(path)) { FileOperations.OpenTerminal(path); return; }
        var directory = Path.GetDirectoryName(path) is { Length: > 0 } parent ? parent : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (IsProgram(path))
        {
            FileOperations.OpenInTerminal(["bash", "-c", RunScript, "_", path], directory);
            return;
        }
        if (LooksLikeText(path)) { FileOperations.OpenInTerminal(["bash", "-c", ReadScript, "_", path], directory); return; }
        FileOperations.OpenTerminal(directory);
    }

    private const string RunScript = "\"$1\"; status=$?; echo; read -r -n1 -s -p \"[exited with code $status] press any key to close\"";
    private const string ReadScript = "pager=${PAGER:-less}; command -v \"$pager\" >/dev/null || pager=cat; vlt.xcu read \"$1\" | \"$pager\"; exec \"${SHELL:-bash}\"";

    public static bool IsProgram(string path)
    {
        try
        {
            const UnixFileMode anyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return File.Exists(path) && !IsArchive(path) && (File.GetUnixFileMode(path) & anyExecute) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return false; }
    }

    /// <summary>No NUL byte in the first 4 KB, like git's own test for binary files.</summary>
    public static bool LooksLikeText(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var buffer = new byte[4096];
            var read = stream.Read(buffer, 0, buffer.Length);
            return Array.IndexOf(buffer, (byte)0, 0, read) < 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
