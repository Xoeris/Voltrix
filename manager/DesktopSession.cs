namespace VoltMgr;

internal sealed record DesktopSession(string Id, string Name, string Command, string DesktopNames)
{
    public override string ToString() => Name;

    public static IReadOnlyList<DesktopSession> Discover()
    {
        var sessions = new Dictionary<string, DesktopSession>(StringComparer.Ordinal);
        // Read system session entries, not data from another account.
        foreach (var directory in new[] { "/usr/share/wayland-sessions", "/usr/local/share/wayland-sessions" })
        {
            if (!Directory.Exists(directory)) continue;
            string[] entries;
            try { entries = Directory.GetFiles(directory, "*.desktop"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in entries)
            {
                try
                {
                    var values = new Dictionary<string, string>();
                    var inEntry = false;
                    foreach (var raw in File.ReadLines(file))
                    {
                        var line = raw.Trim();
                        if (line.StartsWith('[')) { inEntry = line == "[Desktop Entry]"; continue; }
                        var separator = line.IndexOf('=');
                        if (inEntry && separator > 0 && !line.StartsWith('#')) values[line[..separator]] = line[(separator + 1)..];
                    }
                    if (values.GetValueOrDefault("Hidden") == "true" || !values.TryGetValue("Exec", out var command) || string.IsNullOrWhiteSpace(command)) continue;
                    var id = Path.GetFileNameWithoutExtension(file);
                    sessions[id] = new(id, values.GetValueOrDefault("Name", id), command, values.GetValueOrDefault("DesktopNames", id).TrimEnd(';').Replace(';', ':'));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return sessions.Values
            .OrderBy(s => s.Id.Equals("voltrix", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(s => s.Name)
            .ToArray();
    }
}
