using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Aurevia.Controls;

namespace Aurevia.Services;

/// <summary>
/// The parts of WebKitGTK that Avalonia's NativeWebView does not expose: title and address changes, saved cookies, popups, downloads,
/// ad blocking, printing and the inspector. Everything here runs on the GTK thread; use <see cref="Post"/> to get there.
/// </summary>
internal static class WebKitNative
{
    private const string Gtk = "libgtk-3.so.0", GObj = "libgobject-2.0.so.0", Glib = "libglib-2.0.so.0", Web = "libwebkit2gtk-4.1.so.0";

    [DllImport(Glib)] private static extern uint g_idle_add(SourceFunc function, IntPtr data);
    [DllImport(Glib)] private static extern IntPtr g_bytes_new(byte[] data, nint size);
    [DllImport(GObj)] private static extern nuint g_signal_connect_data(IntPtr instance, string signal, IntPtr handler, IntPtr data, IntPtr destroy, int flags);
    [DllImport(GObj)] private static extern IntPtr g_object_ref(IntPtr obj);
    [DllImport(GObj)] private static extern uint g_signal_lookup(string name, nint type);
    [DllImport(GObj)] private static extern nuint g_signal_add_emission_hook(uint signal, uint detail, EmissionHook hook, IntPtr data, IntPtr destroy);
    [DllImport(GObj)] private static extern int g_value_get_enum(IntPtr value);
    [DllImport(GObj)] private static extern IntPtr g_value_get_object(IntPtr value);
    [DllImport(Web)] private static extern nint webkit_web_view_get_type();
    [DllImport(Web)] private static extern IntPtr webkit_response_policy_decision_get_response(IntPtr decision);
    [DllImport(Web)] private static extern IntPtr webkit_uri_response_get_http_headers(IntPtr response);
    [DllImport("libsoup-3.0.so.0")] private static extern IntPtr soup_message_headers_get_one(IntPtr headers, string name);

