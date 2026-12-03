using Xilium.CefGlue;
using Xilium.CefGlue.Common;

namespace Aurevia.Services;

/// <summary>Initializes the bundled Chromium Embedded Framework (CEF 156) runtime once at process startup.</summary>
public static class CefBootstrap
{
    private static bool _initialized;

    public static bool IsReady => _initialized && CefRuntimeLoader.IsLoaded;
    public static bool IsDarkTheme { get; private set; } = true;

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        var rootCache = Path.Combine(Store.Dir, "cef-profile");
        var defaultCache = Path.Combine(rootCache, "Default");
        Directory.CreateDirectory(defaultCache);

        var baseDir = AppContext.BaseDirectory;
        var resourcesDir = Directory.Exists(Path.Combine(baseDir, "Resources"))
            ? Path.Combine(baseDir, "Resources")
            : baseDir;
        var localesDir = Path.Combine(resourcesDir, "locales");

        var settings = new CefSettings
        {
            RootCachePath = rootCache,
            CachePath = defaultCache,
            ResourcesDirPath = resourcesDir,
            LocalesDirPath = Directory.Exists(localesDir) ? localesDir : Path.Combine(baseDir, "locales"),
            // Must be true on Linux too so AvaloniaCefBrowser runs in true OSR/Alloy mode instead of falling
            // back to a native X11 Chrome-style browser (which breaks Alloy/OSR OnBeforePopup popups with a
            // PopPendingPopup SIGSEGV and spawns Chromium's own window for Google Sign-In).
            WindowlessRenderingEnabled = true,
            NoSandbox = true,
            LogSeverity = CefLogSeverity.Warning,
            LogFile = Path.Combine(Store.Dir, "cef.log"),
        };

        var flags = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("enable-media-stream", "1"),
            new KeyValuePair<string, string>("autoplay-policy", "no-user-gesture-required"),
            new KeyValuePair<string, string>("enable-smooth-scrolling", "1"),
            new KeyValuePair<string, string>("disable-blink-features", "AutomationControlled"),
        };
        if (OperatingSystem.IsLinux()) flags.AddRange(GpuFlags);
        // Follow the system theme for prefers-color-scheme (in Blink: 0 = kDark, 1 = kLight).
        // Do not pass --force-dark-mode: Chromium's forced auto-inversion breaks SVGs and native dark themes.
        IsDarkTheme = SystemPrefersDark();
        if (IsDarkTheme)
        {
            if (OperatingSystem.IsLinux() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GTK_THEME")))
                Environment.SetEnvironmentVariable("GTK_THEME", "Adwaita:dark");
            flags.Add(new KeyValuePair<string, string>("blink-settings", "preferredColorScheme=0"));
        }
        else
        {
            flags.Add(new KeyValuePair<string, string>("blink-settings", "preferredColorScheme=1"));
        }

        CefRuntimeLoader.Initialize(settings, flags.ToArray(), Array.Empty<Xilium.CefGlue.Common.Shared.CustomScheme>());
    }

    // CEF OSR on Linux renders via software/shared OnPaint bitmaps; forcing ANGLE gl-egl + zero-copy
    // fails EGL config selection on NVIDIA/XWayland ("No suitable EGL configs found") and causes blank
    // pages on cross-origin/Login redirects. Keep GPU compositing disabled for reliable OSR frames,
    // and enable SwiftShader WebGL so WebGL 1.0 / 2.0 contexts initialize cleanly.
    private static readonly KeyValuePair<string, string>[] GpuFlags =
    [
        new("ozone-platform", "x11"),
        new("disable-gpu-compositing", ""),
        new("ignore-gpu-blocklist", ""),
        new("enable-webgl", ""),
        new("enable-unsafe-swiftshader", ""),
        new("use-gl", "angle"),
        new("use-angle", "swiftshader-webgl"),
        new("enable-smooth-scrolling", ""),
    ];

    /// <summary>The desktop's colour-scheme preference from the settings portal (1 = prefer dark, 2 = prefer light), falling back to GTK settings.</summary>
    private static bool SystemPrefersDark()
    {
        if (!OperatingSystem.IsLinux()) return true;
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("gdbus") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "call", "--session", "--timeout", "2", "-d", "org.freedesktop.portal.Desktop", "-o", "/org/freedesktop/portal/desktop",
                         "-m", "org.freedesktop.portal.Settings.ReadOne", "org.freedesktop.appearance", "color-scheme" })
                start.ArgumentList.Add(a);
            using var process = System.Diagnostics.Process.Start(start);
            if (process is not null && process.WaitForExit(2500))
            {
                var output = process.StandardOutput.ReadToEnd();
                if (output.Contains("uint32 1", StringComparison.Ordinal)) return true;
                if (output.Contains("uint32 2", StringComparison.Ordinal)) return false;
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
        try
        {
            var gtkIni = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "gtk-3.0", "settings.ini");
            if (File.Exists(gtkIni))
            {
                var text = File.ReadAllText(gtkIni);
                if (text.Contains("gtk-application-prefer-dark-theme=true", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("gtk-application-prefer-dark-theme=1", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (text.Contains("gtk-application-prefer-dark-theme=false", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("gtk-application-prefer-dark-theme=0", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        catch (IOException) { }
        return true;
    }
}
