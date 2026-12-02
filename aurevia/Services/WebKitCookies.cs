using System.Runtime.InteropServices;

namespace Aurevia.Services;

/// <summary>
/// Turns on WebKitGTK's own persistent cookie storage (SQLite) for the web view Avalonia embeds. Avalonia's NativeWebView hides the engine (its cookie
/// manager is null with WebKitGTK 4.1, and it never calls webkit_cookie_manager_set_persistent_storage), but it does expose the X11 window id of the
/// embedded view. From that id GTK gives back the real widget tree, the WebKitWebView in it gives its cookie manager, and the call is made on the
/// GTK thread through g_idle_add. Every step is checked; on any failure it returns false and the browser carries on as before (cookies in memory).
/// Linux/X11 only.
/// </summary>
internal static class WebKitCookies
{
    private const string Gdk = "libgdk-3.so.0", Gtk = "libgtk-3.so.0", GObj = "libgobject-2.0.so.0", Glib = "libglib-2.0.so.0", Web = "libwebkit2gtk-4.1.so.0";

    [DllImport(Gdk)] private static extern IntPtr gdk_display_get_default();
    [DllImport(Gdk)] private static extern IntPtr gdk_x11_window_lookup_for_display(IntPtr display, IntPtr xid);
    [DllImport(Gdk)] private static extern void gdk_window_get_user_data(IntPtr window, out IntPtr data);
    [DllImport(Gtk)] private static extern IntPtr gtk_container_get_children(IntPtr container);
    [DllImport(Gtk)] private static extern IntPtr gtk_bin_get_child(IntPtr bin);
    [DllImport(GObj)] private static extern IntPtr g_type_name(IntPtr type);
    [DllImport(GObj)] private static extern bool g_type_check_instance_is_a(IntPtr instance, IntPtr type);
    [DllImport(GObj)] private static extern IntPtr g_type_from_name(string name);
    [DllImport(Glib)] private static extern uint g_idle_add(IntPtr function, IntPtr data);
    [DllImport(Glib)] private static extern uint g_list_length(IntPtr list);
    [DllImport(Glib)] private static extern IntPtr g_list_nth_data(IntPtr list, uint n);
    [DllImport(Glib)] private static extern void g_list_free(IntPtr list);
    [DllImport(Web)] private static extern IntPtr webkit_web_view_get_website_data_manager(IntPtr view);
    [DllImport(Web)] private static extern IntPtr webkit_website_data_manager_get_cookie_manager(IntPtr manager);
    [DllImport(Web)] private static extern void webkit_cookie_manager_set_persistent_storage(IntPtr manager, string file, int storage);
    [DllImport(Web)] private static extern void webkit_website_data_manager_clear(IntPtr manager, uint types, long timespan, IntPtr cancellable, IntPtr callback, IntPtr userData);
    [DllImport(Web)] private static extern bool webkit_website_data_manager_clear_finish(IntPtr manager, IntPtr result, out IntPtr error);
    [DllImport(Web)] private static extern bool webkit_web_view_can_go_back(IntPtr view);
    [DllImport(Web)] private static extern bool webkit_web_view_can_go_forward(IntPtr view);
    [DllImport(Web)] private static extern IntPtr webkit_web_view_get_uri(IntPtr view);
    [DllImport(Web)] private static extern void webkit_web_view_load_uri(IntPtr view, string uri);
    [DllImport(Web)] private static extern void webkit_web_view_go_back(IntPtr view);
    [DllImport(Web)] private static extern void webkit_web_view_go_forward(IntPtr view);
    [DllImport(Web)] private static extern void webkit_web_view_reload(IntPtr view);
    [DllImport(Web)] private static extern void webkit_web_view_stop_loading(IntPtr view);

    private const uint WebKitWebsiteDataCookies = 1u << 8;   // WEBKIT_WEBSITE_DATA_COOKIES in WebKitWebsiteData.h

    private delegate int GSourceFunc(IntPtr data);
    private delegate void GAsyncReadyCallback(IntPtr source, IntPtr result, IntPtr userData);
    private static readonly List<Delegate> _pinned = new();   // keeps native callbacks alive until they fire
    public static Action<string> Log = _ => { };

