using System.Diagnostics;

namespace Voltrix.Filewave;

/// <summary>Android packages run in RAVEN; "Open with VoltArx" still browses one as an archive.</summary>
internal static class RavenApps
{
    private const string Runner = "/usr/local/bin/vlt.raven";

    public static bool CanRun(string path) =>
        path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) && File.Exists(Runner);

    public static void Run(string path)
    {
        var start = new ProcessStartInfo(Runner) { UseShellExecute = false };
        start.ArgumentList.Add("run");
        start.ArgumentList.Add(path);
        Process.Start(start)?.Dispose();
    }
}
