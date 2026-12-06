using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Musify.Core;

namespace Musify.Cli;

internal static class Program
{
    private static readonly string Help = CliHelp;
    private static Process? _guiProcess;
    private static Process? _headlessProcess;
    private static readonly StringBuilder GuiStartupError = new();

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--headless-server") return await RunHeadlessServerAsync();
        if (args.Length > 0 && !CanStartDesktop() && args[0] is not ("gui" or "start" or "installer" or "uninstaller"))
            Environment.SetEnvironmentVariable("MUSIFY_HEADLESS", "1");

        if (args.Length == 0 || args[0] is "gui" or "start")
        {
            var show = await SingleInstance.SendCommandAsync(new[] { "__show" });
            if (show == null)
            {
                await StartGuiAsync();
                for (int attempt = 0; attempt < 40; attempt++)
                {
                    if (_guiProcess?.HasExited == true) break;
                    await Task.Delay(250);
                    show = await SingleInstance.SendCommandAsync(new[] { "__show" }, timeoutMs: 1000);
                    if (show != null) break;
                }
            }
            if (show == null)
            {
                Console.Error.WriteLine(GuiStartupError.Length > 0
                    ? $"Musify did not start: {GuiStartupError.ToString().Trim()}"
                    : "Musify did not start. Check the desktop app log for details.");
                return 1;
            }
            return 0;
        }

        if (args[0] is "help" or "--help" or "-h")
        {
            Console.WriteLine(Help);
            return 0;
        }

        if (args[0] is "installer" or "uninstaller")
            return RunMaintenanceCommand(args[0], args.Skip(1).ToArray());

        if (args[0] == "daemon" && args.Length > 1 && args[1].Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            var stop = await SingleInstance.SendCommandAsync(new[] { "__shutdown" });
            if (stop == null) { Console.Error.WriteLine("Musify is not running."); return 1; }
            if (!stop.Success && stop.Message.StartsWith("Unknown Musify command", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("The desktop player is open; no headless player was stopped.");
                return 1;
            }
            Console.WriteLine(stop.Message);
            return stop.Success ? 0 : 1;
        }

        var response = await SingleInstance.SendCommandAsync(args);
        if (response == null)
        {
            if (CanStartDesktop())
            {
                await StartGuiAsync();
                await Task.Delay(300);
                if (OperatingSystem.IsLinux() && _guiProcess?.HasExited == true)
                {
                    lock (GuiStartupError) GuiStartupError.Clear();
                    await StartHeadlessServerProcessAsync();
                }
            }
            else await StartHeadlessServerProcessAsync();
            for (int attempt = 0; attempt < 60 && response == null; attempt++)
            {
                if (_guiProcess?.HasExited == true || _headlessProcess?.HasExited == true) break;
                await Task.Delay(250);
                response = await SingleInstance.SendCommandAsync(args, timeoutMs: 1000);
            }
        }

        if (response == null)
        {
            Console.Error.WriteLine(GuiStartupError.Length > 0
                ? $"Musify did not start: {GuiStartupError.ToString().Trim()}"
                : "Musify did not start or accept the command. Check the desktop app log for details.");
            return 1;
        }
        if (response.Success) Console.WriteLine(response.Message);
        else Console.Error.WriteLine(response.Message);
        return response.Success ? 0 : 2;
    }

    private static bool CanStartDesktop() => !OperatingSystem.IsLinux() ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    private static async Task<int> RunHeadlessServerAsync()
    {
        if (!SingleInstance.TryStart()) return 0;
        try
        {
            using var server = await HeadlessMusifyServer.StartAsync();
            var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            SingleInstance.Listen(() => { }, async command =>
            {
                if (command.Length > 0 && command[0] == "__shutdown")
                {
                    shutdown.TrySetResult();
                    return new SingleInstance.CommandResponse(true, "Musify headless player stopped.");
                }
                return await server.ExecuteAsync(command);
            });
            await shutdown.Task;
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Musify headless player failed to start: {ex.Message}");
            return 1;
        }
    }

    private static Task StartHeadlessServerProcessAsync()
    {
        string baseDirectory = AppContext.BaseDirectory;
        string cliAssembly = typeof(Program).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add("--runtimeconfig"); start.ArgumentList.Add(Path.Combine(baseDirectory, "Musify.Cli.runtimeconfig.json"));
        start.ArgumentList.Add("--depsfile"); start.ArgumentList.Add(Path.Combine(baseDirectory, "Musify.Cli.deps.json"));
        start.ArgumentList.Add(cliAssembly);
        start.ArgumentList.Add("--headless-server");
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (GuiStartupError) GuiStartupError.AppendLine(e.Data); };
        if (!process.Start()) throw new InvalidOperationException("Could not start Musify's headless player.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _headlessProcess = process;
        return Task.CompletedTask;
    }

    private static int RunMaintenanceCommand(string kind, string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            Console.WriteLine(kind == "installer"
                ? "Usage: musify.installer run install [--help]"
                : "Usage: musify.uninstaller run uninstall [--help]");
            return 0;
        }
        if (args.Length > 2 && args.Skip(2).Any(a => a is "help" or "--help" or "-h"))
        {
            Console.WriteLine(kind == "installer"
                ? "Usage: musify.installer run install"
                : "Usage: musify.uninstaller run uninstall");
            return 0;
        }