    /// <summary>Asks the GTK thread to switch on persistent cookies for the view hosted in X11 window <paramref name="xid"/>.</summary>
    public static Task<bool> EnableAsync(long xid, string file)
    {
        if (!OperatingSystem.IsLinux()) return Task.FromResult(false);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            GSourceFunc? fn = null;
            fn = _ =>
            {
                lock (_pinned) _pinned.Remove(fn!);
                try { done.TrySetResult(Enable(xid, file)); }
                catch (Exception ex) { Log("native error: " + ex.Message); done.TrySetResult(false); }
                return 0;   // G_SOURCE_REMOVE: run once
            };
            lock (_pinned) _pinned.Add(fn);
            if (g_idle_add(Marshal.GetFunctionPointerForDelegate(fn), IntPtr.Zero) == 0)
            {
                lock (_pinned) _pinned.Remove(fn);
                return Task.FromResult(false);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Log("GTK/WebKit libraries not found: " + ex.Message); return Task.FromResult(false); }
        return done.Task;
    }

    /// <summary>Clears all cookies (both in-memory and SQLite persistent storage) via WebKitWebsiteDataManager on the GTK thread.</summary>
    public static Task<bool> ClearAsync(long xid)
    {
        if (!OperatingSystem.IsLinux() || xid == 0) return Task.FromResult(false);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            GSourceFunc? fn = null;
            fn = _ =>
            {
                lock (_pinned) _pinned.Remove(fn!);
                try
                {
                    var manager = FindDataManager(xid);
                    if (manager == IntPtr.Zero) { done.TrySetResult(false); return 0; }
                    GAsyncReadyCallback? cb = null;
                    cb = (src, res, _) =>
                    {
                        lock (_pinned) _pinned.Remove(cb!);
                        try { done.TrySetResult(webkit_website_data_manager_clear_finish(src, res, out _)); }
                        catch (Exception ex) { Log("clear finish error: " + ex.Message); done.TrySetResult(false); }
                    };
                    lock (_pinned) _pinned.Add(cb);
                    webkit_website_data_manager_clear(manager, WebKitWebsiteDataCookies, 0, IntPtr.Zero, Marshal.GetFunctionPointerForDelegate(cb), IntPtr.Zero);
                }
                catch (Exception ex) { Log("clear error: " + ex.Message); done.TrySetResult(false); }
                return 0;
            };
            lock (_pinned) _pinned.Add(fn);
            if (g_idle_add(Marshal.GetFunctionPointerForDelegate(fn), IntPtr.Zero) == 0)
            {
                lock (_pinned) _pinned.Remove(fn);
                return Task.FromResult(false);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Log("GTK/WebKit libraries not found: " + ex.Message); return Task.FromResult(false); }
        return done.Task;
    }

    private static IntPtr FindWebViewByXid(long xid)
    {
        var display = gdk_display_get_default();
        var window = display == IntPtr.Zero ? IntPtr.Zero : gdk_x11_window_lookup_for_display(display, (IntPtr)xid);
        if (window == IntPtr.Zero) return IntPtr.Zero;
        gdk_window_get_user_data(window, out var widget);
        return widget == IntPtr.Zero ? IntPtr.Zero : FindWebView(widget, 0);
    }

