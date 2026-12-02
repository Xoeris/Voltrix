using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Aurevia.Services;

/// <summary>
/// Opera GX "Network limiter": a local proxy on 127.0.0.1 that the web engine is pointed at, throttling page downloads with a
/// token bucket. HTTPS goes through as an opaque CONNECT tunnel (nothing is decrypted); plain HTTP is forwarded one request per connection.
/// </summary>
public static class NetLimiter
{
    public static int Port { get; private set; }
    public static bool Running => Port != 0;
    public static long TotalBytes;   // bytes delivered to the engine, for the GX Control meter

    private static readonly object Gate = new();
    private static double _tokens;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static double _last;

    /// <summary>Bytes per second; 0 = unlimited. Read live, so moving the slider takes effect immediately.</summary>
    public static long Rate => Store.Data.NetLimitKBps * 1024L;

    [DllImport("libc", SetLastError = true)]
    private static extern int setenv(string name, string value, int overwrite);

    /// <summary>Starts the proxy and points this process's web engine at it. Must run before the first web view is created.</summary>
    public static void StartAndConfigureEngine()
    {
        if (Running || OperatingSystem.IsMacOS()) return;   // WKWebView takes no proxy setting through Avalonia
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = AcceptLoopAsync(listener);
        if (OperatingSystem.IsLinux())
        {
            // .NET's Environment.SetEnvironmentVariable never reaches the native environment, and WebKit's network process
            // inherits the native one; libproxy (forced below) honours these variables.
            string proxy = $"http://127.0.0.1:{Port}";
            foreach (var k in new[] { "http_proxy", "https_proxy", "HTTP_PROXY", "HTTPS_PROXY" }) setenv(k, proxy, 1);
            setenv("no_proxy", "localhost,127.0.0.1,::1", 1);
            setenv("GIO_USE_PROXY_RESOLVER", "libproxy", 1);   // the GNOME resolver would ignore the variables
        }
        // Windows: BrowserWindow passes --proxy-server to WebView2 (see WebView2Arguments)
    }

    public static string? WebView2Arguments => Running ? $"--proxy-server=http://127.0.0.1:{Port} --proxy-bypass-list=<-loopback>" : null;

    private static async Task AcceptLoopAsync(TcpListener listener)
    {
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(); } catch { return; }
            _ = HandleAsync(client);
        }
    }

    private static async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var cs = client.GetStream();
        try
        {
            var (head, extra) = await ReadHeadAsync(cs);
            if (head == null) return;
            var lines = head.Split("\r\n");
            var parts = lines[0].Split(' ');
            if (parts.Length < 3) return;
            string method = parts[0], target = parts[1];

            using var upstream = new TcpClient { NoDelay = true };
            if (method == "CONNECT")
            {
                var (host, port) = SplitHostPort(target, 443);
                await upstream.ConnectAsync(host, port);
                await cs.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"));
                var us = upstream.GetStream();
                if (extra.Length > 0) await us.WriteAsync(extra);
                await PipeBothAsync(cs, us);
                return;
            }

            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme != "http") return;
            await upstream.ConnectAsync(uri.Host, uri.Port);
            // origin-form request line, one request per connection (keeps the forwarder free of HTTP framing)
            var sb = new StringBuilder($"{method} {uri.PathAndQuery} {parts[2]}\r\n");
            foreach (var l in lines.Skip(1))
            {
                if (l.Length == 0) continue;
                if (l.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Keep-Alive:", StringComparison.OrdinalIgnoreCase)) continue;
                sb.Append(l).Append("\r\n");
            }
            sb.Append("Connection: close\r\n\r\n");
            var ups = upstream.GetStream();
            await ups.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()));
            if (extra.Length > 0) await ups.WriteAsync(extra);
            await PipeBothAsync(cs, ups);
        }
        catch { }
    }

    private static (string, int) SplitHostPort(string s, int def)
    {
        int i = s.LastIndexOf(':');
        if (i > 0 && !s.EndsWith(']') && int.TryParse(s[(i + 1)..], out int p)) return (s[..i].Trim('[', ']'), p);
        return (s.Trim('[', ']'), def);
    }

    /// <summary>Reads the request head (up to the blank line); returns it and any body bytes read past it.</summary>
    private static async Task<(string?, byte[])> ReadHeadAsync(NetworkStream s)
    {
        var buf = new byte[65536];
        int len = 0;
        while (len < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(len));
            if (n == 0) return (null, Array.Empty<byte>());
            len += n;
            int end = IndexOf(buf, len, "\r\n\r\n"u8);
            if (end >= 0) return (Encoding.ASCII.GetString(buf, 0, end), buf[(end + 4)..len]);
        }
        return (null, Array.Empty<byte>());
    }

    private static int IndexOf(byte[] b, int len, ReadOnlySpan<byte> pat) => b.AsSpan(0, len).IndexOf(pat);

    private static async Task PipeBothAsync(NetworkStream client, NetworkStream upstream)
    {
        var up = CopyAndHalfCloseAsync(client, upstream, throttle: false);
        var down = CopyAndHalfCloseAsync(upstream, client, throttle: true);
        await Task.WhenAll(up, down);
    }

    private static async Task CopyAndHalfCloseAsync(NetworkStream from, NetworkStream to, bool throttle)
    {
        await CopyAsync(from, to, throttle);
        try { to.Socket.Shutdown(SocketShutdown.Send); } catch { }
    }

    private static async Task CopyAsync(NetworkStream from, NetworkStream to, bool throttle)
    {
        var buf = new byte[16384];
        try
        {
            int n;
            while ((n = await from.ReadAsync(buf)) > 0)
            {
                if (throttle) { await TakeAsync(n); Interlocked.Add(ref TotalBytes, n); }
                await to.WriteAsync(buf.AsMemory(0, n));
            }
        }
        catch { }
    }

    /// <summary>Token bucket shared by all connections: refills at Rate, holds at most a quarter second of traffic.</summary>
    private static async Task TakeAsync(int n)
    {
        while (true)
        {
            long rate = Rate;
            if (rate <= 0) return;
            double wait;
            lock (Gate)
            {
                double now = Clock.Elapsed.TotalSeconds;
                double cap = Math.Max(rate / 4.0, 16384);
                _tokens = Math.Min(cap, _tokens + (now - _last) * rate);
                _last = now;
                if (_tokens >= n || _tokens >= cap) { _tokens -= n; return; }   // a chunk bigger than the bucket goes once it is full
                wait = (n - _tokens) / rate;
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 0.005, 0.5)));
        }
    }
}
