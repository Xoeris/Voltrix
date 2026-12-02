using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Xilium.CefGlue;

namespace Aurevia.Views;

/// <summary>
/// Linked CEF OSR popup window hosted inside a native dark Avalonia window.
/// Used for OAuth/SSO/login popups (e.g. Sign in with Google) so window.open(), window.opener.postMessage(),
/// and window.close() work seamlessly without spawning a bare white Chromium window or punching transparent holes.
/// </summary>
public sealed class AureviaPopupWindow : Window
{
    private readonly Image _surface;
    private readonly TextBlock _titleText;
    private readonly TextBlock _urlText;
    private readonly object _bmpLock = new();
    private WriteableBitmap? _bitmap;
    private CefBrowser? _browser;
    private int _viewW, _viewH;
    private bool _closingFromCef;
    private volatile bool _closed;

    private static readonly object ActiveClientsLock = new();
    private static readonly HashSet<PopupCefClient> ActiveClients = new();

    private AureviaPopupWindow(int width, int height, string initialUrl)
    {
        Title = "Aurevia";
        Width = Math.Clamp(width > 0 ? width : 520, 360, 1400);
        Height = Math.Clamp(height > 0 ? height : 680, 360, 1100);
        MinWidth = 360;
        MinHeight = 320;
        Background = new SolidColorBrush(Color.Parse("#141418"));
        TransparencyLevelHint = new[] { WindowTransparencyLevel.None };
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _titleText = new TextBlock
        {
            Text = "Loading…",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E8E6F0")),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _urlText = new TextBlock
        {
            Text = initialUrl,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#8E8C9E")),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var header = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#18181E")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2B2B35")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            // Reserve 148px on the right for Voltrix's extended-titlebar OS caption buttons (–, □, ×).
            Padding = new Thickness(12, 6, 148, 6),
            MinHeight = 40,
            Child = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _titleText, _urlText },
            },
        };
        header.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(header).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };

        _surface = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        var host = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#141418")),
            Focusable = true,
            Child = _surface,
        };

        _viewW = (int)Width;
        _viewH = (int)Math.Max(200, Height - 44);

        host.SizeChanged += (_, e) =>
        {
            int w = Math.Max(1, (int)Math.Round(e.NewSize.Width));
            int h = Math.Max(1, (int)Math.Round(e.NewSize.Height));
            if (w == _viewW && h == _viewH) return;
            _viewW = w;
            _viewH = h;
            _browser?.GetHost()?.WasResized();
        };

        host.PointerMoved += (_, e) =>
        {
            var pt = e.GetPosition(host);
            var me = MakeMouseEvent(pt, e.KeyModifiers, e.GetCurrentPoint(host).Properties);
            _browser?.GetHost()?.SendMouseMoveEvent(me, false);
        };
        host.PointerExited += (_, e) =>
        {
            var pt = e.GetPosition(host);
            var me = MakeMouseEvent(pt, e.KeyModifiers, e.GetCurrentPoint(host).Properties);
            _browser?.GetHost()?.SendMouseMoveEvent(me, true);
        };
        host.PointerPressed += (_, e) =>
        {
            host.Focus();
            var pt = e.GetPosition(host);
            var props = e.GetCurrentPoint(host).Properties;
            var btn = props.IsRightButtonPressed ? CefMouseButtonType.Right
                    : props.IsMiddleButtonPressed ? CefMouseButtonType.Middle
                    : CefMouseButtonType.Left;
            var me = MakeMouseEvent(pt, e.KeyModifiers, props);
            _browser?.GetHost()?.SendMouseClickEvent(me, btn, false, Math.Max(1, e.ClickCount));
        };
        host.PointerReleased += (_, e) =>
        {
            var pt = e.GetPosition(host);
            var btn = e.InitialPressMouseButton == MouseButton.Right ? CefMouseButtonType.Right
                    : e.InitialPressMouseButton == MouseButton.Middle ? CefMouseButtonType.Middle
                    : CefMouseButtonType.Left;
            var me = MakeMouseEvent(pt, e.KeyModifiers, e.GetCurrentPoint(host).Properties);
            _browser?.GetHost()?.SendMouseClickEvent(me, btn, true, 1);
        };
        host.PointerWheelChanged += (_, e) =>
        {
            var pt = e.GetPosition(host);
            var me = MakeMouseEvent(pt, e.KeyModifiers, e.GetCurrentPoint(host).Properties);
            _browser?.GetHost()?.SendMouseWheelEvent(me, (int)(e.Delta.X * 120), (int)(e.Delta.Y * 120));
        };
        host.KeyDown += (_, e) =>
        {
            var vk = ToWindowsVirtualKey(e.Key);
            var mods = ToCefModifiers(e.KeyModifiers);
            _browser?.GetHost()?.SendKeyEvent(new CefKeyEvent
            {
                EventType = CefKeyEventType.RawKeyDown,
                WindowsKeyCode = vk,
                Modifiers = mods,
            });
            if (e.Key == Key.Enter)
            {
                _browser?.GetHost()?.SendKeyEvent(new CefKeyEvent
                {
                    EventType = CefKeyEventType.Char,
                    WindowsKeyCode = '\r',
                    Character = '\r',
                    UnmodifiedCharacter = '\r',
                    Modifiers = mods,
                });
            }
            e.Handled = true;
        };
        host.KeyUp += (_, e) =>
        {
            _browser?.GetHost()?.SendKeyEvent(new CefKeyEvent
            {
                EventType = CefKeyEventType.KeyUp,
                WindowsKeyCode = ToWindowsVirtualKey(e.Key),
                Modifiers = ToCefModifiers(e.KeyModifiers),
            });
            e.Handled = true;
        };
        host.TextInput += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Text)) return;
            foreach (var ch in e.Text)
            {
                _browser?.GetHost()?.SendKeyEvent(new CefKeyEvent
                {
                    EventType = CefKeyEventType.Char,
                    WindowsKeyCode = ch,
                    Character = ch,
                    UnmodifiedCharacter = ch,
                });
            }
            e.Handled = true;
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(header, 0);
        Grid.SetRow(host, 1);
        root.Children.Add(header);
        root.Children.Add(host);
        Content = root;

        Closing += (_, _) =>
        {
            _closed = true;
            if (!_closingFromCef && _browser is { } b)
            {
                try { b.GetHost()?.CloseBrowser(true); } catch { }
            }
        };
    }

    /// <summary>
    /// Configures <paramref name="windowInfo"/> and <paramref name="client"/> inside <c>OnBeforePopup</c>
    /// so CEF creates a real linked OSR popup (preserving <c>window.opener</c>) rendered in an Aurevia window.
    /// </summary>
    public static bool Attach(string targetUrl, CefPopupFeatures popupFeatures, CefWindowInfo windowInfo, ref CefClient client, CefBrowserSettings settings)
    {
        int w = popupFeatures.Width is >= 320 and <= 1400 ? popupFeatures.Width.Value : 520;
        int h = popupFeatures.Height is >= 320 and <= 1100 ? popupFeatures.Height.Value : 680;
        var popupClient = new PopupCefClient(w, h, targetUrl);
        lock (ActiveClientsLock) ActiveClients.Add(popupClient);
        // CEF 156 defaults to Chrome runtime style, which does not support windowless (OSR) popups and
        // crashes in CefBrowserInfoManager::PopPendingPopup if SetAsWindowless is used without Alloy style.
        windowInfo.RuntimeStyle = CefRuntimeStyle.Alloy;
        windowInfo.SetAsWindowless(IntPtr.Zero, false);
        settings.WindowlessFrameRate = 60;
        settings.BackgroundColor = Services.CefBootstrap.IsDarkTheme
            ? new CefColor(255, 20, 20, 24)
            : new CefColor(255, 255, 255, 255);
        client = popupClient;
        Dispatcher.UIThread.Post(() => popupClient.EnsureWindowShown());
        return false; // let CEF create the linked popup using our OSR client
    }

    private void OnBrowserCreated(CefBrowser browser)
    {
        _browser = browser;
        ApplyThemeAndOpaqueBg(browser);
        Dispatcher.UIThread.Post(() =>
        {
            var host = _browser?.GetHost();
            host?.WasHidden(false);
            host?.WasResized();
            host?.Invalidate(CefPaintElementType.View);
        });
    }

    private void OnBrowserClosed()
    {
        _closingFromCef = true;
        _browser = null;
        Dispatcher.UIThread.Post(() =>
        {
            try { Close(); } catch { }
        });
    }

    private void OnTitleChanged(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        Dispatcher.UIThread.Post(() =>
        {
            Title = title + " - Aurevia";
            _titleText.Text = title;
        });
    }

    private void OnAddressChanged(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        Dispatcher.UIThread.Post(() => _urlText.Text = url);
    }

    private void PaintFrame(IntPtr buffer, int width, int height)
    {
        if (_closed || buffer == IntPtr.Zero || width <= 0 || height <= 0) return;
        int byteCount = width * height * 4;
        var copy = new byte[byteCount];
        Marshal.Copy(buffer, copy, 0, byteCount);
        // Force alpha = 255 on every pixel so transparent web pages (e.g. Google GSI) never punch transparent holes.
        for (int i = 3; i < byteCount; i += 4)
        {
            if (copy[i] == 0)
            {
                copy[i - 3] = 24;
                copy[i - 2] = 20;
                copy[i - 1] = 20;
                copy[i] = 255;
            }
            else if (copy[i] < 255)
            {
                copy[i] = 255;
            }
        }
        Dispatcher.UIThread.Post(() =>
        {
            lock (_bmpLock)
            {
                if (_bitmap == null || _bitmap.PixelSize.Width != width || _bitmap.PixelSize.Height != height)
                {
                    _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    _surface.Source = _bitmap;
                }
                using var fb = _bitmap.Lock();
                int dstStride = fb.RowBytes;
                int srcStride = width * 4;
                if (dstStride == srcStride)
                {
                    Marshal.Copy(copy, 0, fb.Address, byteCount);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(copy, y * srcStride, fb.Address + y * dstStride, srcStride);
                }
            }
            _surface.InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    private static void ApplyThemeAndOpaqueBg(CefBrowser browser)
    {
        try
        {
            var host = browser.GetHost();
            if (host is null) return;
            var dark = Services.CefBootstrap.IsDarkTheme;
            var feature = CefDictionaryValue.Create();
            feature.SetString("name", "prefers-color-scheme");
            feature.SetString("value", dark ? "dark" : "light");
            var features = CefListValue.Create();
            features.SetDictionary(0, feature);
            var parameters = CefDictionaryValue.Create();
            parameters.SetList("features", features);
            host.ExecuteDevToolsMethod(0, "Emulation.setEmulatedMedia", parameters);

            var bg = CefDictionaryValue.Create();
            bg.SetInt("r", dark ? 20 : 255);
            bg.SetInt("g", dark ? 20 : 255);
            bg.SetInt("b", dark ? 24 : 255);
            bg.SetDouble("a", 1.0);
            var bgParams = CefDictionaryValue.Create();
            bgParams.SetDictionary("color", bg);
            host.ExecuteDevToolsMethod(0, "Emulation.setDefaultBackgroundColorOverride", bgParams);
        }
        catch { }
    }

    private static CefMouseEvent MakeMouseEvent(Point pt, KeyModifiers mods, PointerPointProperties props)
    {
        var m = ToCefModifiers(mods);
        if (props.IsLeftButtonPressed) m |= CefEventFlags.LeftMouseButton;
        if (props.IsRightButtonPressed) m |= CefEventFlags.RightMouseButton;
        if (props.IsMiddleButtonPressed) m |= CefEventFlags.MiddleMouseButton;
        return new CefMouseEvent((int)Math.Round(pt.X), (int)Math.Round(pt.Y), m);
    }

    private static CefEventFlags ToCefModifiers(KeyModifiers mods)
    {
        var f = CefEventFlags.None;
        if (mods.HasFlag(KeyModifiers.Shift)) f |= CefEventFlags.ShiftDown;
        if (mods.HasFlag(KeyModifiers.Control)) f |= CefEventFlags.ControlDown;
        if (mods.HasFlag(KeyModifiers.Alt)) f |= CefEventFlags.AltDown;
        return f;
    }

    private static int ToWindowsVirtualKey(Key key) => key switch
    {
        Key.Back => 0x08,
        Key.Tab => 0x09,
        Key.Enter => 0x0D,
        Key.Escape => 0x1B,
        Key.Space => 0x20,
        Key.PageUp => 0x21,
        Key.PageDown => 0x22,
        Key.End => 0x23,
        Key.Home => 0x24,
        Key.Left => 0x25,
        Key.Up => 0x26,
        Key.Right => 0x27,
        Key.Down => 0x28,
        Key.Delete => 0x2E,
        >= Key.D0 and <= Key.D9 => 0x30 + (key - Key.D0),
        >= Key.A and <= Key.Z => 0x41 + (key - Key.A),
        _ => 0,
    };

    private sealed class PopupCefClient : CefClient
    {
        private readonly int _initW, _initH;
        private readonly string _initUrl;
        private readonly PopupRenderHandler _render;
        private readonly PopupLifeSpanHandler _lifeSpan;
        private readonly PopupDisplayHandler _display;
        private readonly Controls.AureviaWebView.CefDownloadsHandler _download = new();
        private readonly Controls.AureviaWebView.FilewaveDialogHandler _dialog = new();
        internal AureviaPopupWindow? Window;
        private CefBrowser? _pendingBrowser;

        public PopupCefClient(int w, int h, string url)
        {
            _initW = w;
            _initH = h;
            _initUrl = url;
            _render = new PopupRenderHandler(this);
            _lifeSpan = new PopupLifeSpanHandler(this);
            _display = new PopupDisplayHandler(this);
        }

        private readonly object _attachLock = new();

        public void EnsureWindowShown()
        {
            if (Window is not null) return;
            var win = new AureviaPopupWindow(_initW, _initH, _initUrl);
            CefBrowser? pending;
            lock (_attachLock)
            {
                Window = win;
                pending = _pendingBrowser;
                _pendingBrowser = null;
            }
            win.Show();
            if (pending is not null)
                win.OnBrowserCreated(pending);
        }

        internal void AttachBrowser(CefBrowser browser)
        {
            AureviaPopupWindow? win;
            lock (_attachLock)
            {
                win = Window;
                if (win is null) _pendingBrowser = browser;
            }
            if (win is not null) win.OnBrowserCreated(browser);
        }

        internal (int W, int H) ViewSize => Window is { } w ? (Math.Max(1, w._viewW), Math.Max(1, w._viewH)) : (_initW, Math.Max(200, _initH - 44));

        protected override CefRenderHandler GetRenderHandler() => _render;
        protected override CefLifeSpanHandler GetLifeSpanHandler() => _lifeSpan;
        protected override CefDisplayHandler GetDisplayHandler() => _display;
        protected override CefDownloadHandler GetDownloadHandler() => _download;
        protected override CefDialogHandler GetDialogHandler() => _dialog;
    }

    private sealed class PopupRenderHandler(PopupCefClient owner) : CefRenderHandler
    {
        protected override CefAccessibilityHandler GetAccessibilityHandler() => null!;

        protected override void GetViewRect(CefBrowser browser, out CefRectangle rect)
        {
            var (w, h) = owner.ViewSize;
            rect = new CefRectangle(0, 0, w, h);
        }

        protected override bool GetScreenInfo(CefBrowser browser, CefScreenInfo screenInfo)
        {
            var (w, h) = owner.ViewSize;
            screenInfo.DeviceScaleFactor = 1.0f;
            screenInfo.Rectangle = new CefRectangle(0, 0, w, h);
            screenInfo.AvailableRectangle = new CefRectangle(0, 0, w, h);
            return true;
        }
        protected override void OnPopupSize(CefBrowser browser, CefRectangle rect) { }
        protected override void OnAcceleratedPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, CefAcceleratedPaintInfo info) { }
        protected override void OnScrollOffsetChanged(CefBrowser browser, double x, double y) { }
        protected override void OnImeCompositionRangeChanged(CefBrowser browser, CefRange selectedRange, CefRectangle[] characterBounds) { }

        protected override void OnPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, IntPtr buffer, int width, int height)
        {
            if (type == CefPaintElementType.View)
                owner.Window?.PaintFrame(buffer, width, height);
        }
    }

    private sealed class PopupLifeSpanHandler(PopupCefClient owner) : CefLifeSpanHandler
    {
        protected override void OnAfterCreated(CefBrowser browser) => owner.AttachBrowser(browser);
        protected override void OnBeforeClose(CefBrowser browser)
        {
            lock (ActiveClientsLock) ActiveClients.Remove(owner);
            owner.Window?.OnBrowserClosed();
        }
        protected override bool OnBeforePopup(CefBrowser browser, CefFrame frame, int popupId, string targetUrl, string targetFrameName,
            CefWindowOpenDisposition targetDisposition, bool userGesture, CefPopupFeatures popupFeatures, CefWindowInfo windowInfo,
            ref CefClient client, CefBrowserSettings settings, ref CefDictionaryValue extraInfo, ref bool noJavascriptAccess)
            => Attach(targetUrl ?? "", popupFeatures, windowInfo, ref client, settings);
    }

    private sealed class PopupDisplayHandler(PopupCefClient owner) : CefDisplayHandler
    {
        protected override void OnTitleChange(CefBrowser browser, string title) => owner.Window?.OnTitleChanged(title);
        protected override void OnAddressChange(CefBrowser browser, CefFrame frame, string url)
        {
            if (frame.IsMain) owner.Window?.OnAddressChanged(url);
        }
    }
}
