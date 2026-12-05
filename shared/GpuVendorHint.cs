using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Voltrix.Shared;

/// <summary>
/// Loads only Mesa's EGL driver in Voltrix apps on hybrid laptops. Without this, glvnd loads the NVIDIA
/// and Mesa drivers into every app (~36 MB each) and wakes the discrete GPU for UI that runs fine on the iGPU.
/// </summary>
internal static class GpuVendorHint
{
    private const string MesaVendor = "/usr/share/glvnd/egl_vendor.d/50_mesa.json";

    [ModuleInitializer]
    internal static void Apply()
    {
        try
        {
            if (!OperatingSystem.IsLinux()
                || Environment.GetEnvironmentVariable("__EGL_VENDOR_LIBRARY_FILENAMES") != null
                || Environment.GetEnvironmentVariable("__NV_PRIME_RENDER_OFFLOAD") == "1"
                || !File.Exists(MesaVendor)
                || !HasMesaGpu())
                return;
            // .NET's SetEnvironmentVariable does not reach native getenv() on Linux; glvnd reads the native one.
            setenv("__EGL_VENDOR_LIBRARY_FILENAMES", MesaVendor, 1);
        }
        catch
        {
            // A missing /sys entry must never stop an app from starting.
        }
    }

    [DllImport("libc", SetLastError = false)]
    private static extern int setenv(string name, string value, int overwrite);

    // Intel (0x8086) or AMD (0x1002) render node; without one Mesa would fall back to software rendering.
    private static bool HasMesaGpu()
    {
        foreach (var node in Directory.EnumerateDirectories("/sys/class/drm", "renderD*"))
        {
            var vendorFile = Path.Combine(node, "device", "vendor");
            if (!File.Exists(vendorFile)) continue;
            var vendor = File.ReadAllText(vendorFile).Trim();
            if (vendor is "0x8086" or "0x1002") return true;
        }
        return false;
    }
}
