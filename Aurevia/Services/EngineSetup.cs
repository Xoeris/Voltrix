using System.Runtime.InteropServices;

namespace Aurevia.Services;

/// <summary>Environment WebKitGTK reads when it starts.</summary>
public static class EngineSetup
{
    // Environment.SetEnvironmentVariable does not reach native getenv on Linux.
    [DllImport("libc")] private static extern int setenv(string name, string value, int overwrite);

    public static void Initialize()
    {
        if (!OperatingSystem.IsLinux()) return;
        setenv("GDK_BACKEND", "x11", 1);   // the page is embedded as an X11 child window
        if (SystemPrefersDark()) setenv("GTK_THEME", "Adwaita:dark", 0);
    }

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
