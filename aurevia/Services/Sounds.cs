using Aurevia.Controls;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Aurevia.Services;

/// <summary>
/// GX sounds and background music. The synthesiser is JavaScript (Assets/gx-audio.html) running in one hidden web view, which
/// gives the same WebAudio engine on every OS without an audio library. Created only once sounds or music are switched on.
/// </summary>
public static class Sounds
{
    private static AureviaWebView? _web;
    private static Panel? _host;
    private static bool _ready;
    private static readonly List<string> Pending = new();

    /// <summary>The panel the hidden web view lives in (a web view must be in a window to run).</summary>
    public static void SetHost(Panel host)
    {
        if (_host != null) return;
        _host = host;
        Apply();
    }

    /// <summary>The host window is closing: drop the engine so another window can take over.</summary>
    public static void ReleaseHost(Panel host)
    {
        if (_host != host) return;
        if (_web != null) host.Children.Remove(_web);
        _web = null; _host = null; _ready = false; Pending.Clear();
    }

    public static void Play(string name)
    {
        if (Store.Data.Sounds) Run($"aur.sfx('{name}')");
    }

    /// <summary>Pushes the current settings (volumes, music on/off) to the synthesiser.</summary>
    public static void Apply()
    {
        if (_web == null && !Store.Data.Sounds && !Store.Data.Music) return;
        Run($"aur.setVolumes({Store.Data.SoundVolume},{Store.Data.MusicVolume});aur.music({(Store.Data.Music ? "true" : "false")})");
    }

    private static void Run(string js)
    {
        if (!Ensure()) return;
        if (!_ready) { Pending.Add(js); return; }
        _ = Invoke(js);
    }

    private static async Task Invoke(string js) { try { await _web!.InvokeScript(js); } catch { } }

    private static bool Ensure()
    {
        if (_web != null) return true;
        if (_host == null || Views.BrowserWindow.EngineMissing) return false;
        var web = new AureviaWebView { IsVisible = false };
        web.NavigationCompleted += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _ready = true;
            foreach (var js in Pending) _ = Invoke(js);
            Pending.Clear();
        });
        _web = web;
        _host.Children.Add(web);
        using var s = AssetLoader.Open(new Uri("avares://Aurevia/Assets/gx-audio.html"));
        web.NavigateToString(new StreamReader(s).ReadToEnd(), new Uri("https://aurevia.local/"));
        return true;
    }

    /// <summary>Diagnostics: AudioContext state and clock, e.g. "running 12.40".</summary>
    public static async Task<string> StateAsync() => _web != null && _ready ? (await _web.InvokeScript("aur.state()"))?.Trim('"') ?? "" : "not started";
}