    private static bool PostOnGtk(Action action)
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            GSourceFunc? fn = null;
            fn = _ =>
            {
                lock (_pinned) _pinned.Remove(fn!);
                try { action(); }
                catch (Exception ex) { Log("gtk action error: " + ex.Message); }
                return 0;
            };
            lock (_pinned) _pinned.Add(fn);
            if (g_idle_add(Marshal.GetFunctionPointerForDelegate(fn), IntPtr.Zero) == 0)
            {
                lock (_pinned) _pinned.Remove(fn);
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>Asynchronously queries can-go-back, can-go-forward and current URI on GTK3THREAD without blocking the Avalonia UI thread.</summary>
    public static Task<(bool CanGoBack, bool CanGoForward, string? Uri)> QueryNavStateAsync(long xid)
    {
        if (!OperatingSystem.IsLinux() || xid == 0)
            return Task.FromResult<(bool, bool, string?)>((false, false, null));
        var done = new TaskCompletionSource<(bool, bool, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!PostOnGtk(() =>
        {
            try
            {
                var view = FindWebViewByXid(xid);
                if (view == IntPtr.Zero) { done.TrySetResult((false, false, null)); return; }
                bool back = webkit_web_view_can_go_back(view);
                bool fwd = webkit_web_view_can_go_forward(view);
                var uriPtr = webkit_web_view_get_uri(view);
                string? uri = uriPtr == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(uriPtr);
                done.TrySetResult((back, fwd, uri));
            }
            catch { done.TrySetResult((false, false, null)); }
        }))
        {
            done.TrySetResult((false, false, null));
        }
        return done.Task;
    }

    public static bool PostLoadUri(long xid, string uri) =>
        xid != 0 && PostOnGtk(() => { var v = FindWebViewByXid(xid); if (v != IntPtr.Zero) webkit_web_view_load_uri(v, uri); });

    public static bool PostGoBack(long xid) =>
        xid != 0 && PostOnGtk(() => { var v = FindWebViewByXid(xid); if (v != IntPtr.Zero && webkit_web_view_can_go_back(v)) webkit_web_view_go_back(v); });

    public static bool PostGoForward(long xid) =>
        xid != 0 && PostOnGtk(() => { var v = FindWebViewByXid(xid); if (v != IntPtr.Zero && webkit_web_view_can_go_forward(v)) webkit_web_view_go_forward(v); });

    public static bool PostReload(long xid) =>
        xid != 0 && PostOnGtk(() => { var v = FindWebViewByXid(xid); if (v != IntPtr.Zero) webkit_web_view_reload(v); });

    public static bool PostStop(long xid) =>
        xid != 0 && PostOnGtk(() => { var v = FindWebViewByXid(xid); if (v != IntPtr.Zero) webkit_web_view_stop_loading(v); });

    private static IntPtr FindDataManager(long xid)
    {
        var display = gdk_display_get_default();
        var window = display == IntPtr.Zero ? IntPtr.Zero : gdk_x11_window_lookup_for_display(display, (IntPtr)xid);
        Log($"display=0x{display:x} gdkwindow=0x{window:x}");
        if (window == IntPtr.Zero) return IntPtr.Zero;
        gdk_window_get_user_data(window, out var widget);
        Log($"widget=0x{widget:x} type={TypeName(widget)}");
        var view = widget == IntPtr.Zero ? IntPtr.Zero : FindWebView(widget, 0);
        Log($"webview=0x{view:x}");
        return view == IntPtr.Zero ? IntPtr.Zero : webkit_web_view_get_website_data_manager(view);
    }

    private static bool Enable(long xid, string file)
    {
        var manager = FindDataManager(xid);
        var cookies = manager == IntPtr.Zero ? IntPtr.Zero : webkit_website_data_manager_get_cookie_manager(manager);
        Log($"datamanager=0x{manager:x} cookiemanager=0x{cookies:x}");
        if (cookies == IntPtr.Zero) return false;
        webkit_cookie_manager_set_persistent_storage(cookies, file, 1);   // 1 = WEBKIT_COOKIE_PERSISTENT_STORAGE_SQLITE
        return true;
    }

    private static string TypeName(IntPtr instance)
    {
        if (instance == IntPtr.Zero) return "null";
        var klass = Marshal.ReadIntPtr(instance);                    // GTypeInstance.g_class
        return Marshal.PtrToStringUTF8(g_type_name(Marshal.ReadIntPtr(klass))) ?? "?";   // GTypeClass.g_type
    }

    private static IntPtr FindWebView(IntPtr widget, int depth)
    {
        if (depth > 8) return IntPtr.Zero;
        var webViewType = g_type_from_name("WebKitWebView");
        if (webViewType != IntPtr.Zero && g_type_check_instance_is_a(widget, webViewType)) return widget;
        var children = gtk_container_get_children(widget);   // only containers answer; others return null with a GTK warning
        if (children == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            for (uint i = 0, n = g_list_length(children); i < n; i++)
            {
                var found = FindWebView(g_list_nth_data(children, i), depth + 1);
                if (found != IntPtr.Zero) return found;
            }
        }
        finally { g_list_free(children); }
        return IntPtr.Zero;
    }
}
