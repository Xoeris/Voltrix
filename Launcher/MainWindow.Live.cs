using System.Diagnostics;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace VoltDsk;

public partial class MainWindow
{
    // System tools that report changes as they happen, and the quick panel each one affects.
    private static readonly (string Panel, string[] Command)[] LiveSources =
    {
        ("audio", new[] { "pactl", "subscribe" }),
        ("wifi", new[] { "nmcli", "monitor" }),
        ("bluetooth", new[] { "gdbus", "monitor", "--system", "--dest", "org.bluez" }),
        ("battery", new[] { "upower", "--monitor" }),
        ("battery", new[] { "gdbus", "monitor", "--system", "--dest", "net.hadess.PowerProfiles" }),
        ("monitors", new[] { "udevadm", "monitor", "--udev", "--subsystem-match=drm" }),
    };

    private readonly List<Process> _liveProcesses = new();
    private DispatcherTimer? _liveTimer;
    private string? _livePanelDirty;
    private bool _livePointerDown, _liveRefresh;

    /// <summary>Keeps the open quick panel in step with the system, without re-hovering or reopening it.</summary>
    private void StartLiveSync()
    {
        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _liveTimer.Tick += async (_, _) =>
        {
            if (_livePanelDirty is null || _liveRefresh || _livePointerDown || _quickPanelCommandRunning) return;
            var dirty = _livePanelDirty;
            _livePanelDirty = null;
            _liveTimer.Stop();
            if (_quickPanelKind != dirty) return;
            var offset = QuickPanelScrollViewer.Offset;
            _liveRefresh = true;
            try
            {
                await RefreshQuickPanelAsync();
                QuickPanelScrollViewer.UpdateLayout();
                QuickPanelScrollViewer.Offset = offset;
            }
            finally
            {
                _liveRefresh = false;
                if (_livePanelDirty is not null) _liveTimer.Start();
            }
        };
        // Never rebuild rows under a held button: that would cut a slider drag short.
        SystemQuickPanel.AddHandler(InputElement.PointerPressedEvent, (_, _) => _livePointerDown = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        SystemQuickPanel.AddHandler(InputElement.PointerReleasedEvent, (_, _) => _livePointerDown = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        SystemQuickPanel.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => _livePointerDown = false, RoutingStrategies.Bubble, handledEventsToo: true);
        foreach (var (panel, command) in LiveSources) _ = WatchLiveSourceAsync(panel, command);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var process in _liveProcesses.ToArray())
                try { process.Kill(); } catch (InvalidOperationException) { }
        };
    }

    private async Task WatchLiveSourceAsync(string panel, string[] command)
    {
        while (true)
        {
            try
            {
                var start = new ProcessStartInfo(command[0]) { UseShellExecute = false, RedirectStandardOutput = true };
                foreach (var argument in command.Skip(1)) start.ArgumentList.Add(argument);
                using var process = Process.Start(start);
                if (process is null) return;
                _liveProcesses.Add(process);
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    // Our own refresh connects pactl clients; reacting to those would loop forever.
                    if (command[0] == "pactl" && line.Contains(" on client")) continue;
                    if (_quickPanelKind != panel) continue;
                    _livePanelDirty = panel;
                    _liveTimer?.Start();
                }
                _liveProcesses.Remove(process);
            }
            catch (System.ComponentModel.Win32Exception) { return; }   // the tool is not installed
            catch (IOException) { }
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }
}
