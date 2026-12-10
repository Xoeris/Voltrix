using Aurevia.Controls;

namespace Aurevia.Services;

/// <summary>Cookies are saved by WebKit itself in a SQLite file (switched on in <see cref="WebKitNative.AttachAsync"/>).</summary>
internal static class CookieKeeper
{
    public static string FilePath => Path.Combine(Store.Dir, "web", "cookies.sqlite");

    public static void Track(AureviaWebView web) { }

    public static void WhenReady(AureviaWebView web, bool incognito, Action navigate) => navigate();

    public static async Task<bool> ClearAsync(IEnumerable<AureviaWebView> views)
    {
        var view = views.Select(v => v.NativeView).FirstOrDefault(v => v != IntPtr.Zero);
        if (view == IntPtr.Zero) return false;
        await WebKitNative.ClearCookiesAsync(view);
        return true;
    }
}
