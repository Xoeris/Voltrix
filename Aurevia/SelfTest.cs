using Aurevia.Services;

namespace Aurevia;

/// <summary>`dotnet Aurevia.dll --selftest`: checks the address-bar and ad-block rules without starting the UI.</summary>
internal static class SelfTest
{
    public static int Run()
    {
        const string g = "https://www.google.com/search?q=";
        void Eq(string got, string want) { if (got != want) throw new Exception($"expected '{want}', got '{got}'"); }
        try
        {
            Eq(Search.Normalize("example.com", g), "https://example.com");
            Eq(Search.Normalize("localhost:5173", g), "http://localhost:5173");
            Eq(Search.Normalize("http://a.b/c", g), "http://a.b/c");
            Eq(Search.Normalize("cats and dogs", g), g + "cats%20and%20dogs");
            Eq(Search.Normalize("hello", g), g + "hello");
            Eq(Search.Normalize("  ", g), "");
            AdBlock.Load(new[] { "# comment", "0.0.0.0 ads.example-tracker.net", "127.0.0.1 localhost", "0.0.0.0 0.0.0.0" });
        if (!AdBlock.IsBlocked(new Uri("https://cdn.ads.example-tracker.net/a.js")) || AdBlock.IsBlocked(new Uri("https://example-tracker.net/"))
            || AdBlock.IsBlocked(new Uri("file:///tmp/x"))) throw new Exception("blocklist parsing");
        if (!AdBlock.IsBlocked(new Uri("https://securepubads.g.doubleclick.net/x"))) throw new Exception("doubleclick subdomain not blocked");
            if (AdBlock.IsBlocked(new Uri("https://notdoubleclick.net/"))) throw new Exception("lookalike host blocked");
            if (AdBlock.IsBlocked(new Uri("https://www.google.com/"))) throw new Exception("google blocked");
            // extension match patterns (Chrome) and userscript globs
            void True(bool c, string what) { if (!c) throw new Exception(what); }
            var m = Extensions.MatchPattern("*://*.example.com/*")!;
            True(m.IsMatch("https://example.com/a") && m.IsMatch("http://www.example.com/") && !m.IsMatch("https://notexample.com/"), "match pattern host");
            True(Extensions.MatchPattern("<all_urls>")!.IsMatch("https://x.org/") && Extensions.MatchPattern("bogus") == null, "all_urls / invalid");
            True(Extensions.MatchPattern("https://github.com/*/issues")!.IsMatch("https://github.com/a/b/issues") && !Extensions.MatchPattern("https://github.com/*/issues")!.IsMatch("http://github.com/a/issues"), "path glob + scheme");
            True(Extensions.Glob("*youtube.com/watch*").IsMatch("https://www.youtube.com/watch?v=1"), "include glob");

            // download names can never escape the Downloads folder
            Eq(Downloads.Sanitize("../../etc/passwd")!, "passwd");
            Eq(Downloads.Sanitize("..\\evil.exe")!, "evil.exe");
            True(Downloads.Sanitize("...") == null && Downloads.Sanitize("  ") == null, "empty names");
            Eq(Downloads.NameFromUrl("https://a.b/files/My%20App.zip?x=1"), "My App.zip");
            True(Downloads.LooksLikeFile(new Uri("https://x.org/a.ZIP")) && !Downloads.LooksLikeFile(new Uri("https://x.org/a.html")), "file detection");

            ThrottleTest();
            Console.WriteLine("selftest ok");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("selftest FAILED: " + ex.Message); return 1; }
    }

    /// <summary>Serves 600 KB from a local socket and pulls it through the limiter at 200 KB/s: bytes intact, ~3 s.</summary>
    private static void ThrottleTest()
    {
        var payload = new byte[600 * 1024];
        new Random(7).NextBytes(payload);
        var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        int port = ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            using var c = await server.AcceptTcpClientAsync();
            var st = c.GetStream();
            var buf = new byte[4096];
            _ = await st.ReadAsync(buf);   // request head (one read is enough for this tiny GET)
            await st.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n"));
            await st.WriteAsync(payload);
        });
        Store.Data.NetLimitKBps = 200;   // in memory only, never saved
        NetLimiter.StartAndConfigureEngine();
        using var http = new HttpClient(new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{NetLimiter.Port}"), UseProxy = true });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var got = http.GetByteArrayAsync($"http://127.0.0.1:{port}/file").GetAwaiter().GetResult();
        sw.Stop();
        server.Stop();
        if (!got.AsSpan().SequenceEqual(payload)) throw new Exception("proxy corrupted the body");
        if (sw.Elapsed.TotalSeconds < 2.2 || sw.Elapsed.TotalSeconds > 6) throw new Exception($"throttle off: 600 KB at 200 KB/s took {sw.Elapsed.TotalSeconds:0.0}s");
        Console.WriteLine($"  limiter: 600 KB at 200 KB/s in {sw.Elapsed.TotalSeconds:0.0}s");
    }
}
