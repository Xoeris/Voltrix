using System.Text.Json;
using Avalonia.Media.Imaging;

namespace Aurevia.Services;

/// <summary>Address-bar input → URL, search engines and Google suggestions.</summary>
public static class Search
{
    public static readonly Dictionary<string, string> Engines = new()
    {
        ["Google"] = "https://www.google.com/search?q=",
        ["Bing"] = "https://www.bing.com/search?q=",
        ["DuckDuckGo"] = "https://duckduckgo.com/?q=",
        ["Brave"] = "https://search.brave.com/search?q=",
        ["Ecosia"] = "https://www.ecosia.org/search?q=",
    };

    public static string Template => Engines.TryGetValue(Store.Data.SearchEngine, out var t) ? t : Engines["Google"];

    /// <summary>Addresses are opened, anything else is searched (same rules as Horizone's BrowserViewerView.Normalize).</summary>
    public static string Normalize(string input, string template)
    {
        input = (input ?? "").Trim();
        if (input.Length == 0) return "";
        if (input.Contains("://") || input.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return input;
        bool localhost = input.StartsWith("localhost", StringComparison.OrdinalIgnoreCase);
        bool looksLikeHost = !input.Contains(' ') && (localhost || (input.Contains('.') && !input.EndsWith('.') && !input.StartsWith('.')));
        if (looksLikeHost) return (localhost ? "http://" : "https://") + input;
        return template + Uri.EscapeDataString(input);
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    /// <summary>Google's public suggestion endpoint; returns [] on any failure.</summary>
    public static async Task<List<string>> SuggestAsync(string q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q)) return new();
        try
        {
            string json = await Http.GetStringAsync("https://suggestqueries.google.com/complete/search?client=firefox&q=" + Uri.EscapeDataString(q), ct);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement[1].EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).Take(6).ToList();
        }
        catch { return new(); }
    }
}

/// <summary>Ad blocker: cancels every request to an ad/tracker domain (built-in list plus the downloaded blocklist) and hides ad slots in pages.</summary>
public static class AdBlock
{
    internal static readonly string[] Hosts =
    {
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com", "adnxs.com", "taboola.com",
        "outbrain.com", "criteo.com", "criteo.net", "pubmatic.com", "rubiconproject.com", "openx.net", "adsrvr.org", "amazon-adsystem.com",
        "moatads.com", "scorecardresearch.com", "zedo.com", "popads.net", "popcash.net", "propellerads.com", "exoclick.com", "adform.net",
        "smartadserver.com", "media.net", "revcontent.com", "mgid.com", "yieldmo.com", "advertising.com", "33across.com", "sharethrough.com",
    };

    private const string ListUrl = "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts";
    // Replaced as a whole, never edited, because Chromium's network thread reads it while the list loads.
    private static volatile HashSet<string> _domains = new(Hosts, StringComparer.OrdinalIgnoreCase);

    public static int DomainCount => _domains.Count;

    /// <summary>True when the host or any parent domain is listed.</summary>
    public static bool IsBlocked(Uri? u)
    {
        if (u == null || u.Scheme is not ("http" or "https" or "ws" or "wss")) return false;
        var domains = _domains;
        for (var host = u.Host; host.Contains('.'); host = host[(host.IndexOf('.') + 1)..])
            if (domains.Contains(host)) return true;
        return false;
    }

    /// <summary>Adds the domains of a hosts file ("0.0.0.0 domain" lines) to the built-in ones.</summary>
    public static void Load(IEnumerable<string> hostsLines)
    {
        var domains = new HashSet<string>(Hosts, StringComparer.OrdinalIgnoreCase);
        foreach (var line in hostsLines)
        {
            var parts = line.Split(' ', '\t').Where(p => p.Length > 0).ToArray();
            if (parts.Length >= 2 && parts[0] is "0.0.0.0" or "127.0.0.1" && parts[1].Contains('.') && parts[1] != "0.0.0.0"
                && !parts[1].EndsWith(".localdomain", StringComparison.Ordinal))
                domains.Add(parts[1]);
        }
        _domains = domains;
    }

    /// <summary>Loads the cached blocklist, then downloads a fresh one when it is older than a week. Failures keep what is loaded.</summary>
    public static async Task UpdateAsync(string directory)
    {
        var path = Path.Combine(directory, "blocklist.txt");
        try
        {
            if (File.Exists(path)) Load(await File.ReadAllLinesAsync(path));
            if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(7)) return;
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };   // 2.5 MB; slow links need it
            var text = await http.GetStringAsync(ListUrl);
            if (text.Length < 100_000) return;   // an error page, not the list
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(path + ".tmp", text);
            File.Move(path + ".tmp", path, true);
            Load(text.Split('\n'));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException) { }
    }
    public static readonly string Script = "(()=>{const H=" + JsonSerializer.Serialize(Hosts) + ";" +
        "if(!document.getElementById('__aur_ab')){const s=document.createElement('style');s.id='__aur_ab';" +
        "s.textContent='ins.adsbygoogle,[id^=\"google_ads_\"],[id^=\"div-gpt-ad\"],[data-ad-slot],[data-google-query-id],.adsbygoogle,.ad-slot,.ad-container,.ad-banner,.advertisement,#taboola-below-article-thumbnails,.OUTBRAIN,.trc_related_container{display:none!important}';" +
        "(document.head||document.documentElement).appendChild(s);}" +
        "const bad=u=>{try{const h=new URL(u,location.href).hostname;return H.some(x=>h===x||h.endsWith('.'+x));}catch(e){return false;}};" +
        "const sweep=()=>{document.querySelectorAll('iframe[src],script[src],img[src]').forEach(e=>{if(bad(e.src)){e.remove();window.__aurBlocked=(window.__aurBlocked||0)+1;}});};" +
        "sweep();if(!window.__aurObs){window.__aurObs=new MutationObserver(sweep);window.__aurObs.observe(document.documentElement,{childList:true,subtree:true});}" +
        "return window.__aurBlocked||0;})()";
}

/// <summary>Site icons via Google's favicon service, cached per host for the session.</summary>
public static class Favicons
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly Dictionary<string, Task<Bitmap?>> Cache = new();

    public static Task<Bitmap?> GetAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host)) return Task.FromResult<Bitmap?>(null);
        if (!Cache.TryGetValue(u.Host, out var t)) Cache[u.Host] = t = LoadAsync(u.Host);
        return t;
    }

    /// <summary>Google first, DuckDuckGo when Google has no icon; Google's 404 body is a generic globe, used as the last resort.</summary>
    private static async Task<Bitmap?> LoadAsync(string host)
    {
        byte[]? fallback = null;
        foreach (var url in new[] { "https://www.google.com/s2/favicons?sz=64&domain=" + Uri.EscapeDataString(host), "https://icons.duckduckgo.com/ip3/" + Uri.EscapeDataString(host) + ".ico" })
        {
            try
            {
                using var r = await Http.GetAsync(url);
                var bytes = await r.Content.ReadAsByteArrayAsync();
                if (r.IsSuccessStatusCode) return new Bitmap(new MemoryStream(bytes));
                fallback ??= bytes;
            }
            catch { }
        }
        try { return fallback != null ? new Bitmap(new MemoryStream(fallback)) : null; } catch { return null; }
    }
}
