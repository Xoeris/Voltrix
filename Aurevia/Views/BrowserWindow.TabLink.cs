using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Aurevia.Views;

/// <summary>
/// Lets a tab dragged out of one Aurevia window be dropped into another Aurevia window even when the two windows
/// belong to separate Aurevia processes (e.g. launched separately from the Dock/launcher). Each window publishes its
/// screen rectangle to $XDG_RUNTIME_DIR/aurevia-windows and listens on $XDG_RUNTIME_DIR/aurevia-&lt;pid&gt;.sock.
/// </summary>
public partial class BrowserWindow
{
    private static string TabLinkRuntimeDir =>
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } dir ? dir : Path.GetTempPath();
    private static string TabLinkRegistryDir => Path.Combine(TabLinkRuntimeDir, "aurevia-windows");
    private string TabLinkRegistryFile => Path.Combine(TabLinkRegistryDir, $"{Environment.ProcessId}-{GetHashCode():x}.json");
    private static string TabLinkSocketPath => Path.Combine(TabLinkRuntimeDir, $"aurevia-{Environment.ProcessId}.sock");

    private static Socket? _tabLinkServer;
    private long _tabLinkLastActivated;

    private sealed record AureviaWindowEntry(int Pid, int X, int Y, int W, int H, bool Incognito, long Activated, string Sock);

    private void InitTabLink()
    {
        StartTabLinkServer();
        Opened += (_, _) => PublishTabLinkWindow();
        Activated += (_, _) => { _tabLinkLastActivated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); PublishTabLinkWindow(); };
        PositionChanged += (_, _) => PublishTabLinkWindow();
        PropertyChanged += (_, e) => { if (e.Property == ClientSizeProperty) PublishTabLinkWindow(); };
        void Forget() { try { File.Delete(TabLinkRegistryFile); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        Closed += (_, _) => Forget();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { Forget(); try { File.Delete(TabLinkSocketPath); } catch (IOException) { } };
    }

    private void PublishTabLinkWindow()
    {
        if (!IsVisible) return;
        try
        {
            Directory.CreateDirectory(TabLinkRegistryDir);
            var size = PixelSize.FromSize(ClientSize, RenderScaling);
            var entry = new AureviaWindowEntry(Environment.ProcessId, Position.X, Position.Y, size.Width, size.Height, _incognito, _tabLinkLastActivated, TabLinkSocketPath);
            var tmp = TabLinkRegistryFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(entry));
            File.Move(tmp, TabLinkRegistryFile, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private void StartTabLinkServer()
    {
        if (_tabLinkServer != null) return;
        try
        {
            File.Delete(TabLinkSocketPath);
            var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            server.Bind(new UnixDomainSocketEndPoint(TabLinkSocketPath));
            File.SetUnixFileMode(TabLinkSocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            server.Listen(4);
            _tabLinkServer = server;
            _ = Task.Run(() => TabLinkAcceptLoop(server));
        }
        catch (Exception error) when (error is SocketException or IOException or UnauthorizedAccessException) { }
    }

    private async Task TabLinkAcceptLoop(Socket server)
    {
        while (true)
        {
            Socket client;
            try { client = await server.AcceptAsync(); }
            catch (Exception error) when (error is SocketException or ObjectDisposedException) { return; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        var buffer = new byte[8192];
                        var read = await client.ReceiveAsync(buffer, SocketFlags.None);
                        var line = Encoding.UTF8.GetString(buffer, 0, read).TrimEnd('\n');
                        var parts = line.Split('\t', 3);
                        bool ok = false;
                        if (parts.Length >= 2 && parts[0] == "NEW_WINDOW" && bool.TryParse(parts[1], out var newIncog))
                        {
                            var newUrls = parts.Length >= 3 && parts[2].Length > 0
                                ? parts[2].Split('\t', StringSplitOptions.RemoveEmptyEntries)
                                : Array.Empty<string>();
                            ok = await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                var win = new BrowserWindow(incognito: newIncog, urls: newUrls.Length > 0 ? newUrls : null, restoreSession: false);
                                win.Show();
                                win.Activate();
                                return true;
                            });
                        }
                        else if (parts.Length >= 3 && bool.TryParse(parts[0], out var incog) && int.TryParse(parts[1], out var screenX))
                        {
                            var url = parts[2];
                            ok = await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                var target = (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?
                                    .Windows.OfType<BrowserWindow>().FirstOrDefault(w => w.IsVisible && w._incognito == incog);
                                if (target == null) return false;
                                var x = (screenX - target.Position.X) / target.RenderScaling - (target.TabStrip.TranslatePoint(default, target)?.X ?? 0);
                                var index = target.TabStrip.Children.Count(c => c.Bounds.X + c.Bounds.Width / 2 < x);
                                target.AdoptTab(url, index);
                                target.Activate();
                                return true;
                            });
                        }
                        await client.SendAsync(Encoding.ASCII.GetBytes(ok ? "1" : "0"), SocketFlags.None);
                    }
                    catch (Exception error) when (error is SocketException or IOException or InvalidOperationException) { }
                }
            });
        }
    }

    private AureviaWindowEntry? ExternalAureviaWindowAt(PixelPoint screen)
    {
        try
        {
            if (!Directory.Exists(TabLinkRegistryDir)) return null;
            foreach (var stale in Directory.GetFiles(TabLinkRegistryDir, "*.json"))
                if (int.TryParse(Path.GetFileName(stale).Split('-')[0], out var pid) && !Directory.Exists($"/proc/{pid}"))
                    try { File.Delete(stale); } catch (IOException) { }
            return Directory.GetFiles(TabLinkRegistryDir, "*.json")
                .Where(file => !string.Equals(file, TabLinkRegistryFile, StringComparison.Ordinal))
                .Select(file => { try { return JsonSerializer.Deserialize<AureviaWindowEntry>(File.ReadAllText(file)); } catch (Exception e) when (e is IOException or JsonException) { return null; } })
                .Where(entry => entry != null && entry.Pid != Environment.ProcessId && entry.Incognito == _incognito
                    && Directory.Exists($"/proc/{entry.Pid}") && File.Exists(entry.Sock)
                    && new PixelRect(entry.X, entry.Y, entry.W, entry.H).Contains(screen))
                .OrderByDescending(entry => entry!.Activated)
                .FirstOrDefault();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Sends links to an already running Aurevia as new tabs. False when none took the first one.</summary>
    internal static bool OpenInRunningInstance(string[] urls)
    {
        if (!Directory.Exists(TabLinkRegistryDir)) return false;
        var targets = Directory.GetFiles(TabLinkRegistryDir, "*.json")
            .Select(file => { try { return JsonSerializer.Deserialize<AureviaWindowEntry>(File.ReadAllText(file)); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; } })
            .Where(entry => entry is { Incognito: false } && Directory.Exists($"/proc/{entry.Pid}") && File.Exists(entry.Sock))
            .OrderByDescending(entry => entry!.Activated);
        foreach (var target in targets)
        {
            // int.MaxValue as the drop position appends the tab at the end of the strip.
            if (!HandOverTabAsync(target!, false, int.MaxValue, urls[0]).GetAwaiter().GetResult()) continue;
            foreach (var url in urls.Skip(1)) HandOverTabAsync(target!, false, int.MaxValue, url).GetAwaiter().GetResult();
            return true;
        }
        return false;
    }

    /// <summary>Asks an already running Aurevia process to open a new Aurevia BrowserWindow (avoids CEF ProcessSingleton opening a bare Chromium window).</summary>
    internal static bool OpenNewWindowInRunningInstance(bool incognito = false, string[]? urls = null)
    {
        var sockets = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(TabLinkRegistryDir))
        {
            foreach (var entry in Directory.GetFiles(TabLinkRegistryDir, "*.json")
                .Select(file => { try { return JsonSerializer.Deserialize<AureviaWindowEntry>(File.ReadAllText(file)); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; } })
                .Where(e => e != null && e.Pid != Environment.ProcessId && Directory.Exists($"/proc/{e.Pid}") && File.Exists(e.Sock))
                .OrderBy(e => e!.Incognito)
                .ThenByDescending(e => e!.Activated))
            {
                if (seen.Add(entry!.Sock)) sockets.Add(entry.Sock);
            }
        }
        if (Directory.Exists(TabLinkRuntimeDir))
        {
            foreach (var sock in Directory.GetFiles(TabLinkRuntimeDir, "aurevia-*.sock"))
            {
                var stem = Path.GetFileNameWithoutExtension(sock);
                if (!int.TryParse(stem.AsSpan("aurevia-".Length), out var pid) || pid == Environment.ProcessId) continue;
                if (!Directory.Exists($"/proc/{pid}"))
                {
                    try { File.Delete(sock); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    continue;
                }
                if (seen.Add(sock)) sockets.Add(sock);
            }
        }
        var payload = urls is { Length: > 0 }
            ? $"NEW_WINDOW\t{incognito}\t{string.Join('\t', urls)}\n"
            : $"NEW_WINDOW\t{incognito}\n";
        foreach (var sock in sockets)
        {
            if (SendTabLinkCommandAsync(sock, payload).GetAwaiter().GetResult()) return true;
        }
        return false;
    }

    private static Task<bool> HandOverTabAsync(AureviaWindowEntry target, bool incognito, int screenX, string url)
        => SendTabLinkCommandAsync(target.Sock, $"{incognito}\t{screenX}\t{url}\n");

    private static async Task<bool> SendTabLinkCommandAsync(string sockPath, string payload)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(sockPath)).WaitAsync(TimeSpan.FromSeconds(2));
            await socket.SendAsync(Encoding.UTF8.GetBytes(payload), SocketFlags.None);
            var reply = new byte[1];
            var read = await socket.ReceiveAsync(reply, SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(5));
            return read == 1 && reply[0] == (byte)'1';
        }
        catch (Exception error) when (error is SocketException or IOException or TimeoutException) { return false; }
    }
}
