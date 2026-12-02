using System.Diagnostics;
using System.Text;
using Voltrix.AppRegistry;

namespace Voltrix.Filewave;

/// <summary>An installed application that can open a file type.</summary>
/// <param name="Exact">Declares the exact MIME type (otherwise it only handles the same category, e.g. another image format).</param>
public sealed record AppChoice(string Name, string DesktopId, string Exec, bool Terminal, string? WorkingDirectory, bool Exact, bool IsDefault);

/// <summary>
/// "Open with": finds the installed applications whose desktop entries handle a file's type or category and launches
/// them, following the Desktop Entry specification for the Exec line.
/// </summary>
public static class OpenWith
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    // ------------------------------------------------------------------ file type

    public static async Task<string> MimeTypeAsync(string path)
    {
        if (Directory.Exists(path)) return "inode/directory";
        foreach (var (program, arguments) in new[] { ("xdg-mime", new[] { "query", "filetype", path }), ("file", new[] { "-b", "--mime-type", "--", path }) })
        {
            var output = (await RunAsync(program, arguments))?.Trim();
            if (!string.IsNullOrEmpty(output) && output.Contains('/') && !output.Contains(' ')) return output;
        }
        return "application/octet-stream";
    }

    private static async Task<string?> RunAsync(string program, string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return null;
            using var cancel = new CancellationTokenSource(ProbeTimeout);
            var text = await process.StandardOutput.ReadToEndAsync(cancel.Token);
            await process.WaitForExitAsync(cancel.Token);
            return process.ExitCode == 0 ? text : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ installed applications

    /// <summary>Applications for <paramref name="mime"/>: the default first, then exact matches, then the same category.</summary>
    public static async Task<(List<AppChoice> Matching, List<AppChoice> Others)> FindAsync(string mime)
    {
        var defaultId = await DefaultAppAsync(mime);
        return await Task.Run(() => Find(mime, defaultId));
    }

    private static (List<AppChoice>, List<AppChoice>) Find(string mime, string defaultId)
    {
        var category = mime.Split('/')[0];
        var matching = new List<AppChoice>();
        var others = new List<AppChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in DesktopAppRegistry.Load())
        {
            if (!DesktopAppRegistry.Visible(entry)) continue;
            var values = entry.Values;
            var id = System.IO.Path.GetFileName(entry.Path);
            if (!seen.Add(id)) continue;
            var types = values.GetValueOrDefault("MimeType", "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var exact = types.Contains(mime, StringComparer.OrdinalIgnoreCase);
            var sameCategory = !exact && category is not ("application" or "inode") && types.Any(type => type.StartsWith(category + "/", StringComparison.OrdinalIgnoreCase));
            var choice = new AppChoice(values["Name"], id, values["Exec"], values.GetValueOrDefault("Terminal") == "true",
                values.GetValueOrDefault("Path"), exact, string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase));
            (exact || sameCategory || choice.IsDefault ? matching : others).Add(choice);
        }
        matching.Sort((a, b) => a.IsDefault != b.IsDefault ? (a.IsDefault ? -1 : 1)
            : a.Exact != b.Exact ? (a.Exact ? -1 : 1)
            : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        others.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return (matching, others);
    }

    /// <summary>
    /// The application with this desktop id, hidden entries (NoDisplay) included: the default handler of a file type is often one,
    /// for example the entry an AppImage writes for itself.
    /// </summary>
    public static AppChoice? FindById(string desktopId)
    {
        foreach (var entry in DesktopAppRegistry.Load())
        {
            if (!string.Equals(System.IO.Path.GetFileName(entry.Path), desktopId, StringComparison.OrdinalIgnoreCase)) continue;
            var values = entry.Values;
            if (!values.TryGetValue("Name", out var name) || !values.TryGetValue("Exec", out var exec)) continue;
            return new AppChoice(name, desktopId, exec, values.GetValueOrDefault("Terminal") == "true", values.GetValueOrDefault("Path"), true, true);
        }
        return null;
    }

    /// <summary>The desktop id of the default handler for <paramref name="mime"/>, or an empty string when none is set.</summary>
    public static async Task<string> DefaultAppAsync(string mime)
    {
        // `xdg-mime query default` (1.2.x) does not read ~/.config/mimeapps.list when XDG_CURRENT_DESKTOP is an unknown desktop such
        // as Voltrix: it answered with an old handler (chromium) right after `xdg-mime default` had saved another one, so a saved
        // default looked as if it had not been kept. gio merges the same files the way GLib/GTK/Qt apps do, so ask it first.
        if (await RunAsync("gio", ["mime", mime]) is { } text)
        {
            var match = System.Text.RegularExpressions.Regex.Match(text.Split('\n', 2)[0], @"[^\s“”""]+\.desktop");
            return match.Success ? match.Value : "";     // gio answered: no default means no default (do not fall back to the wrong answer)
        }
        return (await RunAsync("xdg-mime", ["query", "default", mime]))?.Trim() ?? "";
    }

    /// <summary>Makes <paramref name="app"/> the default handler for <paramref name="mime"/> (written to ~/.config/mimeapps.list) and checks it was kept.</summary>
    public static async Task<bool> SetDefaultAsync(AppChoice app, string mime)
    {
        if (await RunAsync("xdg-mime", ["default", app.DesktopId, mime]) is null) return false;
        var now = await DefaultAppAsync(mime);
        return string.Equals(now, app.DesktopId, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ launching

    /// <summary>Splits an Exec line into arguments (double quotes and backslash escapes per the Desktop Entry spec).</summary>
    internal static List<string> SplitExec(string exec)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var started = false;
        for (var i = 0; i < exec.Length; i++)
        {
            var c = exec[i];
            if (quoted)
            {
                if (c == '\\' && i + 1 < exec.Length && exec[i + 1] is '"' or '`' or '$' or '\\') current.Append(exec[++i]);
                else if (c == '"') quoted = false;
                else current.Append(c);
            }
            else if (c == '"') { quoted = true; started = true; }
            else if (char.IsWhiteSpace(c))
            {
                if (started) { result.Add(current.ToString()); current.Clear(); started = false; }
            }
            else { current.Append(c); started = true; }
        }
        if (started) result.Add(current.ToString());
        return result;
    }

    /// <summary>Builds one or more command lines for <paramref name="app"/> opening <paramref name="paths"/>.</summary>
    internal static List<List<string>> BuildCommands(AppChoice app, IReadOnlyList<string> paths)
    {
        var template = SplitExec(app.Exec);
        var hasMultiple = template.Any(token => token.Contains("%F") || token.Contains("%U"));
        var hasSingle = template.Any(token => token.Contains("%f") || token.Contains("%u"));
        List<IReadOnlyList<string>> groups = hasMultiple || !hasSingle ? [paths] : paths.Select(path => (IReadOnlyList<string>)new[] { path }).ToList();

        var commands = new List<List<string>>();
        foreach (var group in groups)
        {
            var command = new List<string>();
            foreach (var token in template)
            {
                if (token is "%F" or "%U") { command.AddRange(token == "%U" ? group.Select(ToUri) : group); continue; }
                if (token == "%i" || token is "%d" or "%D" or "%n" or "%N" or "%v" or "%m") continue;
                var text = token
                    .Replace("%%", "\0")
                    .Replace("%f", group[0]).Replace("%u", ToUri(group[0]))
                    .Replace("%F", string.Join(' ', group)).Replace("%U", string.Join(' ', group.Select(ToUri)))
                    .Replace("%c", app.Name).Replace("%k", app.DesktopId)
                    .Replace("%i", "").Replace("%d", "").Replace("%D", "").Replace("%n", "").Replace("%N", "").Replace("%v", "").Replace("%m", "")
                    .Replace("\0", "%");
                command.Add(text);
            }
            // Entries without any file field code still get the files appended, as most launchers do.
            if (!hasMultiple && !hasSingle) command.AddRange(group);
            commands.Add(command);
        }
        return commands;
    }

    private static string ToUri(string path) => new Uri(path).AbsoluteUri;

    public static void Launch(AppChoice app, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        foreach (var command in BuildCommands(app, paths))
        {
            if (command.Count == 0) continue;
            var directory = app.WorkingDirectory is { Length: > 0 } wd && Directory.Exists(wd) ? wd
                : Path.GetDirectoryName(paths[0]) is { Length: > 0 } parent && Directory.Exists(parent) ? parent
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (app.Terminal) { FileOperations.OpenInTerminal(command, directory); continue; }
            var start = new ProcessStartInfo(command[0]) { UseShellExecute = false, WorkingDirectory = directory };
            foreach (var argument in command.Skip(1)) start.ArgumentList.Add(argument);
            Process.Start(start)?.Dispose();
        }
    }
}
