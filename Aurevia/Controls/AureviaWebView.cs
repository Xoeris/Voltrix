using System.Diagnostics;
using System.Text;
using Aurevia.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Aurevia.Controls;

public sealed class AureviaNavStartedEventArgs : EventArgs
{
    public Uri? Request { get; init; }
    public bool Cancel { get; set; }
}

public sealed class AureviaNavCompletedEventArgs : EventArgs
{
    public bool IsSuccess { get; init; }
}

public sealed class AureviaNewWindowEventArgs : EventArgs
{
    public Uri? Request { get; init; }
    public bool IsPopup { get; init; }
    public bool IsNewWindow { get; init; }
    public bool Background { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public bool Handled { get; set; }
}

public sealed class AureviaWebMessageEventArgs : EventArgs
{
    public string? Body { get; init; }
}

/// <summary>
/// The browser's web view: Avalonia's NativeWebView on the system's WebKitGTK, so video and audio codecs come from the system.
/// The page is a native child window, so it draws above any Avalonia control that overlaps it.
/// </summary>
public sealed class AureviaWebView : UserControl, IDisposable
{
    private readonly NativeWebView _web = new();
    private IntPtr _view;
    private bool _ready;
    private Uri? _pending;
    private string? _pendingHtml;
    private string _address = "";
    private string _title = "";
    private bool _canGoBack, _canGoForward;

    private static readonly object ExternalLock = new();
    private static string _lastExternalUrl = "";
    private static long _lastExternalAtMs;
    private static readonly HashSet<string> InternalSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "file", "data", "blob", "about", "javascript",
        "chrome", "chrome-extension", "chrome-untrusted", "devtools", "view-source", "ws", "wss"
    };

    /// <summary>True when <paramref name="uri"/> uses an OS/app custom protocol (e.g. claude://, vscode://, tg://, steam://, mailto:).</summary>
    public static bool IsExternalProtocol(Uri? uri) =>
        uri != null && !string.IsNullOrEmpty(uri.Scheme) && !InternalSchemes.Contains(uri.Scheme);