        string expectedAction = kind == "installer" ? "install" : "uninstall";
        if (args.Length < 2 || !args[0].Equals("run", StringComparison.OrdinalIgnoreCase) ||
            !args[1].Equals(expectedAction, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Usage: musify.{kind} run {expectedAction}");
            return 2;
        }

        string? executable = kind == "installer" ? FindInstallerExecutable() : FindUninstallerExecutable();
        if (executable == null)
        {
            Console.Error.WriteLine(kind == "installer"
                ? "Musify installer was not found. Build it with Builder's Musify installer task, or set MUSIFY_INSTALLER_PATH."
                : "Musify uninstaller was not found. Install Musify first.");
            return 1;
        }

        if (args.Contains("--dry-run", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine($"Would open: {executable}");
            return 0;
        }

        try
        {
            bool shellExecute = OperatingSystem.IsWindows();
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = shellExecute,
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                RedirectStandardOutput = !shellExecute,
                RedirectStandardError = !shellExecute,
            };
            foreach (string argument in args.Skip(2)) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process == null) throw new InvalidOperationException("The operating system did not start the installer process.");
            if (!shellExecute)
            {
                process.BeginOutputReadLine();
                var stderr = process.StandardError.ReadToEndAsync();
                if (process.WaitForExit(1500) && process.ExitCode != 0)
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr.Result) ? $"Installer exited with code {process.ExitCode}." : stderr.Result.Trim());
            }
            Console.WriteLine($"Opened Musify {kind}.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not open Musify {kind}: {ex.Message}");
            return 1;
        }
    }

    private static string? FindInstallerExecutable()
    {
        string? configured = Environment.GetEnvironmentVariable("MUSIFY_INSTALLER_PATH");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return Path.GetFullPath(configured);
        string? workspace = FindWorkspaceRoot(Environment.CurrentDirectory) ?? FindWorkspaceRoot(AppContext.BaseDirectory);
        if (workspace == null) return null;

        string versionFile = Path.Combine(workspace, "applications", "Musify", "desktop", "VERSION.md");
        string version = File.Exists(versionFile) ? File.ReadLines(versionFile).FirstOrDefault()?.Trim() ?? "" : "";
        string rid = RuntimeInformation.RuntimeIdentifier;
        string suffix = rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase) ? ".exe" : "";
        string? appRid = rid.StartsWith("win-") ? "win-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
            : rid.StartsWith("osx-") ? "osx-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
            : "linux-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        string output = Path.Combine(workspace, "outputs", "Musify-Installer", $"Release-v{version}",
            rid.StartsWith("win-") ? "windows-avalonia-cs" : rid.StartsWith("osx-") ? "macos-avalonia-cs" : "linux-avalonia-cs", "release");
        if (appRid == null || !Directory.Exists(output)) return null;
        string fileName = $"Musify-Installer-{appRid}{suffix}";
        string candidate = Path.Combine(output, appRid, fileName);
        if (File.Exists(candidate)) return candidate;
        candidate = Path.Combine(output, fileName);
        return File.Exists(candidate) ? candidate : null;
    }

    private static string? FindWorkspaceRoot(string start)
    {
        try
        {
            for (var current = new DirectoryInfo(Path.GetFullPath(start)); current != null; current = current.Parent)
                if (Directory.Exists(Path.Combine(current.FullName, "applications")) || Directory.Exists(Path.Combine(current.FullName, "projects")))
                    return current.FullName;
        }
        catch { }
        return null;
    }

    private static string? FindUninstallerExecutable()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string uninstaller = OperatingSystem.IsWindows() ? "uninstall.exe" : "uninstall";
        var candidates = new List<string>
        {
            Path.Combine(home, ".local", "opt", "Musify", uninstaller),
            Path.Combine("/opt", "Musify", uninstaller),
            Path.Combine(home, "Applications", "Musify", uninstaller),
            Path.Combine("/Applications", "Musify", uninstaller),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Musify", uninstaller),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Musify", uninstaller),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static async Task StartGuiAsync()
    {
        string appAssembly = typeof(Musify.App).Assembly.Location;
        string baseDirectory = AppContext.BaseDirectory;
        string runtimeConfig = Path.Combine(baseDirectory, "Musify.Cli.runtimeconfig.json");
        string dependencies = Path.Combine(baseDirectory, "Musify.Cli.deps.json");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add("--runtimeconfig");
        start.ArgumentList.Add(runtimeConfig);
        start.ArgumentList.Add("--depsfile");
        start.ArgumentList.Add(dependencies);
        start.ArgumentList.Add(appAssembly);
        start.ArgumentList.Add("--cli-server");

        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (GuiStartupError) GuiStartupError.AppendLine(e.Data); };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("Could not start Musify.");
            _guiProcess = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await Task.Delay(150);
        }
        catch (Exception ex)
        {
            process.Dispose();
            throw new InvalidOperationException($"Could not start Musify: {ex.Message}", ex);
        }
    }

    private const string CliHelp = """
        Usage: musify <command>
          gui | start                              Open or show Musify
          daemon stop                              Stop the headless player
          installer run install [--dry-run]        Open or locate the Musify installation wizard
          uninstaller run uninstall [--dry-run]     Open or locate the Musify removal wizard
          play "artist,title" | play <file>        Play a library track or audio file
          play playlist <name>                     Play a playlist
          pause | resume | playback pause|resume | stop | next | previous | status
          search <terms>                           Search title, artist, album and path
          queue [add "artist,title"]               Show or extend the queue
          seek <seconds|mm:ss|hh:mm:ss>             Seek in the current track
          volume <0-200> | shuffle [on|off|toggle] | repeat <off|all|one> | like
          scan | refresh                            Scan folders or refresh metadata
          folders | folder add|remove <path>       Manage monitored music folders
          playlist list|create|rename|delete|add|import|export ...
        """;
}
