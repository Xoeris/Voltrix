using Aurevia.Controls;
using Xilium.CefGlue;

namespace Aurevia.Services;

/// <summary>
/// Manages persistent Chromium/CEF cookies stored in ~/.config/Aurevia/cef-profile/Default.
/// </summary>
internal static class CookieKeeper
{
    public static string FilePath => Path.Combine(Store.Dir, "cef-profile", "Default", "Network", "Cookies");

    public static void Track(AureviaWebView web) { }

    public static void WhenReady(AureviaWebView web, bool incognito, Action navigate) => navigate();

    public static Task<bool> ClearAsync(IEnumerable<AureviaWebView> views)
    {
        try
        {
            var mgr = CefCookieManager.GetGlobal(null);
            mgr?.DeleteCookies("", "", null);
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }
}
