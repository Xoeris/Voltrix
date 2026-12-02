using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Voltrix.Terminal;

/// <summary>A child process attached to a pseudo-terminal (openpty + setsid -c, no managed fork).</summary>
internal sealed class PtySession : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WinSize { public ushort Rows, Cols, XPixel, YPixel; }

    [DllImport("libc", SetLastError = true)] private static extern int openpty(out int master, out int slave, IntPtr name, IntPtr termios, ref WinSize size);
    [DllImport("libc", SetLastError = true)] private static extern int ioctl(int fd, ulong request, ref WinSize size);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] private static extern int ioctlInt(int fd, ulong request, out int value);
    [DllImport("libc", SetLastError = true)] private static extern int fcntl(int fd, int command, int argument);
    [DllImport("libc", SetLastError = true)] private static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] private static extern nint read(int fd, byte[] buffer, nint count);
    [DllImport("libc", SetLastError = true)] private static extern nint write(int fd, byte[] buffer, nint count);

    private const ulong TIOCSWINSZ = 0x5414, TIOCGPGRP = 0x540F;
    private const int F_SETFD = 2, FD_CLOEXEC = 1;

    private readonly object _writeLock = new();
    private int _master = -1;
    private Process? _process;
    private bool _disposed;

    /// <summary>Whether an xcu shipped beside the app goes first on the shell's PATH. A host that carries its own copy turns this off.</summary>
    public static bool PreferBundledXcu { get; set; } = true;

    public event Action<byte[], int>? DataReceived;
    public event Action? Exited;

    public int ProcessId => _process?.Id ?? -1;

    /// <summary>True when the shell itself (not a program it started) owns the terminal, i.e. a plain prompt.</summary>
    public bool ShellIsForeground =>
        _process is null || _master < 0 || ioctlInt(_master, TIOCGPGRP, out var group) != 0 || group == _process.Id;

    /// <summary>Name of the foreground command running inside this terminal, or null when idle at the shell prompt.</summary>
    public string? ForegroundCommandName()
    {
        if (_disposed || _process is null || _master < 0) return null;
        if (ioctlInt(_master, TIOCGPGRP, out var group) != 0 || group <= 0 || group == _process.Id) return null;
        try
        {
            var comm = File.ReadAllText($"/proc/{group}/comm").Trim();
            return comm.Length > 0 ? comm : $"pid {group}";
        }
        catch { return $"pid {group}"; }
    }

    public static PtySession Start(string[] command, string workingDirectory, int cols, int rows)
    {
        var session = new PtySession();
        session.Open(command, workingDirectory, cols, rows);
        return session;
    }

    private void Open(string[] command, string workingDirectory, int cols, int rows)
    {
        var size = new WinSize { Rows = (ushort)rows, Cols = (ushort)cols };
        if (openpty(out var master, out var slave, IntPtr.Zero, IntPtr.Zero, ref size) != 0)
            throw new IOException("openpty failed: " + Marshal.GetLastPInvokeError());
        _master = master;
        fcntl(master, F_SETFD, FD_CLOEXEC); // other tabs' shells must not inherit this master

        try
        {
            var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add($"exec setsid -c \"$@\" <&{slave} >&{slave} 2>&{slave} {slave}<&-");
            start.ArgumentList.Add("sh");
            foreach (var word in command) start.ArgumentList.Add(word);
            if (Directory.Exists(workingDirectory)) start.WorkingDirectory = workingDirectory;
            start.Environment["TERM"] = "xterm-256color";
            start.Environment["COLORTERM"] = "truecolor";
            start.Environment["TERM_PROGRAM"] = "voltrix-terminal";
            start.Environment["XCU_TERMINAL"] = "1";
            var bundledDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            if (PreferBundledXcu && File.Exists(Path.Combine(bundledDir, "xcu")))
            {
                var currentPath = start.Environment.TryGetValue("PATH", out var existingPath) && !string.IsNullOrEmpty(existingPath)
                    ? existingPath
                    : Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
                if (!currentPath.Split(Path.PathSeparator).Contains(bundledDir, StringComparer.Ordinal))
                    start.Environment["PATH"] = bundledDir + Path.PathSeparator + currentPath;
            }
            start.Environment.Remove("LINES");
            start.Environment.Remove("COLUMNS");
            _process = Process.Start(start) ?? throw new IOException("Could not start the shell.");
        }
        finally { close(slave); }

        new Thread(ReadLoop) { IsBackground = true, Name = "pty-reader" }.Start();
    }

    private void ReadLoop()
    {
        var buffer = new byte[65536];
        while (!_disposed)
        {
            var count = read(_master, buffer, buffer.Length);
            if (count <= 0)
            {
                if (count < 0 && Marshal.GetLastPInvokeError() == 4) continue; // EINTR
                break;
            }
            DataReceived?.Invoke(buffer, (int)count);
        }
        if (!_disposed) Exited?.Invoke();
    }

    public void Write(byte[] data)
    {
        if (_disposed || _master < 0 || data.Length == 0) return;
        lock (_writeLock)
        {
            var offset = 0;
            while (offset < data.Length)
            {
                var chunk = offset == 0 ? data : data[offset..];
                var written = write(_master, chunk, chunk.Length);
                if (written <= 0)
                {
                    if (written < 0 && Marshal.GetLastPInvokeError() is 4 or 11) continue;
                    return;
                }
                offset += (int)written;
            }
        }
    }

    public void Resize(int cols, int rows, int pixelWidth, int pixelHeight)
    {
        if (_disposed || _master < 0) return;
        var size = new WinSize { Rows = (ushort)rows, Cols = (ushort)cols, XPixel = (ushort)Math.Clamp(pixelWidth, 0, 65535), YPixel = (ushort)Math.Clamp(pixelHeight, 0, 65535) };
        ioctl(_master, TIOCSWINSZ, ref size);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (_process is { HasExited: false }) _process.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        if (_master >= 0) close(_master);
        _master = -1;
        _process?.Dispose();
    }
}
