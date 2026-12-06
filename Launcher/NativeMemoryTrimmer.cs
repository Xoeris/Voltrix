using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace VoltDsk;

/// <summary>
/// Hands glibc's freed-but-kept heap pages back to the system. The shell is long-running and
/// many-threaded, so its malloc arenas otherwise only grow (measured: [heap] 36 MB at start, 95 MB after 30 min).
/// </summary>
internal static class NativeMemoryTrimmer
{
    private static Timer? _timer;

    [DllImport("libc", EntryPoint = "malloc_trim")]
    private static extern int MallocTrim(nuint pad);

    public static void Start()
    {
        if (!OperatingSystem.IsLinux() || _timer is not null) return;
        _timer = new Timer(_ =>
        {
            try { MallocTrim(0); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { _timer?.Dispose(); }
        }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60));
    }
}
