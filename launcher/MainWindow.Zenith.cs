using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace VoltDsk;

public partial class MainWindow
{
    private static bool _zenithActive;
    private static bool _zenithBusy;
    private static string _zenithRestoreProfile = "balanced";
    private static event Action? ZenithStateChanged;
    private bool _zenithWired;
    // On disk so that "off" still restores the right mode after a launcher reload while Zenith is on.
    private static readonly string ZenithRestoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "voltrix", "zenith-restore-profile");

    private static bool DetectSystemZenithActive()
    {
        var rawProfile = SafeRead("/sys/firmware/acpi/platform_profile")?.Trim();
        if (HasExtremePowerProfile())
            return string.Equals(rawProfile, "max-power", StringComparison.OrdinalIgnoreCase);
        return File.Exists("/run/voltrix-zenith-active");
    }

    private static void SyncZenithStateFromSystem()
    {
        if (_zenithBusy) return;
        var active = DetectSystemZenithActive();
        if (active == _zenithActive) return;
        _zenithActive = active;
        ZenithStateChanged?.Invoke();
    }

    private void InitializeZenithOverclock()
    {
        if (!_zenithWired)
        {
            _zenithWired = true;
            ZenithStateChanged += OnZenithStateChanged;
        }
        _zenithActive = DetectSystemZenithActive();
        var saved = SafeRead(ZenithRestoreFile)?.Trim();
        if (saved is "power-saver" or "balanced" or "performance" or "extreme")
            _zenithRestoreProfile = saved;
        ApplyZenithVisualState();
    }

    private void DisposeZenithOverclock()
    {
        if (!_zenithWired) return;
        _zenithWired = false;
        ZenithStateChanged -= OnZenithStateChanged;
    }

    private readonly ZenithWaveOverlay _zenithWave = new();
    private static readonly Color ZenithLightningAccent = Color.FromRgb(255, 126, 20);

    private void TriggerZenithDistortionWave(bool enable)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 80 || h < 80) return;

        // Top-to-bottom thunder lightning strike (no screen-edge electrical currents).
        var strikeX = w * (0.44 + Random.Shared.NextDouble() * 0.12);
        var topOrigin = new Point(strikeX, 0);
        var bottomTarget = new Point(Math.Clamp(strikeX + (Random.Shared.NextDouble() - 0.5) * w * 0.12, w * 0.20, w * 0.80), h);
        TriggerWorkspaceLightning(topOrigin, [], ZenithLightningAccent,
            durationOverride: enable ? 1.6 : 0.90, syncWithWave: true, waveOutward: enable, strikeTargetOverride: bottomTarget);

        if (DisplayIndex != ActiveCursorDisplayIndex()) return;
        var origin = ZenithButton?.TranslatePoint(new Point(ZenithButton.Bounds.Width / 2, ZenithButton.Bounds.Height / 2), this)
            ?? new Point(30, h * 0.5);
        _zenithWave.Trigger(origin.X / w, origin.Y / h, outward: enable, DisplayIndex);
    }

    private void OnZenithStateChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            ApplyZenithVisualState();
            TriggerZenithDistortionWave(_zenithActive);
        });
    }

    private void ApplyZenithVisualState()
    {
        if (ZenithFireVfx is not null)
            ZenithFireVfx.IsActive = _zenithActive;

        if (ZenithIcon is not null)
        {
            ZenithIcon.Foreground = _zenithActive
                ? new SolidColorBrush(Color.Parse("#FFF4CC"))
                : new SolidColorBrush(Color.Parse("#8A909E"));
        }

        if (ZenithGroup is not null)
        {
            ZenithGroup.BorderBrush = Brushes.Transparent;
            ZenithGroup.Background = _zenithActive
                ? new SolidColorBrush(Color.Parse("#38FF4500"))
                : Brushes.Transparent;
        }

        if (ZenithButton is not null)
        {
            ZenithButton.Classes.Set("inactive", !_zenithActive);
            ToolTip.SetTip(ZenithButton, _zenithActive
                ? "Zenith · Maximum Overclock (ACTIVE — click to restore)"
                : "Zenith · Maximum Overclock (click to unleash)");
        }
    }

    private void ZenithButton_PointerEntered(object? sender, PointerEventArgs e)
    {
        // The other rail icons show their "selected" frame while their flyout is open on hover; do the same here.
        ZenithButton.Classes.Set("selected", true);
        if (ZenithFireVfx is not null)
            ZenithFireVfx.IsHovered = true;
    }

    private void ZenithButton_PointerExited(object? sender, PointerEventArgs e)
    {
        ZenithButton.Classes.Set("selected", false);
        if (ZenithFireVfx is not null)
            ZenithFireVfx.IsHovered = false;
    }

    private async void ZenithButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_zenithBusy) return;
        _zenithBusy = true;
        try
        {
            var enable = !_zenithActive;
            if (enable)
            {
                var raw = SafeRead("/sys/firmware/acpi/platform_profile")?.Trim();
                var current = raw == "max-power" ? "extreme" : (await RunCommandAsync("powerprofilesctl", "get")).Trim();
                _zenithRestoreProfile = current is "power-saver" or "performance" or "extreme" ? current : "balanced";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(ZenithRestoreFile)!);
                    File.WriteAllText(ZenithRestoreFile, _zenithRestoreProfile);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"Zenith: could not save the previous power mode: {error.Message}");
                }
            }

            _zenithActive = enable;
            ZenithStateChanged?.Invoke();

            if (enable)
            {
                await RunCommandAsync("sudo", "-n", "/usr/local/bin/vlt.power", "zenith", "on");
                if (HasExtremePowerProfile())
                {
                    var verify = SafeRead("/sys/firmware/acpi/platform_profile")?.Trim();
                    if (!string.Equals(verify, "max-power", StringComparison.OrdinalIgnoreCase))
                        await RunCommandAsync("sudo", "-n", "/usr/local/bin/vlt.power", "profile", "max-power");
                }
            }
            else
            {
                await RunCommandAsync("sudo", "-n", "/usr/local/bin/vlt.power", "zenith", "off", _zenithRestoreProfile);
                // power-profiles-daemon reapplies its own CPU settings; it has no "extreme" mode.
                if (_zenithRestoreProfile != "extreme")
                    await RunCommandAsync("powerprofilesctl", "set", _zenithRestoreProfile);
            }
        }
        finally
        {
            _zenithBusy = false;
            var actual = DetectSystemZenithActive();
            if (actual != _zenithActive)
            {
                _zenithActive = actual;
                ZenithStateChanged?.Invoke();
            }
        }
    }
}
