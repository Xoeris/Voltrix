namespace Voltrix.Settings;

/// <summary>Asks Filewave (picker mode) for a file or folder. Voltrix apps use no other file chooser.</summary>
internal static class FilePicker
{
    private static string? FindFilewave()
    {
        var baseDirectory = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_FILEWAVE_APP"),
            Path.GetFullPath(Path.Combine(baseDirectory, "../Filewave/Filewave")),
            Path.GetFullPath(Path.Combine(baseDirectory, "../../../../../Filewave/bin/Release/net8.0/Filewave"))
        };
        return candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));
    }

    /// <summary>Returns the chosen path, or null if the user cancelled. Throws if Filewave cannot be started.</summary>
    public static async Task<string?> PickAsync(string title, string[] patterns, bool folder = false, string? start = null)
    {
        var filewave = FindFilewave() ?? throw new InvalidOperationException("Filewave was not found, so there is no file chooser. Type the path instead.");
        var arguments = new List<string> { "--pick", folder ? "folder" : "file", "--title", title };
        if (patterns.Length > 0) { arguments.Add("--filter"); arguments.Add(string.Join(' ', patterns)); }
        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start)) { arguments.Add("--start"); arguments.Add(start); }
        var result = await Shell.RunAsync(TimeSpan.FromMinutes(30), filewave, [.. arguments]);
        if (result.ExitCode == 0)
            return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0);
        if (result.ExitCode == 1) return null;      // cancelled
        throw new InvalidOperationException(result.Message.Length > 0 ? result.Message : "The file chooser could not be opened.");
    }
}
