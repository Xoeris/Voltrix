using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aurevia.Services;

/// <summary>An installed extension: an unpacked Chrome-style folder (manifest.json content_scripts) or a single userscript.</summary>
public sealed class Extension
{
    public string Id = "", Name = "", Version = "", Description = "", Path = "";
    public bool IsUserScript;
    public readonly List<ContentScript> Scripts = new();
    public bool Enabled => !Store.Data.DisabledExtensions.Contains(Id);
}

public sealed class ContentScript
{
    public readonly List<Regex> Matches = new(), Excludes = new();
    public readonly List<string> Js = new(), Css = new();   // file contents
}

/// <summary>
/// Aurevia's extension runtime. The system web engines cannot load WebExtensions, so Aurevia supports the part most extensions
/// rely on: content scripts and styles injected into matching pages, from unpacked Chrome extensions or Greasemonkey userscripts.
/// </summary>
public static class Extensions
{
    public static string Dir => System.IO.Path.Combine(Store.Dir, "extensions");
    public static List<Extension> All { get; private set; } = new();

    public static void Load()
    {
        if (!Directory.Exists(Dir)) SeedBuiltIns();
        var list = new List<Extension>();
        foreach (var d in Directory.GetDirectories(Dir)) { try { if (LoadFolder(d) is { } e) list.Add(e); } catch { } }
        foreach (var f in Directory.GetFiles(Dir, "*.user.js")) { try { list.Add(LoadUserScript(f)); } catch { } }
        All = list.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Extension? LoadFolder(string dir)
    {
        string manifest = System.IO.Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifest)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(manifest), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        string Str(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var ext = new Extension { Id = System.IO.Path.GetFileName(dir), Name = Str("name"), Version = Str("version"), Description = Str("description"), Path = dir };
        if (ext.Name.StartsWith("__MSG_")) ext.Name = ext.Id;   // localized names need _locales; the folder name is good enough
        if (root.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
        {
            foreach (var cs in scripts.EnumerateArray())
            {
                var s = new ContentScript();
                IEnumerable<string> Arr(string k) => cs.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "") : Enumerable.Empty<string>();
                foreach (var m in Arr("matches")) if (MatchPattern(m) is { } r) s.Matches.Add(r);
                foreach (var m in Arr("exclude_matches")) if (MatchPattern(m) is { } r) s.Excludes.Add(r);
                foreach (var f in Arr("js")) s.Js.Add(ReadInside(dir, f));
                foreach (var f in Arr("css")) s.Css.Add(ReadInside(dir, f));
                ext.Scripts.Add(s);
            }
        }
        return ext;
    }

    /// <summary>Reads a file named by a manifest, refusing paths that escape the extension folder.</summary>
    private static string ReadInside(string dir, string relative)
    {
        string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, relative));
        if (!full.StartsWith(System.IO.Path.GetFullPath(dir) + System.IO.Path.DirectorySeparatorChar)) return "";
        return File.Exists(full) ? File.ReadAllText(full) : "";
    }

    private static Extension LoadUserScript(string file)
    {
        string code = File.ReadAllText(file);
        var ext = new Extension { Id = System.IO.Path.GetFileName(file), Name = System.IO.Path.GetFileNameWithoutExtension(file).Replace(".user", ""), Path = file, IsUserScript = true };
        var s = new ContentScript();
        var header = Regex.Match(code, @"//\s*==UserScript==(.*?)//\s*==/UserScript==", RegexOptions.Singleline);
        foreach (Match m in Regex.Matches(header.Groups[1].Value, @"//\s*@(\S+)\s+(.+)"))
        {
            string key = m.Groups[1].Value, val = m.Groups[2].Value.Trim();
            switch (key)
            {
                case "name": ext.Name = val; break;
                case "version": ext.Version = val; break;
                case "description": ext.Description = val; break;
                case "match": if (MatchPattern(val) is { } r) s.Matches.Add(r); break;
                case "include": s.Matches.Add(Glob(val)); break;
                case "exclude": s.Excludes.Add(Glob(val)); break;
                case "exclude-match": if (MatchPattern(val) is { } x) s.Excludes.Add(x); break;
            }
        }
        if (s.Matches.Count == 0) s.Matches.Add(Glob("*"));
        s.Js.Add(code);
        ext.Scripts.Add(s);
        return ext;
    }

    /// <summary>Chrome match pattern (scheme://host/path, &lt;all_urls&gt;) → regex. Null for patterns Chrome would also reject.</summary>
    public static Regex? MatchPattern(string p)
    {
        if (p == "<all_urls>") return new Regex(@"^(https?|file)://", RegexOptions.IgnoreCase);
        var m = Regex.Match(p, @"^(\*|https?|file)://([^/]*)(/.*)$");
        if (!m.Success) return null;
        string scheme = m.Groups[1].Value == "*" ? "https?" : Regex.Escape(m.Groups[1].Value);
        string host = m.Groups[2].Value;
        string hostRx = host == "*" ? "[^/]*" : host.StartsWith("*.") ? @"([^/]*\.)?" + Regex.Escape(host[2..]) : Regex.Escape(host);
        string pathRx = string.Join(".*", m.Groups[3].Value.Split('*').Select(Regex.Escape));
        return new Regex("^" + scheme + "://" + hostRx + "(:\\d+)?" + pathRx + "$", RegexOptions.IgnoreCase);
    }

    /// <summary>Greasemonkey @include glob: * matches anything.</summary>
    public static Regex Glob(string g) => new("^" + string.Join(".*", g.Split('*').Select(Regex.Escape)) + "$", RegexOptions.IgnoreCase);

    /// <summary>One script that injects every enabled extension's styles and code for this URL; guarded so a page gets each only once.</summary>
    public static string? ScriptFor(string url)
    {
        var sb = new StringBuilder();
        foreach (var ext in All.Where(e => e.Enabled))
            foreach (var s in ext.Scripts)
            {
                if (!s.Matches.Any(r => r.IsMatch(url)) || s.Excludes.Any(r => r.IsMatch(url))) continue;
                string key = JsonSerializer.Serialize(ext.Id + "#" + ext.Scripts.IndexOf(s));
                sb.Append("if(!window.__aurExt[" + key + "]){window.__aurExt[" + key + "]=1;");
                foreach (var css in s.Css) sb.Append("GM_addStyle(" + JsonSerializer.Serialize(css) + ");");
                foreach (var js in s.Js) sb.Append("try{(function(){\n" + js + "\n}).call(window);}catch(e){console.error('[Aurevia extension " + ext.Name.Replace("'", "") + "]',e);}");
                sb.Append('}');
            }
        if (sb.Length == 0) return null;
        // minimal Greasemonkey API: styles and per-site storage
        return "(()=>{window.__aurExt=window.__aurExt||{};const unsafeWindow=window;" +
               "const GM_addStyle=c=>{const s=document.createElement('style');s.textContent=c;(document.head||document.documentElement).appendChild(s);return s;};" +
               "const GM_setValue=(k,v)=>localStorage.setItem('__gm_'+k,JSON.stringify(v));" +
               "const GM_getValue=(k,d)=>{const v=localStorage.getItem('__gm_'+k);return v===null?d:JSON.parse(v);};" +
               "const GM_info={script:{}};" + sb + "return 1;})()";
    }

    /// <summary>Installs a userscript file, or an unpacked extension folder (pointed at by its manifest.json).</summary>
    public static string Install(string path)
    {
        Directory.CreateDirectory(Dir);
        if (path.EndsWith(".user.js", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(path, System.IO.Path.Combine(Dir, System.IO.Path.GetFileName(path)), overwrite: true);
            return System.IO.Path.GetFileName(path);
        }
        string src = System.IO.Path.GetFileName(path).Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ? System.IO.Path.GetDirectoryName(path)! : path;
        if (!File.Exists(System.IO.Path.Combine(src, "manifest.json"))) throw new InvalidOperationException("Pick a .user.js file or an extension's manifest.json.");
        string dst = System.IO.Path.Combine(Dir, System.IO.Path.GetFileName(src));
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            string target = System.IO.Path.Combine(dst, System.IO.Path.GetRelativePath(src, f));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(f, target, overwrite: true);
        }
        return System.IO.Path.GetFileName(src);
    }

    public static void Remove(Extension e)
    {
        if (e.IsUserScript) File.Delete(e.Path); else Directory.Delete(e.Path, recursive: true);
        Store.Data.DisabledExtensions.Remove(e.Id);
    }

    /// <summary>Two examples written on first run: Opera GX's "force dark pages", and a video speed controller userscript.</summary>
    private static void SeedBuiltIns()
    {
        string dark = System.IO.Path.Combine(Dir, "force-dark");
        Directory.CreateDirectory(dark);
        File.WriteAllText(System.IO.Path.Combine(dark, "manifest.json"), """
        {
          "manifest_version": 3,
          "name": "Force Dark Pages",
          "version": "1.0",
          "description": "Opera GX-style dark mode for every site: inverts light pages, keeps photos and video natural.",
          "content_scripts": [ { "matches": ["<all_urls>"], "css": ["dark.css"] } ]
        }
        """);
        File.WriteAllText(System.IO.Path.Combine(dark, "dark.css"),
            "html{filter:invert(.92) hue-rotate(180deg)!important;background:#111!important}\n" +
            "img,video,picture,canvas,iframe,svg image,[style*='background-image']{filter:invert(1) hue-rotate(180deg)!important}\n");
        File.WriteAllText(System.IO.Path.Combine(Dir, "video-speed.user.js"), """
        // ==UserScript==
        // @name         Video Speed Controller
        // @version      1.0
        // @description  [ and ] change the speed of the video on the page, \ resets it.
        // @match        *://*/*
        // ==/UserScript==
        (function () {
          let badge;
          const show = (v) => {
            if (!badge) {
              badge = document.createElement('div');
              badge.style.cssText = 'position:fixed;top:16px;right:16px;z-index:2147483647;background:#141418;color:#FFC94A;font:600 14px sans-serif;padding:6px 10px;border-radius:6px;border:1px solid #FFC94A;pointer-events:none;transition:opacity .4s';
              document.documentElement.appendChild(badge);
            }
            badge.textContent = v.toFixed(2) + 'x';
            badge.style.opacity = '1';
            clearTimeout(badge._t);
            badge._t = setTimeout(() => (badge.style.opacity = '0'), 900);
          };
          document.addEventListener('keydown', (e) => {
            if (/INPUT|TEXTAREA|SELECT/.test(e.target.tagName) || e.target.isContentEditable) return;
            const v = [...document.querySelectorAll('video')].sort((a, b) => b.clientWidth - a.clientWidth)[0];
            if (!v) return;
            if (e.key === ']') v.playbackRate = Math.min(16, v.playbackRate + 0.25);
            else if (e.key === '[') v.playbackRate = Math.max(0.25, v.playbackRate - 0.25);
            else if (e.key === '\\') v.playbackRate = 1;
            else return;
            show(v.playbackRate);
          }, true);
        })();
        """);
    }
}