    [DllImport(Gtk)] private static extern IntPtr gtk_window_new(int type);
    [DllImport(Gtk)] private static extern void gtk_window_set_default_size(IntPtr window, int width, int height);
    [DllImport(Gtk)] private static extern void gtk_window_set_title(IntPtr window, string title);
    [DllImport(Gtk)] private static extern void gtk_container_add(IntPtr container, IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_show_all(IntPtr widget);
    [DllImport(Gtk)] private static extern IntPtr gtk_widget_get_toplevel(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_destroy(IntPtr widget);

    [DllImport(Web)] private static extern IntPtr webkit_web_view_get_title(IntPtr view);
    [DllImport(Web)] private static extern IntPtr webkit_web_view_get_uri(IntPtr view);
    [DllImport(Web)] private static extern bool webkit_web_view_can_go_back(IntPtr view);
    [DllImport(Web)] private static extern bool webkit_web_view_can_go_forward(IntPtr view);
    [DllImport(Web)] private static extern IntPtr webkit_web_view_get_context(IntPtr view);
    [DllImport(Web)] private static extern IntPtr webkit_web_view_get_settings(IntPtr view);
    [DllImport(Web)] private static extern IntPtr webkit_web_view_new_with_related_view(IntPtr view);
    [DllImport(Web)] private static extern IntPtr webkit_web_view_get_website_data_manager(IntPtr view);
    [DllImport(Web)] private static extern IntPtr webkit_web_view_get_user_content_manager(IntPtr view);
    [DllImport(Web)] private static extern IntPtr webkit_web_view_get_inspector(IntPtr view);
    [DllImport(Web)] private static extern void webkit_web_inspector_show(IntPtr inspector);
    [DllImport(Web)] private static extern void webkit_settings_set_media_playback_requires_user_gesture(IntPtr settings, bool value);
    [DllImport(Web)] private static extern void webkit_settings_set_enable_developer_extras(IntPtr settings, bool value);
    [DllImport(Web)] private static extern IntPtr webkit_website_data_manager_get_cookie_manager(IntPtr manager);
    [DllImport(Web)] private static extern void webkit_website_data_manager_clear(IntPtr manager, uint types, long timespan, IntPtr cancellable, IntPtr callback, IntPtr data);
    [DllImport(Web)] private static extern void webkit_cookie_manager_set_persistent_storage(IntPtr manager, string file, int storage);
    [DllImport(Web)] private static extern IntPtr webkit_navigation_action_get_request(IntPtr action);
    [DllImport(Web)] private static extern int webkit_navigation_action_get_navigation_type(IntPtr action);
    [DllImport(Web)] private static extern IntPtr webkit_uri_request_get_uri(IntPtr request);
    [DllImport(Web)] private static extern bool webkit_response_policy_decision_is_mime_type_supported(IntPtr decision);
    [DllImport(Web)] private static extern void webkit_policy_decision_download(IntPtr decision);
    [DllImport(Web)] private static extern IntPtr webkit_download_get_request(IntPtr download);
    [DllImport(Web)] private static extern IntPtr webkit_download_get_response(IntPtr download);
    [DllImport(Web)] private static extern ulong webkit_uri_response_get_content_length(IntPtr response);
    [DllImport(Web)] private static extern ulong webkit_download_get_received_data_length(IntPtr download);
    [DllImport(Web)] private static extern void webkit_download_set_destination(IntPtr download, string uri);
    [DllImport(Web)] private static extern void webkit_download_cancel(IntPtr download);
    [DllImport(Web)] private static extern IntPtr webkit_user_content_filter_store_new(string path);
    [DllImport(Web)] private static extern void webkit_user_content_filter_store_save(IntPtr store, string id, IntPtr bytes, IntPtr cancellable, AsyncReady callback, IntPtr data);
    [DllImport(Web)] private static extern IntPtr webkit_user_content_filter_store_save_finish(IntPtr store, IntPtr result, out IntPtr error);
    [DllImport(Web)] private static extern void webkit_user_content_manager_add_filter(IntPtr manager, IntPtr filter);
    [DllImport(Web)] private static extern IntPtr webkit_print_operation_new(IntPtr view);
    [DllImport(Web)] private static extern int webkit_print_operation_run_dialog(IntPtr operation, IntPtr parent);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SourceFunc(IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void AsyncReady(IntPtr source, IntPtr result, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Notify(IntPtr obj, IntPtr spec, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Create(IntPtr view, IntPtr action, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ViewEvent(IntPtr view, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EmissionHook(IntPtr hint, uint count, IntPtr values, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DownloadStarted(IntPtr context, IntPtr download, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DecideDestination(IntPtr download, IntPtr suggested, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ReceivedData(IntPtr download, ulong length, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Failed(IntPtr download, IntPtr error, IntPtr data);

    private static readonly ConcurrentDictionary<IntPtr, AureviaWebView> Views = new();
    private static readonly ConcurrentDictionary<IntPtr, bool> Contexts = new();
    private static readonly ConcurrentDictionary<IntPtr, uint> DownloadIds = new();
    private static readonly HashSet<SourceFunc> Queued = new();   // keeps posted callbacks alive until they run
    private static uint _nextDownloadId;
    private static IntPtr _adFilter;
    private static bool _adFilterRequested;
    private static bool _policyHooked;
    private static readonly List<IntPtr> AwaitingFilter = new();

    // Signal handlers live as long as the process, so native code can always call them.
    private static readonly Notify OnTitle = (view, _, _) => Safe(() =>
    {
        if (Views.TryGetValue(view, out var owner)) owner.OnNativeTitle(Utf8(webkit_web_view_get_title(view)));
    });
    private static readonly Notify OnUri = (view, _, _) => Safe(() =>
    {
        if (Views.TryGetValue(view, out var owner))
            owner.OnNativeAddress(Utf8(webkit_web_view_get_uri(view)), webkit_web_view_can_go_back(view), webkit_web_view_can_go_forward(view));
    });
    private static readonly Create OnCreate = (view, action, _) =>
    {
        try
        {
            var url = Utf8(webkit_uri_request_get_uri(webkit_navigation_action_get_request(action)));
            // A clicked link (target=_blank) becomes a tab.
            if (webkit_navigation_action_get_navigation_type(action) == 0)
            {
                if (Views.TryGetValue(view, out var owner)) owner.OnNativeNewTab(url);
                return IntPtr.Zero;
            }
            // window.open() from a script (sign-in popups) needs a real linked window, so window.opener and window.close() work.
            var popup = webkit_web_view_new_with_related_view(view);
            var window = gtk_window_new(0);
            gtk_window_set_default_size(window, 540, 720);
            gtk_window_set_title(window, "Aurevia");
            gtk_container_add(window, popup);
            Connect(popup, "ready-to-show", OnReadyToShow!);
            Connect(popup, "close", OnClose!);
            return popup;
        }
        catch (Exception e) { Console.Error.WriteLine("popup: " + e.Message); return IntPtr.Zero; }
    };
    private static readonly ViewEvent OnReadyToShow = (view, _) => Safe(() => gtk_widget_show_all(gtk_widget_get_toplevel(view)));
    private static readonly ViewEvent OnClose = (view, _) => Safe(() => gtk_widget_destroy(gtk_widget_get_toplevel(view)));
    // Avalonia's own "decide-policy" handler accepts every response before a handler connected later could see it, so downloads
    // are picked out in an emission hook, which runs before any handler. The first decision made wins.
    private static readonly EmissionHook OnDecidePolicy = (_, _, values, _) =>
    {
        Safe(() =>
        {
            // values: GValue[3] = { view, decision, decision type }. A GValue is 24 bytes. Type 2 = response.
            if (g_value_get_enum(values + 48) != 2) return;
            var decision = g_value_get_object(values + 24);
            var headers = webkit_uri_response_get_http_headers(webkit_response_policy_decision_get_response(decision));
            var disposition = headers == IntPtr.Zero ? "" : Utf8(soup_message_headers_get_one(headers, "Content-Disposition"));
            if (disposition.TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase)
                || !webkit_response_policy_decision_is_mime_type_supported(decision))
                webkit_policy_decision_download(decision);
        });
        return 1;   // stay installed
    };
    private static readonly DownloadStarted OnDownload = (_, download, _) => Safe(() =>
    {
        g_object_ref(download);
        Connect(download, "decide-destination", OnDestination!);
        Connect(download, "received-data", OnData!);
        Connect(download, "failed", OnFailed!);
        Connect(download, "finished", OnFinished!);
    });
    private static readonly DecideDestination OnDestination = (download, suggested, _) =>
    {
        try
        {
            var url = Utf8(webkit_uri_request_get_uri(webkit_download_get_request(download)));
            var name = Downloads.Sanitize(Utf8(suggested)) ?? Downloads.NameFromUrl(url);
            var path = Downloads.Unique(Path.Combine(Downloads.Folder, name));
            var response = webkit_download_get_response(download);
            long total = response == IntPtr.Zero ? -1 : (long)webkit_uri_response_get_content_length(response);
            var id = Interlocked.Increment(ref _nextDownloadId);
            DownloadIds[download] = id;
            Downloads.TrackCefDownload(id, url, path, total);
            webkit_download_set_destination(download, new Uri(path).AbsoluteUri);
            return 1;
        }
        catch (Exception e) { Console.Error.WriteLine("download: " + e.Message); return 0; }
    };
    private static readonly ReceivedData OnData = (download, _, _) => Safe(() =>
    {
        if (!DownloadIds.TryGetValue(download, out var id)) return;
        if (Downloads.IsCefDownloadCancelled(id)) { webkit_download_cancel(download); return; }
        Downloads.UpdateCefDownload(id, null, (long)webkit_download_get_received_data_length(download), -1, 0, false, false, false, null);
    });
    private static readonly Failed OnFailed = (download, _, _) => Safe(() =>
    {
        if (DownloadIds.TryRemove(download, out var id))
            Downloads.UpdateCefDownload(id, null, (long)webkit_download_get_received_data_length(download), -1, 0, false, Downloads.IsCefDownloadCancelled(id), true, null);
    });
    private static readonly ViewEvent OnFinished = (download, _) => Safe(() =>
    {
        // "finished" also follows "failed", which has already removed the id.
        if (DownloadIds.TryRemove(download, out var id))
        {
            var length = (long)webkit_download_get_received_data_length(download);
            Downloads.UpdateCefDownload(id, null, length, length, 0, true, false, false, null);
        }
    });
    private static readonly AsyncReady OnFilterSaved = (store, result, _) => Safe(() =>
    {
        _adFilter = webkit_user_content_filter_store_save_finish(store, result, out var error);
        if (_adFilter == IntPtr.Zero) { Console.Error.WriteLine("ad filter did not compile"); return; }
        foreach (var manager in AwaitingFilter) webkit_user_content_manager_add_filter(manager, _adFilter);
        AwaitingFilter.Clear();
    });

    /// <summary>Runs <paramref name="action"/> on the GTK thread.</summary>
    public static Task Post(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SourceFunc? run = null;
        run = _ =>
        {
            lock (Queued) Queued.Remove(run!);
            Safe(action);
            done.TrySetResult();
            return 0;
        };
        lock (Queued) Queued.Add(run);
        g_idle_add(run, IntPtr.Zero);
        return done.Task;
    }

    public static Task AttachAsync(IntPtr view, AureviaWebView owner, bool incognito) => Post(() =>
    {
        Views[view] = owner;
        var settings = webkit_web_view_get_settings(view);
        webkit_settings_set_media_playback_requires_user_gesture(settings, false);
        webkit_settings_set_enable_developer_extras(settings, true);
        var context = webkit_web_view_get_context(view);
        if (Contexts.TryAdd(context, true)) Connect(context, "download-started", OnDownload);
        if (!incognito)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CookieKeeper.FilePath)!);
            var cookies = webkit_website_data_manager_get_cookie_manager(webkit_web_view_get_website_data_manager(view));
            webkit_cookie_manager_set_persistent_storage(cookies, CookieKeeper.FilePath, 1 /* SQLite */);
        }
        Connect(view, "notify::title", OnTitle);
        Connect(view, "notify::uri", OnUri);
        Connect(view, "create", OnCreate);
        if (!_policyHooked)
        {
            _policyHooked = true;
            g_signal_add_emission_hook(g_signal_lookup("decide-policy", webkit_web_view_get_type()), 0, OnDecidePolicy, IntPtr.Zero, IntPtr.Zero);
        }
        if (Store.Data.AdBlock) AddAdFilter(webkit_web_view_get_user_content_manager(view));
    });

    public static void Detach(IntPtr view) => Views.TryRemove(view, out _);

    public static Task ClearCookiesAsync(IntPtr view) => Post(() =>
        webkit_website_data_manager_clear(webkit_web_view_get_website_data_manager(view), 1u << 8 /* cookies */, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));

    public static void ShowInspector(IntPtr view) => _ = Post(() => webkit_web_inspector_show(webkit_web_view_get_inspector(view)));

    public static void Print(IntPtr view) => _ = Post(() => webkit_print_operation_run_dialog(webkit_print_operation_new(view), IntPtr.Zero));

    // shortcut: blocks the built-in ad domains only; compile the downloaded blocklist too if more blocking is wanted.
    private static void AddAdFilter(IntPtr manager)
    {
        if (_adFilter != IntPtr.Zero) { webkit_user_content_manager_add_filter(manager, _adFilter); return; }
        AwaitingFilter.Add(manager);
        if (_adFilterRequested) return;
        _adFilterRequested = true;
        var rules = AdBlock.Hosts.Select(host => new Dictionary<string, object>
        {
            ["trigger"] = new Dictionary<string, object>
            {
                ["url-filter"] = @"^https?://([^/]+\.)?" + host.Replace(".", @"\.") + "[:/]",
                ["load-type"] = new[] { "third-party" },
            },
            ["action"] = new Dictionary<string, string> { ["type"] = "block" },
        });
        var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rules));
        var store = webkit_user_content_filter_store_new(Path.Combine(Store.Dir, "filters"));
        webkit_user_content_filter_store_save(store, "ads", g_bytes_new(json, json.Length), IntPtr.Zero, OnFilterSaved, IntPtr.Zero);
    }

    private static void Connect(IntPtr instance, string signal, Delegate handler) =>
        g_signal_connect_data(instance, signal, Marshal.GetFunctionPointerForDelegate(handler), IntPtr.Zero, IntPtr.Zero, 0);

    private static string Utf8(IntPtr text) => text == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(text) ?? "";

    // An exception must never unwind into native code.
    private static void Safe(Action action)
    {
        try { action(); }
        catch (Exception e) { Console.Error.WriteLine("webkit: " + e); }
    }
}
