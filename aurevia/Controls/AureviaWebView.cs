using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Threading;
using Xilium.CefGlue;
using Xilium.CefGlue.Avalonia;
using Xilium.CefGlue.Common.Handlers;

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
/// Chromium 156 web view control for Avalonia (powered by CefGlue.Next.Avalonia OSR).
/// Replaces WebKitGTK with full Chromium parity, zero GTK3THREAD deadlocks, and native Avalonia layering.
/// </summary>
public sealed class AureviaWebView : UserControl, IDisposable
{
    private readonly AvaloniaCefBrowser _cef;
    private readonly object _navLock = new();
    private CefBrowser? _browser;
    private bool _leftDownActive;
    private bool _leftDragStarted;
    private Point _leftDownPos;
    private Point _lastPointerPos;
    private const double ClickDragThresholdPx = 8.0;
    private string _address = "";
    private bool _browserReady;
    private bool _hasCommittedLoad;
    private string? _pendingAddress;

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

    public string? UserAgent { get; set; }
    public bool CanGoBack => _cef.CanGoBack;
    public bool CanGoForward => _cef.CanGoForward;
    public string CurrentTitle => _cef.Title ?? "";
    // Until the browser reports the new address, it still holds the old one, which would overwrite what was just entered.
    private volatile string? _loading;
    public Uri? Source => Uri.TryCreate(_loading ?? _cef.Address ?? _address, UriKind.Absolute, out var u) ? u : null;

