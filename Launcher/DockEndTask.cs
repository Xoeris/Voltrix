using System.Diagnostics;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace VoltDsk;

/// <summary>
/// Dock "End task": terminates the app's process and the processes it started (like Task Manager's End task), instead of
/// hiding its windows the way "Close app" does. Gentle SIGTERM first; anything still running after two seconds gets SIGKILL.
/// The compositor publishes which process owns each window in window-pids.tsv ("frame_id pid").
/// </summary>
public partial class MainWindow
{
    private static readonly HashSet<string> GenericExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash", "sh", "zsh", "fish", "dash", "env", "python", "python3", "dotnet", "node", "java", "mono", "wine", "wine64", "flatpak", "xdg-open", "gio"
    };

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "voltrix-compositor", "voltrix-supervisor", "voltrix-recovery-hotkey", "voltrix-ariasphere",
        "VoltDsk", "Voltrix.LockScreen", "Voltrix.Session", "Xwayland",
        "pipewire", "pipewire-pulse", "wireplumber", "dbus-daemon", "dbus-broker", "systemd", "login", "seatd"
    };

    private async void DockEndTaskForce_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var menuAppId = _dockMenuAppId;
            SetDockMenuVisible(false);
            if (menuAppId is null) return;
            var app = _allApps.FirstOrDefault(candidate => candidate.Id.Equals(menuAppId, StringComparison.OrdinalIgnoreCase));
            var matchedWindows = _dockWindows
                .Where(window => app is not null ? MatchesApp(app, window.AppId) : window.AppId.Equals(menuAppId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var frames = matchedWindows.Select(window => window.FrameId).ToHashSet();
            await EndTaskForFramesAsync(frames, menuAppId, app, matchedWindows);
        }
        catch { }
    }

    private async Task EndTaskForFramesAsync(
        HashSet<ulong> frames,
        string? menuAppId,
        DesktopApp? app = null,
        List<DockWindow>? matchedWindows = null)
    {
        try
        {
            app ??= !string.IsNullOrWhiteSpace(menuAppId)
                ? _allApps.FirstOrDefault(candidate => candidate.Id.Equals(menuAppId, StringComparison.OrdinalIgnoreCase))
                : null;
            matchedWindows ??= _dockWindows.Where(w => frames.Contains(w.FrameId)).ToList();

            var protectedPids = await Task.Run(BuildProtectedPids);
            var pids = await Task.Run(() =>
            {
                var resolved = ProcessesForFrames(frames, protectedPids);
                if (resolved.Count == 0 && app is not null)
                {
                    foreach (var pid in FindProcessesForApp(app, protectedPids))
                        resolved.Add(pid);
                }
                if (resolved.Count == 0)
                {
                    var appIds = matchedWindows.Select(w => w.AppId)
                        .Concat(string.IsNullOrWhiteSpace(menuAppId) ? [] : new[] { menuAppId })
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Distinct(StringComparer.OrdinalIgnoreCase);
                    foreach (var id in appIds)
                    {
                        foreach (var pid in FindProcessesByExecutableHint(id, protectedPids))
                            resolved.Add(pid);
                    }
                }
                return resolved;
            });

            if (frames.Count > 0)
            {
                SendDockActions(frames.Select(fid => $"terminate\t{fid}"));
                await Task.Delay(180);   // the terminate animation
            }

            await EndProcessesAsync(pids);
        }
        catch { }
    }

    /// <summary>
    /// Computes the set of PIDs that End task must never terminate or walk into:
    /// VoltDsk itself, every ancestor of VoltDsk up to PID 1 (including voltrix-compositor and voltrix-supervisor),
    /// and critical desktop/session daemons (such as Xwayland, PipeWire, and Ariasphere).
    /// </summary>
    internal static HashSet<int> BuildProtectedPids()
    {
        var protectedPids = new HashSet<int> { 1, Environment.ProcessId };
        var parents = ReadParentMap();

        // Protect the entire ancestor chain of VoltDsk (compositor, supervisor, session manager, systemd, init).
        var cursor = Environment.ProcessId;
        var guard = 0;
        while (parents.TryGetValue(cursor, out var parent) && parent > 1 && guard++ < 64)
        {
            if (!protectedPids.Add(parent)) break;
            cursor = parent;
        }

        // Protect critical session / desktop processes by exe, comm, or script name.
        foreach (var pid in parents.Keys)
        {
            if (pid <= 1 || protectedPids.Contains(pid)) continue;
            if (IsProtectedProcess(pid))
                protectedPids.Add(pid);
        }

        return protectedPids;
    }

    private static bool IsProtectedProcess(int pid)
    {
        var exeName = ReadExeBasename(pid);
        if (!string.IsNullOrEmpty(exeName) && ProtectedProcessNames.Contains(exeName))
            return true;

        try
        {
            var comm = File.ReadAllText($"/proc/{pid}/comm").Trim();
            if (!string.IsNullOrEmpty(comm) && ProtectedProcessNames.Contains(comm))
                return true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        try
        {
            var cmdline = File.ReadAllText($"/proc/{pid}/cmdline");
            if (!string.IsNullOrEmpty(cmdline))
            {
                foreach (var arg in cmdline.Split('\0', StringSplitOptions.RemoveEmptyEntries).Take(3))
                {
                    var name = Path.GetFileName(arg.Trim('"'));
                    if (!string.IsNullOrEmpty(name) && ProtectedProcessNames.Contains(name))
                        return true;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return false;
    }

    private static string? ReadExeBasename(int pid)
    {
        try
        {
            var target = File.ResolveLinkTarget($"/proc/{pid}/exe", returnFinalTarget: false)?.FullName;
            if (string.IsNullOrEmpty(target)) return null;
            if (target.EndsWith(" (deleted)", StringComparison.Ordinal))
                target = target[..^" (deleted)".Length];
            return Path.GetFileName(target);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Extracts the real executable basename from a .desktop Exec line, skipping env/KEY=VAL wrappers.</summary>
    internal static string? ExtractExecutableName(string? exec)
    {
        if (string.IsNullOrWhiteSpace(exec)) return null;
        foreach (var rawToken in exec.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = rawToken.Trim('"', '\'');
            if (string.IsNullOrWhiteSpace(token)) continue;
            var baseName = Path.GetFileName(token);
            if (baseName.Equals("env", StringComparison.OrdinalIgnoreCase)) continue;
            if (token.Contains('=') && !token.StartsWith('/')) continue;
            return baseName;
        }
        return null;
    }

    /// <summary>Fallback /proc scan when a broken/hung app or X11 window has no safe PID in window-pids.tsv.</summary>
    private static HashSet<int> FindProcessesForApp(DesktopApp app, HashSet<int> protectedPids)
    {
        var binary = ExtractExecutableName(app.Exec);
        if (string.IsNullOrWhiteSpace(binary)) return [];
        return FindProcessesByExecutableHint(binary, protectedPids);
    }

    private static HashSet<int> FindProcessesByExecutableHint(string hint, HashSet<int> protectedPids)
    {
        var pids = new HashSet<int>();
        var candidate = Path.GetFileName(hint.Trim().Trim('"', '\''));
        if (candidate.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase))
            candidate = candidate[..^8];
        if (string.IsNullOrWhiteSpace(candidate)) return pids;
        if (ProtectedProcessNames.Contains(candidate) || GenericExecutableNames.Contains(candidate))
            return pids;

        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid) || pid <= 1 || protectedPids.Contains(pid)) continue;
            try
            {
                var exeName = ReadExeBasename(pid);
                if (!string.IsNullOrEmpty(exeName) && exeName.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                {
                    pids.Add(pid);
                    continue;
                }

                var cmdline = File.ReadAllText(Path.Combine(directory, "cmdline"));
                if (string.IsNullOrEmpty(cmdline)) continue;
                var argv0 = cmdline.Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                if (string.Equals(Path.GetFileName(argv0), candidate, StringComparison.OrdinalIgnoreCase))
                    pids.Add(pid);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return pids;
    }

    /// <summary>
    /// End all app tasks: ends every window of this one app in every Mode-System, Workspace and display, including the
    /// ones this Dock does not show. The compositor lists them in all-windows.tsv ("frame_id\tpid\tapp_id").
    /// </summary>
    private async void DockEndAppTasks_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var menuAppId = _dockMenuAppId;
            SetDockMenuVisible(false);
            if (menuAppId is null) return;
            var app = _allApps.FirstOrDefault(candidate => candidate.Id.Equals(menuAppId, StringComparison.OrdinalIgnoreCase));
            var matched = ReadAllWindows()
                .Where(window => app is not null ? MatchesApp(app, window.AppId) : window.AppId.Equals(menuAppId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var frames = matched.Select(window => window.FrameId).ToHashSet();

            var pids = await Task.Run(() =>
            {
                var protectedPids = BuildProtectedPids();
                var resolved = matched.Where(window => window.Pid > 1 && !protectedPids.Contains(window.Pid))
                    .Select(window => window.Pid).ToHashSet();
                // A window without a usable PID (or none listed at all) falls back to the /proc scan, like End task.
                if (resolved.Count == 0 || matched.Any(window => window.Pid <= 1))
                {
                    resolved.UnionWith(app is not null
                        ? FindProcessesForApp(app, protectedPids)
                        : FindProcessesByExecutableHint(menuAppId, protectedPids));
                }
                return resolved;
            });

            if (frames.Count > 0)
            {
                SendDockActions(frames.Select(fid => $"terminate\t{fid}"));
                await Task.Delay(180);   // the terminate animation
            }

            await EndProcessesAsync(pids);
        }
        catch { }
    }

    private static List<(ulong FrameId, int Pid, string AppId)> ReadAllWindows()
    {
        var result = new List<(ulong FrameId, int Pid, string AppId)>();
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return result;
        try
        {
            foreach (var line in File.ReadAllLines(Path.Combine(directory, "all-windows.tsv")))
            {
                var parts = line.Split('\t', 3);
                if (parts.Length == 3 && ulong.TryParse(parts[0], out var frame) && int.TryParse(parts[1], out var pid)
                    && !string.IsNullOrWhiteSpace(parts[2]))
                    result.Add((frame, pid, parts[2]));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return result;
    }

    private DispatcherTimer? _endAllTimer;

    /// <summary>
    /// End all tasks: ends the process of every window on the Dock. The first click only arms it (the button then reads
    /// "Click again to end all" for three seconds), so a stray click cannot close everything.
    /// </summary>
    private async void DockEndAllTasks_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.Equals(DockEndAllTasksButton.Content as string, "Click again to end all", StringComparison.Ordinal))
            {
                DockEndAllTasksButton.Content = "Click again to end all";
                _endAllTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _endAllTimer.Tick -= ResetEndAllButton;
                _endAllTimer.Tick += ResetEndAllButton;
                _endAllTimer.Stop();
                _endAllTimer.Start();
                return;
            }
            ResetEndAllButton(null, EventArgs.Empty);
            SetDockMenuVisible(false);
            var snapshot = _dockWindows.ToList();
            var every = snapshot.Select(window => window.FrameId).ToHashSet();
            var apps = _allApps.ToList();

            var pids = await Task.Run(() =>
            {
                var protectedPids = BuildProtectedPids();
                var byFrame = FramePidsMap(every, protectedPids);
                var resolved = new HashSet<int>(byFrame.Values);
                foreach (var window in snapshot)
                {
                    if (byFrame.ContainsKey(window.FrameId)) continue;
                    var app = apps.FirstOrDefault(candidate => MatchesApp(candidate, window.AppId));
                    var fallback = app is not null
                        ? FindProcessesForApp(app, protectedPids)
                        : FindProcessesByExecutableHint(window.AppId, protectedPids);
                    foreach (var pid in fallback) resolved.Add(pid);
                }
                return resolved;
            });

            foreach (var fid in every)
                SendDockAction("terminate", fid);
            if (every.Count > 0)
                await Task.Delay(180);   // the terminate animation

            await EndProcessesAsync(pids);
        }
        catch { }
    }

    private void ResetEndAllButton(object? sender, EventArgs e)
    {
        _endAllTimer?.Stop();
        DockEndAllTasksButton.Content = "End all tasks";
    }

    private static async Task EndProcessesAsync(HashSet<int> roots)
    {
        if (roots.Count == 0) return;
        var targets = await Task.Run(() => SelectSafeTargets(roots));
        if (targets.Count == 0) return;

        await Task.Run(() =>
        {
            foreach (var pid in targets) Signal(pid, "-TERM");
        });
        await Task.Delay(2000);
        await Task.Run(() =>
        {
            var protectedNow = BuildProtectedPids();
            foreach (var pid in targets)
            {
                if (!protectedNow.Contains(pid) && ProcessExists(pid))
                    Signal(pid, "-KILL");
            }
        });
    }

    private static List<int> SelectSafeTargets(HashSet<int> roots)
    {
        var protectedPids = BuildProtectedPids();
        var children = BuildChildrenMap();
        var targets = new HashSet<int>();

        foreach (var root in roots)
        {
            if (root <= 1 || protectedPids.Contains(root)) continue;
            var tree = DescendantsAndSelf(root, children);
            // If walking from root would reach any protected desktop/session process, refuse the whole root.
            if (tree.Any(protectedPids.Contains)) continue;
            foreach (var pid in tree) targets.Add(pid);
        }

        return targets.ToList();
    }

    private static HashSet<int> ProcessesForFrames(HashSet<ulong> frames, HashSet<int> protectedPids)
        => new(FramePidsMap(frames, protectedPids).Values);

    private static Dictionary<ulong, int> FramePidsMap(HashSet<ulong> frames, HashSet<int> protectedPids)
    {
        var result = new Dictionary<ulong, int>();
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return result;
        try
        {
            foreach (var line in File.ReadAllLines(Path.Combine(directory, "window-pids.tsv")))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2
                    && ulong.TryParse(parts[0], out var frame) && frames.Contains(frame)
                    && int.TryParse(parts[1], out var pid) && pid > 1
                    && !protectedPids.Contains(pid))
                {
                    result[frame] = pid;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return result;
    }

    private static Dictionary<int, int> ReadParentMap()
    {
        var parents = new Dictionary<int, int>();
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid)) continue;
            try
            {
                var stat = File.ReadAllText(Path.Combine(directory, "stat"));
                var close = stat.LastIndexOf(')');
                if (close < 0 || close + 2 >= stat.Length) continue;
                var after = stat[(close + 2)..].Split(' ');
                if (after.Length >= 2 && int.TryParse(after[1], out var parent))
                    parents[pid] = parent;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return parents;
    }

    private static Dictionary<int, List<int>> BuildChildrenMap()
    {
        var children = new Dictionary<int, List<int>>();
        foreach (var (pid, parent) in ReadParentMap())
        {
            if (!children.TryGetValue(parent, out var list)) children[parent] = list = [];
            list.Add(pid);
        }
        return children;
    }

    /// <summary>The process and every descendant, found from the parent ids in /proc.</summary>
    private static List<int> DescendantsAndSelf(int root, Dictionary<int, List<int>> children)
    {
        var result = new List<int>();
        var seen = new HashSet<int>();
        var pending = new Stack<int>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var pid = pending.Pop();
            if (!seen.Add(pid)) continue;
            result.Add(pid);
            if (children.TryGetValue(pid, out var kids))
            {
                foreach (var kid in kids) pending.Push(kid);
            }
        }
        return result;
    }

    private static bool ProcessExists(int pid) => Directory.Exists($"/proc/{pid}") && !IsZombie(pid);

    private static bool IsZombie(int pid)
    {
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            var close = stat.LastIndexOf(')');
            if (close < 0 || close + 2 >= stat.Length) return true;
            return stat[(close + 2)..].StartsWith('Z');
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private static void Signal(int pid, string signal)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("kill") { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { signal, pid.ToString() } });
            process?.WaitForExit(1000);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