    /// <summary>Hands an external URL scheme (such as OAuth app callbacks like claude://login/...) off to the OS handler.</summary>
    public static bool TryOpenExternalProtocol(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsExternalProtocol(uri))
            return false;
        long now = Environment.TickCount64;
        lock (ExternalLock)
        {
            if (string.Equals(_lastExternalUrl, url, StringComparison.Ordinal) && now - _lastExternalAtMs < 1500)
                return true;
            _lastExternalUrl = url;
            _lastExternalAtMs = now;
        }
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                psi.ArgumentList.Add(url);
                Process.Start(psi);
            }
            else if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add(url);
                Process.Start(psi);
            }
            else
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public event EventHandler<AureviaNavStartedEventArgs>? NavigationStarted;
    public event EventHandler<AureviaNavCompletedEventArgs>? NavigationCompleted;
    public event EventHandler<AureviaNewWindowEventArgs>? NewWindowRequested;
    public event EventHandler<AureviaWebMessageEventArgs>? WebMessageReceived;
    public event EventHandler<string>? AddressChanged;
    public event EventHandler<string>? TitleChanged;
    /// <summary>A request inside a page was cancelled by the ad blocker (raised on the UI thread).</summary>
    public event EventHandler? AdBlocked;

    /// <summary>Private views keep cookies and site data in memory only. Set before the view is shown.</summary>
    public bool Incognito { get; init; }
    public string? UserAgent { get; set; }
    public bool CanGoBack => _canGoBack;
    public bool CanGoForward => _canGoForward;
    public string CurrentTitle => _title;
    public Uri? Source => Uri.TryCreate(_address, UriKind.Absolute, out var u) ? u : null;

    public AureviaWebView()
    {
        _web.EnvironmentRequested += (_, e) =>
        {
            e.EnableDevTools = true;
            if (e is not GtkWebViewEnvironmentRequestedEventArgs gtk) return;
            gtk.EphemeralDataManager = Incognito;
            gtk.BaseDataDirectory = Path.Combine(Store.Dir, "web");
            gtk.BaseCacheDirectory = Path.Combine(Store.Dir, "cache");
        };
        _web.AdapterCreated += async (_, e) =>
        {
            if (e.TryGetPlatformHandle() is IGtkWebViewPlatformHandle handle)
            {
                _view = handle.WebKitWebView;
                await WebKitNative.AttachAsync(_view, this, Incognito);
            }
            Dispatcher.UIThread.Post(() =>
            {
                _ready = true;
                LoadPending();
                // The GTK child can start at its 200x200 default, so resize once to push the real size to it.
                DispatcherTimer.RunOnce(WakeRenderer, TimeSpan.FromSeconds(1));
            });
        };
        _web.AdapterDestroyed += (_, _) =>
        {
            WebKitNative.Detach(_view);
            _view = IntPtr.Zero;
            _ready = false;
        };
        _web.NavigationStarted += (_, e) =>
        {
            if (TryOpenExternalProtocol(e.Request?.AbsoluteUri)) { e.Cancel = true; return; }
            var args = new AureviaNavStartedEventArgs { Request = e.Request };
            NavigationStarted?.Invoke(this, args);
            e.Cancel = args.Cancel;
        };
        _web.NavigationCompleted += (_, e) =>
        {
            if (PageForceDark) SetPageForceDark(true);
            NavigationCompleted?.Invoke(this, new AureviaNavCompletedEventArgs { IsSuccess = e.IsSuccess });
        };
        _web.WebMessageReceived += (_, e) => WebMessageReceived?.Invoke(this, new AureviaWebMessageEventArgs { Body = e.Body });
        Content = _web;
    }

    internal IntPtr NativeView => _view;

    // The three below are called on the GTK thread.
    internal void OnNativeTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        Dispatcher.UIThread.Post(() => { _title = title; TitleChanged?.Invoke(this, title); });
    }

    internal void OnNativeAddress(string address, bool canGoBack, bool canGoForward)
    {
        if (string.IsNullOrWhiteSpace(address) || address.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
        Dispatcher.UIThread.Post(() =>
        {
            _address = address;
            _canGoBack = canGoBack;
            _canGoForward = canGoForward;
            AddressChanged?.Invoke(this, address);
        });
    }

    internal void OnNativeNewTab(string url)
    {
        if (TryOpenExternalProtocol(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        Dispatcher.UIThread.Post(() => NewWindowRequested?.Invoke(this, new AureviaNewWindowEventArgs { Request = uri }));
    }

    public void Navigate(Uri uri)
    {
        if (TryOpenExternalProtocol(uri.AbsoluteUri)) return;
        _address = uri.AbsoluteUri;
        _pending = uri;
        _pendingHtml = null;
        if (_ready) LoadPending();
    }

    public void NavigateToString(string html, Uri? baseUri = null)
    {
        _pending = baseUri;
        _pendingHtml = html;
        if (_ready) LoadPending();
    }

    private void LoadPending()
    {
        if (_pendingHtml is { } html) _web.NavigateToString(html, _pending);
        else if (_pending is { } uri) _web.Navigate(uri);
        _pending = null;
        _pendingHtml = null;
    }

    public void GoBack() => _web.GoBack();
    public void GoForward() => _web.GoForward();
    public void Refresh() => _web.Refresh();
    public void Stop() => _web.Stop();
    public void ShowDevTools() { if (_view != IntPtr.Zero) WebKitNative.ShowInspector(_view); }

    public bool ShowPrintUI()
    {
        if (_view == IntPtr.Zero) return false;
        WebKitNative.Print(_view);
        return true;
    }

    public Task<Stream?> PrintToPdfStreamAsync() => Task.FromResult<Stream?>(null);
    public object? TryGetCookieManager() => null;

    public async Task<string?> InvokeScript(string script)
    {
        if (!_ready) return null;
        try { return await _web.InvokeScript(script); }
        catch { return null; }
    }

    public IAsyncDisposable BeginReparentingAsync() => _web.BeginReparentingAsync();

    public bool Focus() => _web.Focus();

    public void Dispose() => WebKitNative.Detach(_view);

    public static bool PageForceDark { get; set; }

    public void SetPageForceDark(bool enabled) => _ = InvokeScript(
        "(()=>{let s=document.getElementById('__aur_dark');" +
        (enabled
            ? "if(!s){s=document.createElement('style');s.id='__aur_dark';s.textContent='html{filter:invert(1) hue-rotate(180deg);background:#fff}img,video,canvas,picture,iframe{filter:invert(1) hue-rotate(180deg)}';document.documentElement.appendChild(s);}"
            : "if(s)s.remove();") +
        "})()");

    /// <summary>Changes the size by a pixel and back, which makes the native child window take its real size and repaint.</summary>
    public void WakeRenderer()
    {
        _web.Margin = new Thickness(0, 0, 1, 0);
        DispatcherTimer.RunOnce(() => _web.Margin = default, TimeSpan.FromMilliseconds(60));
    }
}
