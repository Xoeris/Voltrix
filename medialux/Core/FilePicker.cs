using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Medialux.Core;

/// <summary>
/// File / folder picking that survives a broken desktop portal. Order tried:
/// 1. Avalonia's StorageProvider (xdg-desktop-portal FileChooser, or Avalonia's managed dialog);
/// 2. Filewave (Voltrix's chooser) run directly; 3. kdialog (Dolphin/KDE); 4. zenity.
/// A step that throws, or returns nothing almost instantly (a portal that is down answers at once, a real
/// dialog never closes that fast), hands over to the next one. A user cancel from any step ends the chain.
/// </summary>
public static class FilePicker
{
    private static readonly TimeSpan InstantFailure = TimeSpan.FromMilliseconds(400);
    private const string FilewavePath = "/usr/lib/voltrix/filewave/Filewave";

    public static async Task<string?> OpenFileAsync(Window window, string title, string filterName, params string[] globs)
    {
        var started = Stopwatch.StartNew();
        try
        {
            var type = new FilePickerFileType(filterName) { Patterns = globs };
            var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = new[] { type } });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) return path;
            if (started.Elapsed > InstantFailure) return null;      // the user closed a real dialog
        }
        catch (Exception ex) { Log("avalonia open", ex); }
        return await ExternalAsync(Mode.File, title, filterName, globs, null, null);
    }

    public static async Task<string?> SaveFileAsync(Window window, string title, string suggestedName, string extension, string filterName)
    {
        var started = Stopwatch.StartNew();
        var glob = "*." + extension;
        try
        {
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title, SuggestedFileName = suggestedName, DefaultExtension = extension,
                FileTypeChoices = new[] { new FilePickerFileType(filterName) { Patterns = new[] { glob } } },
            });
            var path = file?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) return path;
            if (started.Elapsed > InstantFailure) return null;
        }
        catch (Exception ex) { Log("avalonia save", ex); }
        var chosen = await ExternalAsync(Mode.Save, title, filterName, new[] { glob }, suggestedName, null);
        if (!string.IsNullOrEmpty(chosen) && string.IsNullOrEmpty(Path.GetExtension(chosen))) chosen += "." + extension;
        return chosen;
    }

    public static async Task<string?> OpenFolderAsync(Window window, string title)
    {
        var started = Stopwatch.StartNew();
        try
        {
            var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
            var path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) return path;
            if (started.Elapsed > InstantFailure) return null;
        }
        catch (Exception ex) { Log("avalonia folder", ex); }
        return await ExternalAsync(Mode.Folder, title, "", Array.Empty<string>(), null, null);
    }

    private enum Mode { File, Save, Folder }

    private static async Task<string?> ExternalAsync(Mode mode, string title, string filterName, string[] globs, string? name, string? start)
    {
        if (!OperatingSystem.IsLinux()) return null;
        start ??= Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) is { Length: > 0 } music && Directory.Exists(music)
            ? music : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        foreach (var (exe, args) in Candidates(mode, title, filterName, globs, name, start))
        {
            if (exe is null) continue;
            var result = await RunAsync(exe, args);
            if (result.Started) return result.Path;                // found a working chooser: its answer (or cancel) is final
        }
        return null;
    }

    private static IEnumerable<(string? Exe, string[] Args)> Candidates(Mode mode, string title, string filterName, string[] globs, string? name, string start)
    {
        // Filewave (Voltrix): --pick file|save|folder, one space-separated glob list, prints the chosen path.
        var fw = new List<string> { "--title", title, "--pick", mode switch { Mode.Save => "save", Mode.Folder => "folder", _ => "file" } };
        if (mode == Mode.Save && !string.IsNullOrEmpty(name)) { fw.Add("--name"); fw.Add(name); }
        if (mode != Mode.Folder && globs.Length > 0) { fw.Add("--filter"); fw.Add(string.Join(' ', globs)); }
        fw.Add("--start"); fw.Add(start);
        yield return (File.Exists(FilewavePath) ? FilewavePath : Which("Filewave"), fw.ToArray());

        // kdialog (KDE / Dolphin).
        var filter = globs.Length > 0 ? $"{string.Join(' ', globs)}|{filterName}" : "";
        yield return (Which("kdialog"), mode switch
        {
            Mode.Folder => new[] { "--title", title, "--getexistingdirectory", start },
            Mode.Save => new[] { "--title", title, "--getsavefilename", Path.Combine(start, name ?? ""), filter },
            _ => new[] { "--title", title, "--getopenfilename", start, filter },
        });

        // zenity (GTK).
        var z = new List<string> { "--file-selection", "--title=" + title };
        if (mode == Mode.Folder) z.Add("--directory");
        if (mode == Mode.Save) { z.Add("--save"); z.Add("--confirm-overwrite"); z.Add("--filename=" + Path.Combine(start, name ?? "")); }
        else z.Add("--filename=" + start + "/");
        if (mode != Mode.Folder && globs.Length > 0) z.Add($"--file-filter={filterName} | {string.Join(' ', globs)}");
        yield return (Which("zenity"), z.ToArray());
    }

    /// <summary>Started = the program ran and gave a verdict (path chosen, or the user cancelled). False = unusable, try the next.</summary>
    private static async Task<(bool Started, string? Path)> RunAsync(string exe, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var process = Process.Start(psi);
            if (process is null) return (false, null);
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var line = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (process.ExitCode == 0 && !string.IsNullOrEmpty(line)) return (true, line);
            if (process.ExitCode == 1 && string.IsNullOrWhiteSpace(stderr)) return (true, null);   // cancelled
            Log(exe, new Exception($"exit {process.ExitCode}: {stderr.Trim()}"));
            return (false, null);
        }
        catch (Exception ex) { Log(exe, ex); return (false, null); }
    }

    private static string? Which(string program)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, program);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static void Log(string what, Exception ex) => Debug.WriteLine($"FilePicker[{what}]: {ex.Message}");
}