    private static void ForceOverlayPopups(object? obj, int depth, HashSet<object>? visited = null)
    {
        if (obj is null || depth <= 0) return;
        visited ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
        if (!visited.Add(obj)) return;
        if (obj is Avalonia.Controls.Primitives.Popup popup)
        {
            popup.ShouldUseOverlayLayer = true;
            return;
        }
        var type = obj.GetType();
        if (type.IsPrimitive || type == typeof(string) || type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true) return;
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
            {
                if (f.FieldType.IsValueType || f.FieldType == typeof(string)) continue;
                object? val;
                try { val = f.GetValue(obj); } catch { continue; }
                if (val is null) continue;
                if (val is Avalonia.Controls.Primitives.Popup p) p.ShouldUseOverlayLayer = true;
                else if (val.GetType().FullName?.Contains("CefGlue", StringComparison.Ordinal) == true)
                    ForceOverlayPopups(val, depth - 1, visited);
            }
        }
    }

    // Replaces CEF OSR's native <select> popup (which CefGlue.Next.Avalonia implements as a separate
    // X11 Window that renders black) with a clean in-page floating dropdown.
    private const string InPageSelectDropdownJs = """
(() => {
  if (window.__aureviaSelectShim) return;
  window.__aureviaSelectShim = true;
  let menu = null, activeSel = null;
  const close = () => {
    if (menu) { menu.remove(); menu = null; }
    activeSel = null;
  };
  const setVal = (sel, idx) => {
    const opt = sel.options[idx];
    if (!opt || opt.disabled) return;
    const setter = Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')?.set;
    if (setter) setter.call(sel, opt.value);
    else sel.selectedIndex = idx;
    sel.selectedIndex = idx;
    sel.dispatchEvent(new Event('input', { bubbles: true }));
    sel.dispatchEvent(new Event('change', { bubbles: true }));
  };
  const open = (sel) => {
    if (activeSel === sel) { close(); return; }
    close();
    activeSel = sel;
    const r = sel.getBoundingClientRect();
    const cs = getComputedStyle(sel);
    const bg = cs.backgroundColor && cs.backgroundColor !== 'rgba(0, 0, 0, 0)' ? cs.backgroundColor : '#ffffff';
    const fg = cs.color || '#111827';
    const m = document.createElement('div');
    m.setAttribute('data-aurevia-select', '1');
    const maxH = Math.min(320, Math.max(120, window.innerHeight - r.bottom - 16));
    const openUp = (window.innerHeight - r.bottom < 160 && r.top > window.innerHeight - r.bottom);
    Object.assign(m.style, {
      position: 'fixed',
      left: Math.max(4, Math.min(r.left, window.innerWidth - Math.max(r.width, 160) - 4)) + 'px',
      width: Math.max(r.width, 160) + 'px',
      maxHeight: (openUp ? Math.min(320, r.top - 12) : maxH) + 'px',
      overflowY: 'auto',
      zIndex: '2147483647',
      background: bg,
      color: fg,
      border: '1px solid rgba(128,128,128,0.35)',
      borderRadius: '8px',
      boxShadow: '0 10px 28px rgba(0,0,0,0.28)',
      padding: '4px 0',
      fontFamily: cs.fontFamily || 'system-ui, sans-serif',
      fontSize: cs.fontSize || '14px',
      boxSizing: 'border-box'
    });
    if (openUp) m.style.bottom = (window.innerHeight - r.top + 4) + 'px';
    else m.style.top = (r.bottom + 4) + 'px';
    const addOpt = (opt, idx, indent) => {
      const item = document.createElement('div');
      item.textContent = opt.textContent || '';
      const selected = idx === sel.selectedIndex;
      Object.assign(item.style, {
        padding: indent ? '7px 14px 7px 24px' : '7px 14px',
        cursor: opt.disabled ? 'default' : 'pointer',
        opacity: opt.disabled ? '0.45' : '1',
        background: selected ? 'rgba(59,130,246,0.18)' : 'transparent',
        fontWeight: selected ? '600' : '400',
        whiteSpace: 'nowrap',
        overflow: 'hidden',
        textOverflow: 'ellipsis'
      });
      if (!opt.disabled) {
        item.addEventListener('mouseenter', () => { item.style.background = 'rgba(59,130,246,0.28)'; });
        item.addEventListener('mouseleave', () => { item.style.background = selected ? 'rgba(59,130,246,0.18)' : 'transparent'; });
        item.addEventListener('mousedown', (ev) => { ev.preventDefault(); ev.stopPropagation(); setVal(sel, idx); close(); });
      }
      m.appendChild(item);
      if (selected) requestAnimationFrame(() => item.scrollIntoView({ block: 'nearest' }));
    };
    let idx = 0;
    for (const child of sel.children) {
      if (child.tagName === 'OPTGROUP') {
        const hdr = document.createElement('div');
        hdr.textContent = child.label || '';
        Object.assign(hdr.style, { padding: '6px 12px 3px', fontSize: '11px', fontWeight: '700', opacity: '0.6' });
        m.appendChild(hdr);
        for (const o of child.children) { if (o.tagName === 'OPTION') addOpt(o, idx++, true); }
      } else if (child.tagName === 'OPTION') {
        addOpt(child, idx++, false);
      }
    }
    document.body.appendChild(m);
    menu = m;
  };
  document.addEventListener('mousedown', (e) => {
    if (menu && menu.contains(e.target)) return;
    const sel = e.target && e.target.closest ? e.target.closest('select') : null;
    if (sel && !sel.disabled && !sel.multiple && (sel.size || 0) <= 1) {
      e.preventDefault();
      sel.focus();
      open(sel);
      return;
    }
    close();
  }, true);
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape') close(); }, true);
  window.addEventListener('blur', close);
  window.addEventListener('resize', close);
})();
""";

    public AureviaWebView()
    {
        _cef = new AvaloniaCefBrowser();
        ForceOverlayPopups(_cef, 3);
        // Off-screen Chromium draws 30 fps unless told otherwise, which makes scrolling choppy.
        // shortcut: fixed ceiling for the fastest panel in use; read the screen's refresh rate if others need less.
        _cef.Settings.WindowlessFrameRate = 165;
        // Standard opaque white canvas background (per CSS spec) so light-only pages never render black text on dark
        // and transparent OSR pages (e.g. Google GSI/OAuth popups) never punch alpha=0 holes through the Avalonia window.
        _cef.Settings.BackgroundColor = new CefColor(255, 255, 255, 255);
        _cef.LifeSpanHandler = new PopupHandler(this);
        _cef.RequestHandler = new BrowseHandler(this);
        _cef.DownloadHandler = new CefDownloadsHandler();
        _cef.DialogHandler = new FilewaveDialogHandler();
        _cef.ContextMenuHandler = new AureviaContextMenuHandler(this);
        _cef.RegisterJavascriptObject(new JsBridge(this), "__aureviaBridge");

        _cef.BrowserInitialized += () =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ForceOverlayPopups(_cef, 3));
            string? pending;
            lock (_navLock)
            {
                _browserReady = true;
                pending = _pendingAddress;
                _pendingAddress = null;
            }
            if (!string.IsNullOrWhiteSpace(pending))
            {
                Dispatcher.UIThread.Post(() => ApplyAddress(pending));
                // Watchdog: if CEF was still settling on about:blank during initial attach, re-apply once.
                DispatcherTimer.RunOnce(() =>
                {
                    if (!_hasCommittedLoad && !string.IsNullOrWhiteSpace(_address)
                        && (string.IsNullOrWhiteSpace(_cef.Address) || _cef.Address.StartsWith("about:", StringComparison.OrdinalIgnoreCase)))
                    {
                        ApplyAddress(_address);
                    }
                }, TimeSpan.FromMilliseconds(350));
            }
        };
        _cef.AddressChanged += (_, address) =>
        {
            if (!string.IsNullOrWhiteSpace(address) && !address.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            {
                _address = address;
                _loading = null;
                _hasCommittedLoad = true;
                Dispatcher.UIThread.Post(() => AddressChanged?.Invoke(this, address));
            }
        };
        _cef.TitleChanged += (_, title) =>
        {
            if (!string.IsNullOrWhiteSpace(title))
                Dispatcher.UIThread.Post(() => TitleChanged?.Invoke(this, title));
        };
        _cef.LoadEnd += (_, e) =>
        {
            try { e.Frame?.ExecuteJavaScript(InPageSelectDropdownJs, e.Frame.Url ?? "", 0); } catch { }
            if (e.Frame?.IsMain != true) return;
            _hasCommittedLoad = true;
            Dispatcher.UIThread.Post(() =>
            {
                _cef.InvalidateVisual();
                NavigationCompleted?.Invoke(this, new AureviaNavCompletedEventArgs { IsSuccess = e.HttpStatusCode < 400 || e.HttpStatusCode == 0 });
            });
        };
        _cef.LoadError += (_, e) =>
        {
            if (e.Frame?.IsMain != true) return;
            if (e.ErrorCode == CefErrorCode.Aborted) return;
            _loading = null;
            if (e.ErrorCode == CefErrorCode.UnknownUrlScheme && TryOpenExternalProtocol(e.FailedUrl)) return;
            Dispatcher.UIThread.Post(() => NavigationCompleted?.Invoke(this, new AureviaNavCompletedEventArgs { IsSuccess = false }));
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            // Off-screen CEF is never told about tab switches: stop hidden tabs painting, and force a fresh frame when shown.
            if (!IsVisible) { _browser?.GetHost()?.WasHidden(true); return; }
            Dispatcher.UIThread.Post(WakeRenderer, DispatcherPriority.Background);   // after layout
            string? target;
            lock (_navLock)
            {
                target = _browserReady && !_hasCommittedLoad ? (_pendingAddress ?? _address) : null;
                if (target != null) _pendingAddress = null;
            }
            if (!string.IsNullOrWhiteSpace(target))
                Dispatcher.UIThread.Post(() => ApplyAddress(target));
            else
                _cef.InvalidateVisual();
        };

        Content = _cef;
        // Force Avalonia to composite the OSR bitmap through a SaveLayer (SrcOver) over PageHost's opaque background,
        // preventing AvaloniaCefBrowser's Src-mode bitmap copy from punching alpha=0 transparent holes through the window.
        _cef.Opacity = 0.999;
        // CefGlue forwards keys only while its control has focus, and it is not focusable by default.
        _cef.Focusable = true;
        _cef.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_activeContextMenu is not null)
            {
                try { _activeContextMenu.Close(); } catch { }
                _activeContextMenu = null;
            }
            _cef.Focus();
            var pt = e.GetCurrentPoint(_cef);
            _lastPointerPos = pt.Position;
            if (pt.Properties.PointerUpdateKind == Avalonia.Input.PointerUpdateKind.LeftButtonPressed)
            {
                _leftDownActive = true;
                _leftDragStarted = false;
                _leftDownPos = pt.Position;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        _cef.AddHandler(PointerMovedEvent, (_, e) =>
        {
            var pt = e.GetCurrentPoint(_cef);
            _lastPointerPos = pt.Position;
            if (!_leftDownActive) return;
            if (!pt.Properties.IsLeftButtonPressed)
            {
                // Left button was released without PointerReleased reaching _cef (e.g. XDND/capture loss);
                // synthesize mouseUp so Chromium never stays stuck in a drag state.
                ReleaseStuckLeftButton(pt.Position);
                return;
            }
            if (!_leftDragStarted)
            {
                double dx = pt.Position.X - _leftDownPos.X;
                double dy = pt.Position.Y - _leftDownPos.Y;
                if (dx * dx + dy * dy < ClickDragThresholdPx * ClickDragThresholdPx)
                {
                    // Suppress sub-threshold pointer jitter during a click so draggable web elements
                    // (e.g. Gmail rows, links, cards) are not immediately turned into drags.
                    e.Handled = true;
                    return;
                }
                _leftDragStarted = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, false);
        _cef.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var pt = e.GetCurrentPoint(_cef);
            _lastPointerPos = pt.Position;
            if (pt.Properties.PointerUpdateKind == Avalonia.Input.PointerUpdateKind.LeftButtonReleased)
            {
                _leftDownActive = false;
                _leftDragStarted = false;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        _cef.AddHandler(PointerCaptureLostEvent, (_, _) =>
        {
            if (_leftDownActive)
                ReleaseStuckLeftButton(_lastPointerPos);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
        // CefGlue pastes on Ctrl+V and Chromium pastes again from the same key: keep the key from Chromium.
        _cef.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.V && e.KeyModifiers == Avalonia.Input.KeyModifiers.Control) e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, false);
        // Avalonia sends no text for Enter, but Chromium needs the '\r' character to submit forms and search boxes.
        _cef.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) _cef.RaiseEvent(new Avalonia.Input.TextInputEventArgs { RoutedEvent = TextInputEvent, Text = "\r" });
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
    }

    private void ApplyAddress(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (string.Equals(_cef.Address, url, StringComparison.Ordinal))
        {
            if (_browserReady) _cef.Reload(false);
        }
        else
        {
            _cef.Address = url;
        }
        _cef.InvalidateVisual();
    }

    public void Navigate(Uri uri)
    {
        if (TryOpenExternalProtocol(uri.AbsoluteUri)) return;
        var target = uri.AbsoluteUri;
        bool ready;
        lock (_navLock)
        {
            _address = _loading = target;
            _hasCommittedLoad = false;
            ready = _browserReady;
            if (!ready) _pendingAddress = target;
        }
        if (ready) ApplyAddress(target);
        else _cef.Address = target; // also seed initial URL so AvaloniaCefBrowser boots straight into it
    }

    public void NavigateToString(string html, Uri? baseUri = null)
    {
        var dataUri = "data:text/html;charset=utf-8;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(html));
        bool ready;
        lock (_navLock)
        {
            _address = dataUri;
            _hasCommittedLoad = false;
            ready = _browserReady;
            if (!ready) _pendingAddress = dataUri;
        }
        if (ready) ApplyAddress(dataUri);
        else _cef.Address = dataUri;
    }

    public void GoBack() { _loading = null; if (_cef.CanGoBack) _cef.GoBack(); }
    public void GoForward() { _loading = null; if (_cef.CanGoForward) _cef.GoForward(); }
    public void Refresh() => _cef.Reload(false);
    public void Stop() { _loading = null; _cef.ExecuteJavaScript("window.stop()"); }
    public void ShowDevTools() => _cef.ShowDeveloperTools();
    public bool ShowPrintUI() { _cef.ExecuteJavaScript("window.print()"); return true; }
    public Task<Stream?> PrintToPdfStreamAsync() => Task.FromResult<Stream?>(null);
    public object? TryGetCookieManager() => null;

    public async Task<string?> InvokeScript(string script)
    {
        try
        {
            var result = await _cef.EvaluateJavaScript<object>(script);
            if (result is null) return null;
            return result is string s ? JsonSerializer.Serialize(s) : JsonSerializer.Serialize(result);
        }
        catch
        {
            return null;
        }
    }

    public IAsyncDisposable BeginReparentingAsync() => NoopAsyncDisposable.Instance;

    /// <summary>Focusing the view must focus the Chromium control inside it, or typing goes nowhere.</summary>
    public new bool Focus() => _cef.Focus();

    public void Dispose() => _cef.Dispose();

    private void RaiseWebMessage(string body) =>
        Dispatcher.UIThread.Post(() => WebMessageReceived?.Invoke(this, new AureviaWebMessageEventArgs { Body = body }));

    private bool HandleBeforeBrowse(string url, bool isMain)
    {
        // Intercept external custom URL schemes (claude://, vscode://, tg://, steam://, mailto:, etc.)
        // on BOTH main frames and hidden OAuth redirect iframes before CEF fails with ERR_UNKNOWN_URL_SCHEME.
        if (TryOpenExternalProtocol(url)) return true;
        if (!isMain) return false;
        _hasCommittedLoad = true;
        Uri.TryCreate(url, UriKind.Absolute, out var uri);
        var args = new AureviaNavStartedEventArgs { Request = uri };
        try
        {
            NavigationStarted?.Invoke(this, args);
        }
        catch
        {
            return false;
        }
        return args.Cancel;
    }

    private bool HandleBeforePopup(string targetUrl, string targetFrameName, CefWindowOpenDisposition targetDisposition, CefPopupFeatures popupFeatures,
        CefWindowInfo windowInfo, ref CefClient client, CefBrowserSettings settings)
    {
        if (TryOpenExternalProtocol(targetUrl)) return true;

        // Linked OAuth/SSO/login popups (NewPopup, named JS popups, about:blank, javascript:) MUST return false
        // from OnBeforePopup so window.open() returns a real Window handle and window.opener.postMessage() /
        // window.close() work (returning true breaks Google Sign-In with "Google didn't open").
        // Do NOT set CefRuntimeStyle.Alloy or SetAsWindowless here: CEF 156 crashes with SIGSEGV in
        // CefBrowserInfoManager::PopPendingPopup (libcef.so + 0x3400a24) for Alloy/OSR OnBeforePopup popups.
        bool isLinkedPopup = targetDisposition == CefWindowOpenDisposition.NewPopup
            || (!string.IsNullOrEmpty(targetFrameName) && !targetFrameName.StartsWith('_'))
            || string.IsNullOrWhiteSpace(targetUrl)
            || targetUrl.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
            || targetUrl.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase);
        if (isLinkedPopup)
            return Views.AureviaPopupWindow.Attach(targetUrl ?? "", popupFeatures, windowInfo, ref client, settings);

        // Normal links / new tabs / new windows open inside Aurevia's own BrowserWindow.
        if (Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            var args = new AureviaNewWindowEventArgs
            {
                Request = uri,
                IsPopup = false,
                IsNewWindow = targetDisposition == CefWindowOpenDisposition.NewWindow,
                Background = targetDisposition == CefWindowOpenDisposition.NewBackgroundTab,
                Width = popupFeatures.Width,
                Height = popupFeatures.Height,
            };
            Dispatcher.UIThread.Post(() => NewWindowRequested?.Invoke(this, args));
        }
        return true;
    }

    private void HandleRenderProcessTerminated(CefBrowser browser)
    {
        // Auto-recover if Chromium's renderer crashes on a cross-origin/COOP auth redirect so the tab never stays blank.
        Dispatcher.UIThread.Post(() =>
        {
            try { browser.Reload(); } catch { }
        });
    }

    public void WakeRenderer()
    {
        try
        {
            var host = _browser?.GetHost();
            if (host is not null)
            {
                host.WasHidden(false);
                host.NotifyMoveOrResizeStarted();
                host.WasResized();
                host.Invalidate(CefPaintElementType.View);
            }
        }
        catch { }
        _cef.InvalidateMeasure();
        _cef.InvalidateArrange();
        _cef.InvalidateVisual();
    }

    private CefBrowser? _lastBrowser;

    private void ApplyPreferredColorScheme(CefBrowser browser)
    {
        _lastBrowser = browser;
        try
        {
            var host = browser.GetHost();
            if (host is null) return;
            var dark = Services.CefBootstrap.IsDarkTheme;
            var scheme = dark ? "dark" : "light";
            var feature = CefDictionaryValue.Create();
            feature.SetString("name", "prefers-color-scheme");
            feature.SetString("value", scheme);
            var features = CefListValue.Create();
            features.SetDictionary(0, feature);
            var parameters = CefDictionaryValue.Create();
            parameters.SetList("features", features);
            host.ExecuteDevToolsMethod(0, "Emulation.setEmulatedMedia", parameters);

            var bgColor = CefDictionaryValue.Create();
            bgColor.SetInt("r", 255);
            bgColor.SetInt("g", 255);
            bgColor.SetInt("b", 255);
            bgColor.SetDouble("a", 1.0);
            var bgParams = CefDictionaryValue.Create();
            bgParams.SetDictionary("color", bgColor);
            host.ExecuteDevToolsMethod(0, "Emulation.setDefaultBackgroundColorOverride", bgParams);

            var autoDark = CefDictionaryValue.Create();
            autoDark.SetBool("enabled", PageForceDark);
            host.ExecuteDevToolsMethod(0, "Emulation.setAutoDarkModeOverride", autoDark);
        }
        catch { }
    }

    public static bool PageForceDark { get; set; }

    public void SetPageForceDark(bool enabled)
    {
        try
        {
            var host = _lastBrowser?.GetHost();
            if (host is null) return;
            var autoDark = CefDictionaryValue.Create();
            autoDark.SetBool("enabled", enabled);
            host.ExecuteDevToolsMethod(0, "Emulation.setAutoDarkModeOverride", autoDark);
        }
        catch { }
    }

    private void ReleaseStuckLeftButton(Point pos)
    {
        _leftDownActive = false;
        _leftDragStarted = false;
        try
        {
            _browser?.GetHost()?.SendMouseClickEvent(
                new CefMouseEvent((int)pos.X, (int)pos.Y, CefEventFlags.None),
                CefMouseButtonType.Left,
                mouseUp: true,
                clickCount: 1);
        }
        catch { }
    }

    private sealed class JsBridge(AureviaWebView owner)
    {
        public void Post(string body) => owner.RaiseWebMessage(body ?? "");
    }

    private sealed class PopupHandler(AureviaWebView owner) : LifeSpanHandler
    {
        protected override void OnAfterCreated(CefBrowser browser)
        {
            base.OnAfterCreated(browser);
            owner._browser = browser;
            owner.ApplyPreferredColorScheme(browser);
        }

        protected override bool OnBeforePopup(CefBrowser browser, CefFrame frame, int popupId, string targetUrl, string targetFrameName,
            CefWindowOpenDisposition targetDisposition, bool userGesture, CefPopupFeatures popupFeatures, CefWindowInfo windowInfo,
            ref CefClient client, CefBrowserSettings settings, ref CefDictionaryValue extraInfo, ref bool noJavascriptAccess)
            => owner.HandleBeforePopup(targetUrl, targetFrameName, targetDisposition, popupFeatures, windowInfo, ref client, settings);
    }

    private sealed class BrowseHandler(AureviaWebView owner) : RequestHandler
    {
        protected override bool OnBeforeBrowse(CefBrowser browser, CefFrame frame, CefRequest request, bool userGesture, bool isRedirect)
        {
            if (frame.IsMain) owner.ApplyPreferredColorScheme(browser);
            return owner.HandleBeforeBrowse(request.Url, frame.IsMain);
        }

        protected override void OnRenderProcessTerminated(CefBrowser browser, CefTerminationStatus status, int errorCode, string errorString)
            => owner.HandleRenderProcessTerminated(browser);

        private readonly AdRequestHandler _ads = new(owner);

        protected override CefResourceRequestHandler GetResourceRequestHandler(CefBrowser browser, CefFrame frame, CefRequest request,
            bool isNavigation, bool isDownload, string requestInitiator, ref bool disableDefaultHandling)
        {
            if (Services.MediaTranscodeRequestHandler.ShouldTranscode(request, isDownload))
                return Services.MediaTranscodeRequestHandler.Instance;
            bool shouldBlockAds = Services.Store.Data.AdBlock || Services.Downloads.HasActiveDownloads;
            if (!shouldBlockAds || request.ResourceType == CefResourceType.MainFrame || isDownload)
                return null!;
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || !Services.AdBlock.IsBlocked(uri))
                return null!;
            return _ads;
        }
    }

    private sealed class AdRequestHandler(AureviaWebView owner) : CefResourceRequestHandler
    {
        protected override CefCookieAccessFilter GetCookieAccessFilter(CefBrowser browser, CefFrame frame, CefRequest request) => null!;

        protected override CefReturnValue OnBeforeResourceLoad(CefBrowser browser, CefFrame frame, CefRequest request, CefCallback callback)
        {
            Dispatcher.UIThread.Post(() => owner.AdBlocked?.Invoke(owner, EventArgs.Empty));
            return CefReturnValue.Cancel;
        }
    }

    private sealed class CefCookieCollector : CefCookieVisitor
    {
        private readonly List<System.Net.Cookie> _cookies = new();
        private readonly TaskCompletionSource<List<System.Net.Cookie>> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<List<System.Net.Cookie>> Task => _tcs.Task;

        protected override bool Visit(CefCookie cookie, int count, int total, out bool delete)
        {
            delete = false;
            try
            {
                if (!string.IsNullOrEmpty(cookie.Name) && !string.IsNullOrEmpty(cookie.Domain))
                {
                    var c = new System.Net.Cookie(cookie.Name, cookie.Value ?? "", string.IsNullOrEmpty(cookie.Path) ? "/" : cookie.Path, cookie.Domain)
                    {
                        Secure = cookie.Secure,
                        HttpOnly = cookie.HttpOnly,
                    };
                    _cookies.Add(c);
                }
            }
            catch { }
            if (count + 1 >= total)
                _tcs.TrySetResult(_cookies);
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            _tcs.TrySetResult(_cookies);
            base.Dispose(disposing);
        }
    }

    internal sealed class CefDownloadsHandler : DownloadHandler
    {
        protected override bool CanDownload(CefBrowser browser, string url, string requestMethod) => true;

        internal static async Task<List<System.Net.Cookie>> ReadCefCookiesAsync(string url)
        {
            try
            {
                var mgr = CefCookieManager.GetGlobal(null);
                if (mgr == null) return new List<System.Net.Cookie>();
                var visitor = new CefCookieCollector();
                if (!mgr.VisitUrlCookies(url, includeHttpOnly: true, visitor))
                    return new List<System.Net.Cookie>();
                var completed = await Task.WhenAny(visitor.Task, Task.Delay(500));
                return completed == visitor.Task ? await visitor.Task : new List<System.Net.Cookie>();
            }
            catch
            {
                return new List<System.Net.Cookie>();
            }
        }

        protected override bool OnBeforeDownload(CefBrowser browser, CefDownloadItem downloadItem, string suggestedName, CefBeforeDownloadCallback callback)
        {
            var url = downloadItem.Url ?? downloadItem.OriginalUrl ?? "";
            var name = Services.Downloads.Sanitize(suggestedName)
                    ?? Services.Downloads.Sanitize(downloadItem.SuggestedFileName)
                    ?? Services.Downloads.NameFromUrl(url);
            var fullPath = Services.Downloads.Unique(Path.Combine(Services.Downloads.Folder, name));
            uint id = downloadItem.Id;
            long totalBytes = downloadItem.TotalBytes;
            bool eligibleForMultiThread =
                (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                && (totalBytes <= 0 || totalBytes >= Services.Downloads.MinMultiThreadSize);

            if (!eligibleForMultiThread)
            {
                Services.Downloads.TrackCefDownload(id, url, fullPath, totalBytes);
                callback.Continue(fullPath, showDialog: false);
                return true;
            }

            string? referer = null;
            try { referer = browser.GetMainFrame()?.Url; } catch { }

            _ = Task.Run(async () =>
            {
                try
                {
                    var cookies = await ReadCefCookiesAsync(url);
                    var (supported, probedTotal, headerName) = await Services.Downloads.ProbeRangeSupportAsync(url, cookies, referer);
                    if (supported && probedTotal >= Services.Downloads.MinMultiThreadSize)
                    {
                        var targetPath = fullPath;
                        if (!string.IsNullOrWhiteSpace(headerName) && string.IsNullOrWhiteSpace(suggestedName))
                            targetPath = Services.Downloads.Unique(Path.Combine(Services.Downloads.Folder, headerName));
                        try { callback.Dispose(); } catch { }
                        Services.Downloads.StartMultiThreaded(url, targetPath, probedTotal, cookies, referer);
                        return;
                    }
                }
                catch { }

                Services.Downloads.TrackCefDownload(id, url, fullPath, totalBytes);
                try { callback.Continue(fullPath, showDialog: false); } catch { }
            });
            return true;
        }

        protected override void OnDownloadUpdated(CefBrowser browser, CefDownloadItem downloadItem, CefDownloadItemCallback callback)
        {
            if (Services.Downloads.IsCefDownloadCancelled(downloadItem.Id))
                callback.Cancel();
            Services.Downloads.UpdateCefDownload(
                downloadItem.Id,
                downloadItem.FullPath,
                downloadItem.ReceivedBytes,
                downloadItem.TotalBytes,
                downloadItem.CurrentSpeed,
                downloadItem.IsComplete,
                downloadItem.IsCanceled,
                downloadItem.IsInterrupted,
                downloadItem.IsInterrupted ? downloadItem.InterruptReason.ToString() : null);
        }
    }

    internal sealed class FilewaveDialogHandler : DialogHandler
    {
        private static string? FindFilewave()
        {
            const string installed = "/usr/lib/voltrix/filewave/Filewave";
            if (File.Exists(installed)) return installed;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin").Split(':'))
            {
                var fm = Path.Combine(dir, "voltrix-filemanager");
                if (File.Exists(fm)) return fm;
            }
            return null;
        }

        private static string BuildFiltersArg(string[]? acceptFilters, string[]? acceptExtensions)
        {
            var globs = new List<string>();
            void AddToken(string? raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                var token = raw.Trim().ToLowerInvariant();
                if (token is "*" or "*/*") return;
                if (token.StartsWith('.'))
                {
                    globs.Add("*" + token);
                }
                else if (token.StartsWith("*."))
                {
                    globs.Add(token);
                }
                else if (token == "image/*")
                {
                    globs.AddRange(["*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.svg", "*.bmp", "*.ico", "*.avif"]);
                }
                else if (token == "video/*")
                {
                    globs.AddRange(["*.mp4", "*.mkv", "*.webm", "*.mov", "*.avi"]);
                }
                else if (token == "audio/*")
                {
                    globs.AddRange(["*.mp3", "*.wav", "*.flac", "*.ogg", "*.m4a", "*.opus"]);
                }
                else if (token == "text/*")
                {
                    globs.AddRange(["*.txt", "*.md", "*.csv", "*.json", "*.xml", "*.html", "*.css", "*.js", "*.ts"]);
                }
                else if (token.Contains('/'))
                {
                    var ext = token switch
                    {
                        "application/pdf" => "*.pdf",
                        "application/zip" => "*.zip",
                        "application/json" => "*.json",
                        "image/png" => "*.png",
                        "image/jpeg" => "*.jpg",
                        "image/webp" => "*.webp",
                        "image/gif" => "*.gif",
                        "image/svg+xml" => "*.svg",
                        _ => null
                    };
                    if (ext != null) globs.Add(ext);
                }
            }

            if (acceptExtensions != null)
                foreach (var ext in acceptExtensions)
                    foreach (var part in (ext ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries))
                        AddToken(part);
            if (acceptFilters != null)
                foreach (var f in acceptFilters)
                    foreach (var part in (f ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries))
                        AddToken(part);

            var unique = globs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (unique.Length == 0) return "";
            return $"Supported files|{string.Join(' ', unique)};;All files|*";
        }

        protected override bool OnFileDialog(CefBrowser browser, CefFileDialogMode mode, string title, string defaultFilePath,
            string[] acceptFilters, string[] acceptExtensions, string[] acceptDescriptions, CefFileDialogCallback callback)
        {
            if (!OperatingSystem.IsLinux()) return false;
            var filewave = FindFilewave();
            if (filewave is null) return false;

            var pickMode = mode switch
            {
                CefFileDialogMode.OpenMultiple => "files",
                CefFileDialogMode.OpenFolder => "folder",
                CefFileDialogMode.Save => "save",
                _ => "file",
            };
            var filtersArg = mode == CefFileDialogMode.OpenFolder ? "" : BuildFiltersArg(acceptFilters, acceptExtensions);

            _ = Task.Run(async () =>
            {
                try
                {
                    var psi = new ProcessStartInfo(filewave)
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add("--pick");
                    psi.ArgumentList.Add(pickMode);
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        psi.ArgumentList.Add("--title");
                        psi.ArgumentList.Add(title);
                    }
                    if (!string.IsNullOrWhiteSpace(filtersArg))
                    {
                        psi.ArgumentList.Add("--filters");
                        psi.ArgumentList.Add(filtersArg);
                        // Open on "All files"; Save keeps the specific filter so a typed name still gets its extension.
                        if (mode != CefFileDialogMode.Save)
                        {
                            psi.ArgumentList.Add("--filter-index");
                            psi.ArgumentList.Add("1");
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(defaultFilePath))
                    {
                        if (Directory.Exists(defaultFilePath))
                        {
                            psi.ArgumentList.Add("--start");
                            psi.ArgumentList.Add(defaultFilePath);
                        }
                        else
                        {
                            var dir = Path.GetDirectoryName(defaultFilePath);
                            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                            {
                                psi.ArgumentList.Add("--start");
                                psi.ArgumentList.Add(dir);
                            }
                            var name = Path.GetFileName(defaultFilePath);
                            if (mode == CefFileDialogMode.Save && !string.IsNullOrWhiteSpace(name))
                            {
                                psi.ArgumentList.Add("--name");
                                psi.ArgumentList.Add(name);
                            }
                        }
                    }

                    using var proc = Process.Start(psi);
                    if (proc is null) { callback.Cancel(); return; }
                    var output = await proc.StandardOutput.ReadToEndAsync();
                    // Filewave prints paths only when accepted; don't wait for exit, CEF stops .NET seeing it (hangs forever).
                    var chosen = output
                        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                        .Where(line => !line.StartsWith("#filter ", StringComparison.Ordinal))
                        .ToArray();
                    if (chosen.Length > 0) callback.Continue(chosen);
                    else callback.Cancel();
                }
                catch
                {
                    try { callback.Cancel(); } catch { }
                }
            });
            return true;
        }

        internal static async Task<string?> PickSaveFileAsync(Control? owner, string title, string defaultName, bool isImage)
        {
            if (OperatingSystem.IsLinux())
            {
                var filewave = FindFilewave();
                if (filewave is not null)
                {
                    try
                    {
                        var psi = new ProcessStartInfo(filewave)
                        {
                            UseShellExecute = false,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                        };
                        psi.ArgumentList.Add("--pick");
                        psi.ArgumentList.Add("save");
                        psi.ArgumentList.Add("--title");
                        psi.ArgumentList.Add(title);
                        psi.ArgumentList.Add("--start");
                        psi.ArgumentList.Add(Services.Downloads.Folder);
                        if (!string.IsNullOrWhiteSpace(defaultName))
                        {
                            psi.ArgumentList.Add("--name");
                            psi.ArgumentList.Add(defaultName);
                        }
                        if (isImage)
                        {
                            psi.ArgumentList.Add("--filters");
                            psi.ArgumentList.Add("Images|*.png *.jpg *.jpeg *.webp *.gif *.svg *.bmp *.avif;;All files|*");
                        }

                        using var proc = Process.Start(psi);
                        if (proc is not null)
                        {
                            var output = await proc.StandardOutput.ReadToEndAsync();
                            // Filewave prints paths only when accepted; don't wait for exit, CEF stops .NET seeing it (hangs forever).
                            var chosen = output
                                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                                .FirstOrDefault(line => !line.StartsWith("#filter ", StringComparison.Ordinal));
                            return string.IsNullOrWhiteSpace(chosen) ? null : chosen;
                        }
                    }
                    catch { }
                }
            }

            // Cross-platform fallback (Windows / macOS / Linux without Filewave)
            return await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var top = owner is not null ? TopLevel.GetTopLevel(owner) : null;
                if (top?.StorageProvider is null) return null;
                var file = await top.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
                {
                    Title = title,
                    SuggestedFileName = defaultName,
                });
                return file?.Path.LocalPath;
            });
        }
    }

    private void RaiseOpenUrl(string url, bool isNewWindow = false, bool background = false)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        Dispatcher.UIThread.Post(() => NewWindowRequested?.Invoke(this, new AureviaNewWindowEventArgs
        {
            Request = uri,
            IsPopup = false,
            IsNewWindow = isNewWindow,
            Background = background,
        }));
    }

    private void CopyTextToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null) await clipboard.SetTextAsync(text);
            }
            catch { }
        });
    }

    private ContextMenu? _activeContextMenu;

    private sealed record ContextMenuSnapshot(
        int X,
        int Y,
        string LinkUrl,
        string SourceUrl,
        string PageUrl,
        string SelectionText,
        CefContextMenuMediaType MediaType,
        bool HasImageContents,
        bool IsEditable,
        CefContextMenuEditStateFlags EditState,
        bool CanGoBack,
        bool CanGoForward);

    private void ShowCustomContextMenu(ContextMenuSnapshot s, CefBrowser browser, CefFrame frame)
    {
        if (_activeContextMenu is not null)
        {
            try { _activeContextMenu.Close(); } catch { }
            _activeContextMenu = null;
        }

        var menu = new ContextMenu
        {
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupAnchor.TopLeft,
            PlacementGravity = PopupGravity.BottomRight,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipX
                | PopupPositionerConstraintAdjustment.FlipY
                | PopupPositionerConstraintAdjustment.SlideX
                | PopupPositionerConstraintAdjustment.SlideY,
        };

        bool hasLink = !string.IsNullOrWhiteSpace(s.LinkUrl);
        bool hasImage = (s.HasImageContents || s.MediaType == CefContextMenuMediaType.Image)
            && !string.IsNullOrWhiteSpace(s.SourceUrl);
        bool hasMedia = (s.MediaType is CefContextMenuMediaType.Video or CefContextMenuMediaType.Audio)
            && !string.IsNullOrWhiteSpace(s.SourceUrl);
        bool isEditable = s.IsEditable;
        string selection = s.SelectionText.Trim();
        bool hasSelection = selection.Length > 0;
        bool needSep = false;

        void MaybeSep()
        {
            if (needSep) { menu.Items.Add(new Separator()); needSep = false; }
        }

        void AddItem(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }

        if (hasLink)
        {
            AddItem("Open link in new tab", () => RaiseOpenUrl(s.LinkUrl, isNewWindow: false, background: true));
            AddItem("Open link in new window", () => RaiseOpenUrl(s.LinkUrl, isNewWindow: true, background: false));
            AddItem("Copy link address", () => CopyTextToClipboard(s.LinkUrl));
            AddItem("Save link as...", () => _ = AureviaContextMenuHandler.SaveUrlAsAsync(this, browser, s.LinkUrl, s.PageUrl, isImage: false));
            needSep = true;
        }

        if (hasImage)
        {
            MaybeSep();
            AddItem("Open image in new tab", () => RaiseOpenUrl(s.SourceUrl, isNewWindow: false, background: false));
            AddItem("Save image as...", () => _ = AureviaContextMenuHandler.SaveUrlAsAsync(this, browser, s.SourceUrl, s.PageUrl, isImage: true));
            AddItem("Copy image", () => _ = AureviaContextMenuHandler.CopyImageAsync(s.SourceUrl, s.PageUrl));
            AddItem("Copy image address", () => CopyTextToClipboard(s.SourceUrl));
            needSep = true;
        }

        if (hasMedia)
        {
            MaybeSep();
            AddItem("Open media in new tab", () => RaiseOpenUrl(s.SourceUrl, isNewWindow: false, background: false));
            AddItem("Save media as...", () => _ = AureviaContextMenuHandler.SaveUrlAsAsync(this, browser, s.SourceUrl, s.PageUrl, isImage: false));
            AddItem("Copy media address", () => CopyTextToClipboard(s.SourceUrl));
            needSep = true;
        }

        if (isEditable)
        {
            MaybeSep();
            var edit = s.EditState;
            AddItem("Undo", () => frame.Undo(), edit.HasFlag(CefContextMenuEditStateFlags.CanUndo));
            AddItem("Redo", () => frame.Redo(), edit.HasFlag(CefContextMenuEditStateFlags.CanRedo));
            menu.Items.Add(new Separator());
            AddItem("Cut", () => frame.Cut(), edit.HasFlag(CefContextMenuEditStateFlags.CanCut));
            AddItem("Copy", () => frame.Copy(), edit.HasFlag(CefContextMenuEditStateFlags.CanCopy));
            AddItem("Paste", () => frame.Paste(), edit.HasFlag(CefContextMenuEditStateFlags.CanPaste));
            AddItem("Select all", () => frame.SelectAll(), edit.HasFlag(CefContextMenuEditStateFlags.CanSelectAll));
            needSep = true;
        }
        else if (hasSelection)
        {
            MaybeSep();
            AddItem("Copy", () => frame.Copy());
            var preview = selection.Length > 28 ? selection[..28] + "…" : selection;
            AddItem($"Search Google for \"{preview}\"", () => RaiseOpenUrl("https://www.google.com/search?q=" + Uri.EscapeDataString(selection)));
            needSep = true;
        }

        if (!isEditable)
        {
            MaybeSep();
            AddItem("Back", () => { if (browser.CanGoBack) browser.GoBack(); }, s.CanGoBack);
            AddItem("Forward", () => { if (browser.CanGoForward) browser.GoForward(); }, s.CanGoForward);
            AddItem("Reload", () => browser.Reload());
            menu.Items.Add(new Separator());
            AddItem("Print...", () => ShowPrintUI());
            if (!string.IsNullOrWhiteSpace(s.PageUrl) && !s.PageUrl.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase))
                AddItem("View page source", () => RaiseOpenUrl("view-source:" + s.PageUrl));
            needSep = true;
        }

        MaybeSep();
        AddItem("Inspect", () => ShowDevTools());

        // Position at the exact right-click point inside _cef (in DIPs).
        double px = s.X > 0 || s.Y > 0 ? s.X : _lastPointerPos.X;
        double py = s.X > 0 || s.Y > 0 ? s.Y : _lastPointerPos.Y;
        if (_cef.Bounds.Width > 0 && _cef.Bounds.Height > 0)
        {
            px = Math.Clamp(px, 1, _cef.Bounds.Width - 1);
            py = Math.Clamp(py, 1, _cef.Bounds.Height - 1);
        }
        menu.PlacementRect = new Rect(px, py, 1, 1);

        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeContextMenu, menu))
                _activeContextMenu = null;
        };

        _activeContextMenu = menu;
        menu.Open(_cef);
    }

    private sealed class AureviaContextMenuHandler(AureviaWebView owner) : ContextMenuHandler
    {
        protected override void OnBeforeContextMenu(CefBrowser browser, CefFrame frame, CefContextMenuParams state, CefMenuModel model)
        {
            // Clear CEF's model so AvaloniaCefBrowser's built-in OpenContextMenu (which opens at (0,0) on Wayland)
            // does not show; instead we display our own Avalonia ContextMenu anchored at the exact click point.
            model.Clear();

            var snapshot = new ContextMenuSnapshot(
                state.X,
                state.Y,
                state.LinkUrl ?? "",
                state.SourceUrl ?? "",
                state.PageUrl ?? "",
                state.SelectionText ?? "",
                state.MediaType,
                state.HasImageContents,
                state.IsEditable,
                state.EditState,
                browser.CanGoBack,
                browser.CanGoForward);

            Dispatcher.UIThread.Post(() => owner.ShowCustomContextMenu(snapshot, browser, frame));
        }

        private static bool TryDecodeDataUri(string url, out string mime, out byte[] bytes)
        {
            mime = "application/octet-stream";
            bytes = Array.Empty<byte>();
            if (!url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return false;
            int comma = url.IndexOf(',');
            if (comma < 0) return false;
            string meta = url[5..comma];
            string payload = url[(comma + 1)..];
            bool isBase64 = meta.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
            string mediaPart = isBase64 ? meta[..^7] : meta;
            int semi = mediaPart.IndexOf(';');
            if (semi >= 0) mediaPart = mediaPart[..semi];
            if (!string.IsNullOrWhiteSpace(mediaPart)) mime = mediaPart.Trim();
            try
            {
                bytes = isBase64 ? Convert.FromBase64String(payload) : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ExtensionForMime(string mime) => mime.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/svg+xml" => ".svg",
            "image/bmp" => ".bmp",
            "image/avif" => ".avif",
            "image/x-icon" or "image/vnd.microsoft.icon" => ".ico",
            _ => ".png",
        };

        private static string InferDefaultName(string url, bool isImage)
        {
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = url.IndexOf(',');
                string meta = comma > 5 ? url[5..comma] : "";
                string mime = meta.Split(';')[0];
                return (isImage ? "image" : "download") + ExtensionForMime(mime);
            }
            string name = Services.Downloads.NameFromUrl(url);
            if (isImage)
            {
                string ext = Path.GetExtension(name).ToLowerInvariant();
                if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".svg" or ".bmp" or ".avif" or ".ico"))
                {
                    if (name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || name == "download")
                        name = "image.png";
                    else
                        name += ".png";
                }
            }
            return name;
        }

        internal static async Task SaveUrlAsAsync(AureviaWebView owner, CefBrowser browser, string url, string? referer, bool isImage)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            string defaultName = InferDefaultName(url, isImage);
            string title = isImage ? "Save image as" : "Save as";
            string? targetPath = await FilewaveDialogHandler.PickSaveFileAsync(owner, title, defaultName, isImage);
            if (string.IsNullOrWhiteSpace(targetPath)) return;

            if (TryDecodeDataUri(url, out _, out var dataBytes))
            {
                try
                {
                    var dir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                    await File.WriteAllBytesAsync(targetPath, dataBytes);
                    Services.Downloads.RecordCompleted(url, targetPath, dataBytes.Length);
                }
                catch { }
                return;
            }

            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var cookies = await CefDownloadsHandler.ReadCefCookiesAsync(url);
                Services.Downloads.StartSaveAs(url, targetPath, cookies, referer);
                return;
            }

            try { browser.GetHost()?.StartDownload(url); } catch { }
        }

        internal static async Task CopyImageAsync(string url, string? referer)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            byte[]? raw = null;
            string mime = "image/png";

            if (TryDecodeDataUri(url, out var dataMime, out var dataBytes))
            {
                raw = dataBytes;
                mime = dataMime;
            }
            else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var cookies = await CefDownloadsHandler.ReadCefCookiesAsync(url);
                    var jar = new System.Net.CookieContainer();
                    foreach (var c in cookies) { try { jar.Add(c); } catch { } }
                    using var handler = new System.Net.Http.HttpClientHandler { CookieContainer = jar, AllowAutoRedirect = true };
                    using var http = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
                    using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
                    req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/138.0.0.0 Safari/537.36");
                    if (!string.IsNullOrWhiteSpace(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var refUri))
                        req.Headers.Referrer = refUri;
                    using var resp = await http.SendAsync(req);
                    if (!resp.IsSuccessStatusCode) return;
                    raw = await resp.Content.ReadAsByteArrayAsync();
                    mime = resp.Content.Headers.ContentType?.MediaType ?? "image/png";
                }
                catch { return; }
            }

            if (raw is null || raw.Length == 0) return;

            // Convert to PNG when possible so Wayland/X11 clipboard pastes cleanly into any target app.
            byte[] payload = raw;
            string targetMime = mime;
            bool isPng = raw.Length >= 8 && raw[0] == 0x89 && raw[1] == 0x50 && raw[2] == 0x4E && raw[3] == 0x47;
            if (!isPng)
            {
                try
                {
                    using var src = new MemoryStream(raw);
                    using var bmp = new Avalonia.Media.Imaging.Bitmap(src);
                    using var dst = new MemoryStream();
                    bmp.Save(dst);
                    payload = dst.ToArray();
                    targetMime = "image/png";
                }
                catch { }
            }
            else
            {
                targetMime = "image/png";
            }

            if (OperatingSystem.IsLinux())
            {
                try
                {
                    var psi = new ProcessStartInfo("wl-copy") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true };
                    psi.ArgumentList.Add("--type");
                    psi.ArgumentList.Add(targetMime);
                    using var proc = Process.Start(psi);
                    if (proc is not null)
                    {
                        await proc.StandardInput.BaseStream.WriteAsync(payload);
                        proc.StandardInput.Close();
                        await proc.WaitForExitAsync();
                        if (proc.ExitCode == 0) return;
                    }
                }
                catch { }
                try
                {
                    var psi = new ProcessStartInfo("xclip") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true };
                    psi.ArgumentList.Add("-selection");
                    psi.ArgumentList.Add("clipboard");
                    psi.ArgumentList.Add("-t");
                    psi.ArgumentList.Add(targetMime);
                    using var proc = Process.Start(psi);
                    if (proc is not null)
                    {
                        await proc.StandardInput.BaseStream.WriteAsync(payload);
                        proc.StandardInput.Close();
                        await proc.WaitForExitAsync();
                    }
                }
                catch { }
            }
        }
    }

    private sealed class NoopAsyncDisposable : IAsyncDisposable
    {
        public static readonly NoopAsyncDisposable Instance = new();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
