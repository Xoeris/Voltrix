using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Aurevia.Services;

/// <summary>
/// Captures a region of the browser window, page included. A page is a native child window that Avalonia cannot render to a
/// bitmap, so the pixels come from the OS: XGetImage on Linux (X11/Xwayland), GDI BitBlt on Windows, `screencapture` on macOS.
/// </summary>
public static class Snapshot
{
    /// <param name="windowHandle">The top-level window (X11 window id / HWND).</param>
    /// <param name="client">Region in window client pixels (Linux), already scaled.</param>
    /// <param name="screen">Same region in screen pixels (Windows) or points (macOS).</param>
    public static async Task<WriteableBitmap?> CaptureAsync(IntPtr windowHandle, PixelRect client, PixelRect screen)
    {
        if (client.Width <= 0 || client.Height <= 0) return null;
        if (OperatingSystem.IsLinux()) return await Task.Run(() => CaptureX11(windowHandle, client));
        if (OperatingSystem.IsWindows()) return await Task.Run(() => CaptureGdi(screen));
        if (OperatingSystem.IsMacOS()) return await CaptureMacAsync(screen);
        return null;
    }

    private static WriteableBitmap FromBgra(byte[] bgra, int w, int h, int stride)
    {
        var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var fb = bmp.Lock();
        for (int y = 0; y < h; y++)
        {
            Marshal.Copy(bgra, y * stride, fb.Address + y * fb.RowBytes, w * 4);
            for (int x = 0; x < w; x++) Marshal.WriteByte(fb.Address + y * fb.RowBytes + x * 4 + 3, 255);   // X11/GDI leave alpha undefined
        }
        return bmp;
    }

    /// <summary>Copies a sub-rectangle of a snapshot into a new bitmap (selection crop).</summary>
    public static WriteableBitmap Crop(WriteableBitmap src, PixelRect r)
    {
        var dst = new WriteableBitmap(r.Size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var s = src.Lock();
        using var d = dst.Lock();
        var row = new byte[r.Width * 4];
        for (int y = 0; y < r.Height; y++)
        {
            Marshal.Copy(s.Address + (r.Y + y) * s.RowBytes + r.X * 4, row, 0, row.Length);
            Marshal.Copy(row, 0, d.Address + y * d.RowBytes, row.Length);
        }
        return dst;
    }

    // ---------------------------------------------------------------- Linux (X11 / Xwayland)

    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr d);
    [DllImport("libX11.so.6")] private static extern IntPtr XGetImage(IntPtr d, IntPtr w, int x, int y, uint width, uint height, ulong planes, int format);
    [DllImport("libX11.so.6")] private static extern int XDestroyImage(IntPtr img);
    [DllImport("libX11.so.6")] private static extern ulong XGetPixel(IntPtr img, int x, int y);

    private static WriteableBitmap? CaptureX11(IntPtr window, PixelRect r)
    {
        IntPtr dpy = XOpenDisplay(IntPtr.Zero);
        if (dpy == IntPtr.Zero) return null;
        try
        {
            IntPtr img = XGetImage(dpy, window, r.X, r.Y, (uint)r.Width, (uint)r.Height, ulong.MaxValue, 2 /* ZPixmap */);
            if (img == IntPtr.Zero) return null;
            try
            {
                // XImage (64-bit): int width,height,xoffset,format; char* data @16; int byte_order @24 ... bytes_per_line @44, bits_per_pixel @48
                IntPtr data = Marshal.ReadIntPtr(img, 16);
                int byteOrder = Marshal.ReadInt32(img, 24), stride = Marshal.ReadInt32(img, 44), bpp = Marshal.ReadInt32(img, 48);
                var bytes = new byte[r.Width * 4 * r.Height];
                if (bpp == 32 && byteOrder == 0 /* LSBFirst = BGRA in memory */)
                {
                    for (int y = 0; y < r.Height; y++) Marshal.Copy(data + y * stride, bytes, y * r.Width * 4, r.Width * 4);
                }
                else
                {
                    // shortcut: unusual visuals fall back to per-pixel reads assuming 8-bit RGB masks; slow but rare
                    for (int y = 0; y < r.Height; y++)
                        for (int x = 0; x < r.Width; x++)
                        {
                            ulong p = XGetPixel(img, x, y);
                            int i = (y * r.Width + x) * 4;
                            bytes[i] = (byte)p; bytes[i + 1] = (byte)(p >> 8); bytes[i + 2] = (byte)(p >> 16);
                        }
                }
                return FromBgra(bytes, r.Width, r.Height, r.Width * 4);
            }
            finally { XDestroyImage(img); }
        }
        finally { XCloseDisplay(dpy); }
    }

    // ---------------------------------------------------------------- Windows (GDI)

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    private static WriteableBitmap? CaptureGdi(PixelRect r)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, r.Width, r.Height);
        try
        {
            IntPtr old = SelectObject(mem, bmp);
            BitBlt(mem, 0, 0, r.Width, r.Height, screen, r.X, r.Y, 0x00CC0020 | 0x40000000 /* SRCCOPY | CAPTUREBLT */);
            SelectObject(mem, old);
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = r.Width, biHeight = -r.Height /* top-down */, biPlanes = 1, biBitCount = 32 };
            var bytes = new byte[r.Width * r.Height * 4];
            if (GetDIBits(mem, bmp, 0, (uint)r.Height, bytes, ref bi, 0) == 0) return null;
            return FromBgra(bytes, r.Width, r.Height, r.Width * 4);
        }
        finally { DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
    }

    // ---------------------------------------------------------------- macOS

    private static async Task<WriteableBitmap?> CaptureMacAsync(PixelRect r)
    {
        string file = Path.Combine(Path.GetTempPath(), $"aurevia-snap-{Guid.NewGuid():N}.png");
        try
        {
            using var p = Process.Start(new ProcessStartInfo("screencapture", $"-x -R{r.X},{r.Y},{r.Width},{r.Height} \"{file}\"") { UseShellExecute = false });
            if (p == null) return null;
            await p.WaitForExitAsync();
            if (!File.Exists(file)) return null;   // the user has not granted Screen Recording permission
            using var bmp = new Bitmap(file);
            var wb = new WriteableBitmap(bmp.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using (var fb = wb.Lock()) bmp.CopyPixels(new PixelRect(bmp.PixelSize), fb.Address, fb.RowBytes * bmp.PixelSize.Height, fb.RowBytes);
            return wb;
        }
        finally { try { File.Delete(file); } catch { } }
    }
}
