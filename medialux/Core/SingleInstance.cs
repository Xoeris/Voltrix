using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Medialux.Core;

/// <summary>
/// Keeps one Medialux running. A second launch (Start menu, shortcut, taskbar) does not start another copy with its own
/// player: it asks the running Medialux to show its window again, in the state it was hidden in, and exits.
/// </summary>
public static class SingleInstance
{
    private static string Id => string.Equals(Environment.GetEnvironmentVariable("MEDIALUX_HEADLESS"), "1", StringComparison.Ordinal)
        ? "Xoeris.Medialux.HeadlessInstance"
        : "Xoeris.Medialux.SingleInstance";
    private static Mutex? _mutex;

    public sealed record CommandRequest(string[] Arguments);
    public sealed record CommandResponse(bool Success, string Message);

    /// <summary>True for the first Medialux. Otherwise the running one has been asked to show itself.</summary>
    /// <param name="signalShow">False when the caller sends a command right after: the listener takes one connection at a
    /// time and drops a second one that arrives while it handles the first.</param>
    public static bool TryStart(bool signalShow = true)
    {
        _mutex = new Mutex(initiallyOwned: true, Id, out bool first);
        if (first) return true;
        if (!signalShow) return false;
        try
        {
            // This launch came from the user (taskbar, Start menu), so Windows lets it take the foreground. Hand that
            // right to the running Medialux; without it Windows only flashes its taskbar button instead of showing it.
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1);
            using var pipe = new NamedPipeClientStream(".", Id, PipeDirection.Out);
            pipe.Connect(2000);
            pipe.WriteByte(1);
        }
        catch { }
        return false;
    }

    public static async Task<CommandResponse?> SendCommandAsync(string[] arguments, int timeoutMs = 1500)
    {
        using var pipe = new NamedPipeClientStream(".", Id, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(timeoutMs);
        try
        {
            await pipe.ConnectAsync(timeout.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(JsonSerializer.Serialize(new CommandRequest(arguments)));
            string? response = await reader.ReadLineAsync(timeout.Token);
            return response == null ? null : JsonSerializer.Deserialize<CommandResponse>(response);
        }
        catch (TimeoutException) { return null; }
        catch (OperationCanceledException) { return null; }
        catch (IOException) { return null; }
    }

    /// <summary>
    /// The pipe's permissions are set explicitly, so the signed-in user can always send to it.
    /// </summary>
    private static NamedPipeServerStream CreateServer()
    {
        if (!OperatingSystem.IsWindows()) return new NamedPipeServerStream(Id, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var security = new PipeSecurity();
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        // The signed-in user may read/write. (A lower integrity label would need a privilege Medialux doesn't hold, so an
        // administrator Medialux still can't be reached from a normal launch: the installer starts Medialux unelevated.)
        security.SetSecurityDescriptorSddlForm($"D:(A;;GRGW;;;{user.Value})(A;;GA;;;SY)");
        return NamedPipeServerStreamAcl.Create(Id, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Handles window-show requests and JSON CLI commands from other Medialux processes.</summary>
    public static void Listen(Action onShow, Func<string[], Task<CommandResponse>> onCommand) => new Thread(() =>
    {
        while (true)
        {
            try
            {
                using var pipe = CreateServer();
                pipe.WaitForConnection();
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                string? line = reader.ReadLine();
                if (line == "1")
                {
                    onShow();
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    try
                    {
                        var request = JsonSerializer.Deserialize<CommandRequest>(line);
                        var response = request?.Arguments == null
                            ? new CommandResponse(false, "Invalid Medialux command request.")
                            : onCommand(request.Arguments).GetAwaiter().GetResult();
                        writer.WriteLine(JsonSerializer.Serialize(response));
                    }
                    catch (Exception ex)
                    {
                        writer.WriteLine(JsonSerializer.Serialize(new CommandResponse(false, ex.Message)));
                    }
                }
            }
            catch { Thread.Sleep(500); }
        }
    }) { IsBackground = true, Name = "Medialux single instance" }.Start();
}
