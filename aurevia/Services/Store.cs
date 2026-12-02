using System.Text.Json;

namespace Aurevia.Services;

public sealed class Link
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class HistoryEntry
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime When { get; set; }
}

public sealed class Pin
{
    public string Kind { get; set; } = "link";   // link | note | image
    public string Text { get; set; } = "";
    public string Url { get; set; } = "";        // link target, or the image file for an image pin
    public DateTime Created { get; set; } = DateTime.Now;
}

public sealed class Pinboard
{
    public string Name { get; set; } = "My Pinboard";
    public List<Pin> Pins { get; set; } = new();
}

public sealed class DownloadRecord
{
    public string Url { get; set; } = "";
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public DateTime When { get; set; }
}

/// <summary>Everything Aurevia remembers, saved as one JSON file.</summary>
public sealed class AppData
{
    public string SearchEngine { get; set; } = "Google";
    public string Accent { get; set; } = AccentTheme.Presets[0].Hex;
    public bool AdBlock { get; set; } = true;
    public bool RamLimiter { get; set; }
    public int RamLimitMb { get; set; } = 2048;
    public bool LowPriorityEngine { get; set; }
    public bool RestoreTabs { get; set; }
    public bool ConfirmExit { get; set; } = true;
    public bool SidebarVisible { get; set; } = true;
    public List<string> Panels { get; set; } = new();
    public bool NetLimiter { get; set; }             // routes the engine through the local throttling proxy (applied at start)
    public int NetLimitKBps { get; set; }            // 0 = unlimited
    public bool Sounds { get; set; }
    public bool Music { get; set; }
    public int SoundVolume { get; set; } = 60;
    public int MusicVolume { get; set; } = 35;
    public List<string> DisabledExtensions { get; set; } = new() { "force-dark" };
    public List<Pinboard> Pinboards { get; set; } = new() { new Pinboard() };
    public List<DownloadRecord> Downloads { get; set; } = new();
    public List<Link> Bookmarks { get; set; } = new();
    public List<HistoryEntry> History { get; set; } = new();
    public List<string> PinnedTabs { get; set; } = new();
    public List<string> Session { get; set; } = new();
    public List<Link> SpeedDial { get; set; } = new()
    {
        new() { Title = "YouTube", Url = "https://www.youtube.com" },
        new() { Title = "Twitch", Url = "https://www.twitch.tv" },
        new() { Title = "Reddit", Url = "https://www.reddit.com" },
        new() { Title = "GitHub", Url = "https://github.com" },
        new() { Title = "Wikipedia", Url = "https://www.wikipedia.org" },
        new() { Title = "Gmail", Url = "https://mail.google.com" },
        new() { Title = "Google Drive", Url = "https://drive.google.com" },
        new() { Title = "Claude", Url = "https://claude.ai" },
        new() { Title = "Steam", Url = "https://store.steampowered.com" },
    };
}

public static class Store
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aurevia");
    private static string FilePath => Path.Combine(Dir, "data.json");
    private const int HistoryCap = 5000;

    public static AppData Data { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath)) Data = JsonSerializer.Deserialize<AppData>(File.ReadAllText(FilePath)) ?? new();
        }
        catch
        {
            // unreadable file: keep it aside instead of overwriting the user's bookmarks on the next save
            try { File.Copy(FilePath, FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); } catch { }
            Data = new();
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string tmp = FilePath + ".tmp";   // write-then-rename so a crash mid-save never truncates data.json
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { }
    }

    private static string WipeFlag => Path.Combine(Dir, "wipe-web-data");

    /// <summary>The engine holds its profile open, so cache/cookie wipes are done on the next start, before any web view exists.</summary>
    public static void RequestWebDataWipe() { try { Directory.CreateDirectory(Dir); File.WriteAllText(WipeFlag, ""); } catch { } }

    public static void WipeWebDataIfRequested()
    {
        if (!File.Exists(WipeFlag)) return;
        foreach (var d in new[] { "web", "cache" }) try { Directory.Delete(Path.Combine(Dir, d), true); } catch (DirectoryNotFoundException) { } catch { return; }
        try { File.Delete(WipeFlag); } catch { }
    }

    public static void AddHistory(string title, string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith("about:")) return;
        if (Data.History.Count > 0 && Data.History[0].Url == url) { Data.History[0].Title = title; return; }
        Data.History.Insert(0, new HistoryEntry { Title = title, Url = url, When = DateTime.Now });
        if (Data.History.Count > HistoryCap) Data.History.RemoveRange(HistoryCap, Data.History.Count - HistoryCap);
    }
}
