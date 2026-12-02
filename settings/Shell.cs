using System.Diagnostics;

namespace Voltrix.Settings;

internal readonly record struct CommandResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
    public string Message => (Ok ? Output : (Error.Length > 0 ? Error : Output)).Trim();
}

internal static class Shell
{
    public static async Task<CommandResult> RunAsync(string executable, params string[] arguments) =>
        await RunAsync(TimeSpan.FromSeconds(15), executable, arguments);

    public static async Task<CommandResult> RunAsync(TimeSpan timeout, string executable, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return new CommandResult(-1, "", $"Could not start {executable}.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var cancel = new CancellationTokenSource(timeout);
            try { await process.WaitForExitAsync(cancel.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return new CommandResult(-1, "", $"{executable} did not finish in time.");
            }
            return new CommandResult(process.ExitCode, await stdout, await stderr);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return new CommandResult(-1, "", ex.Message);
        }
    }

    /// <summary>Runs a command with <paramref name="input"/> on standard input (for secrets that must stay off the command line).</summary>
    public static async Task<CommandResult> RunAsync(TimeSpan timeout, string executable, string[] unused, string input, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return new CommandResult(-1, "", $"Could not start {executable}.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
            using var cancel = new CancellationTokenSource(timeout);
            try { await process.WaitForExitAsync(cancel.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return new CommandResult(-1, "", $"{executable} did not finish in time.");
            }
            return new CommandResult(process.ExitCode, await stdout, await stderr);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return new CommandResult(-1, "", ex.Message);
        }
    }

    /// <summary>Runs the Voltrix commander. The command is `vlt` (the old `voltrix` command was removed).</summary>
    public static Task<CommandResult> Vlt(params string[] arguments) => RunAsync("vlt", arguments);

    public static bool Exists(string executable) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Any(directory => File.Exists(Path.Combine(directory, executable)));
}
