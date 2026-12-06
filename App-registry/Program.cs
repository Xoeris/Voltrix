using Voltrix.AppRegistry;
return ScanCommand.Execute(args);
public static class ScanCommand
{
    public static int Execute(string[] args)
    {
        if (args.Length >= 3 && args[0] == "set" && args[1] == "application" && args[2] == "new")
        {
            if (args.Length != 5) { Console.Error.WriteLine("Usage: vlt set application new \"Name\" \"/path/to/app\""); return 1; }
            try
            {
                var name = args[3].Trim();
                var executable = Path.GetFullPath(args[4]);
                if (name.Length == 0 || name.Any(char.IsControl) || args[4].Any(char.IsControl))
                    throw new ArgumentException("Name and executable path must not contain control characters.");
                if (!Path.IsPathRooted(args[4]) || !File.Exists(executable))
                    throw new ArgumentException("Provide an existing absolute executable path.");
                if ((File.GetUnixFileMode(executable) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
                    throw new ArgumentException("The application file is not executable.");
                var id = "voltrix-custom-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(executable))).ToLowerInvariant()[..24];
                var directory = DesktopAppRegistry.CustomApplicationsPath;
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, id + ".desktop");
                // Desktop Entry quoting has two parsing layers: string escapes,
                // followed by Exec argument quoting. Never invoke a shell.
                var quoted = executable.Replace("\\", "\\\\\\\\").Replace("\"", "\\\\\"").Replace("`", "\\\\`").Replace("$", "\\\\$").Replace("%", "%%");
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, $"[Desktop Entry]\nType=Application\nName={name.Replace("\\", "\\\\")}\nExec=\"{quoted}\"\nTerminal=false\nCategories=Utility;\nStartupWMClass={Path.GetFileNameWithoutExtension(executable)}\n");
                File.Move(temp, path, true);
                DesktopAppRegistry.Rebuild(true);
                Console.WriteLine($"[Voltrix] Registered {name}; App Drawer reload queued.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine("[Voltrix] Registration failed: " + error.Message); return 1; }
        }
        if (args.Length < 2 || args.Length > 3 || args[0] != "scan" || args[1] != "applications" || (args.Length == 3 && args[2] is not ("refresh" or "force")))
        { Console.Error.WriteLine("Usage: vlt scan applications [refresh|force]"); return 1; }
        var mode = args.Length == 3 ? args[2] : "incremental";
        Console.WriteLine("[Voltrix] " + (mode == "force" ? "Performing full application scan..." : mode == "refresh" ? "Refreshing application registry..." : "Scanning installed applications..."));
        try
        {
            var result = DesktopAppRegistry.Rebuild(mode != "incremental");
            Console.WriteLine($"[Voltrix] {result.Snapshot.Entries.Count(DesktopAppRegistry.Visible)} applications indexed.");
            Console.WriteLine("[Voltrix] " + (!result.Changed ? "No changes detected." : mode == "force" ? "Registry rebuilt successfully; launcher reload queued." : "Registry updated; launcher reload queued."));
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine($"[Voltrix] Scan failed; previous cache preserved: {ex.Message}"); return 1; }
    }
}
