using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace VoltDsk;

/// <summary>
/// Screenshot and screen-recording menus. The compositor handles the instant shortcuts itself; the advanced shortcuts
/// (Shift+PrtSc / Ctrl+Alt+P and Ctrl+Super+Shift+R / Ctrl+Alt+R) ask this shell to show a menu with Region, Window and
/// Fullscreen, in the style of the Windows 11 capture toolbar. Window mode picks from windows-N.tsv, which the compositor
/// publishes; Region reuses the drag-selection overlay. All three end in <see cref="SubmitCapture"/>.
/// </summary>
public partial class MainWindow
{
    private string _captureMode = "screenshot";
    private bool _captureMenuActive;
    private bool _windowPickActive;
    private List<Rect> _pickableWindows = [];

    /// <summary>
    /// True from the capture menu through window picking and region dragging. The System UI (dock, Island, tray, quick
    /// panels) must keep exactly the state it had when capture started, so every hover-driven show/hide checks this.
    /// </summary>
    private bool CaptureUiFrozen => _captureMenuActive || _windowPickActive || _screenshotSelectionActive || _uninstallDialogOpen || _privilegedDialogOpen;

    // What a recording records besides the picture: system, mic, both or none. Kept in ~/.config/voltrix/recording.json, the same
    // file `vlt set recording audio` writes and the compositor reads for the instant shortcut.
    private static readonly string[] RecordingAudioModes = ["system", "mic", "both", "none"];
    private string _recordingAudio = "system";

    private static string RecordingConfigPath()
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(config)) config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(config, "voltrix", "recording.json");
    }

    private static string RecordingAudioLabel(string mode) => mode switch
    {
        "mic" => "Audio: Microphone",
        "both" => "Audio: System + mic",
        "none" => "Audio: Off",
        _ => "Audio: System sound",
    };

    private void LoadRecordingAudio()
    {
        _recordingAudio = "system";
        try
        {
            var path = RecordingConfigPath();
            if (File.Exists(path))
            {
                using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                if (document.RootElement.TryGetProperty("audio", out var value) && value.GetString() is { } mode
                    && RecordingAudioModes.Contains(mode)) _recordingAudio = mode;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        CaptureAudioButton.Content = RecordingAudioLabel(_recordingAudio);
    }

    /// <summary>Cycles System sound, Microphone, System + mic, Off, and remembers the choice for the next recording.</summary>
    private void CaptureAudio_Click(object? sender, RoutedEventArgs e)
    {
        _recordingAudio = RecordingAudioModes[(Array.IndexOf(RecordingAudioModes, _recordingAudio) + 1) % RecordingAudioModes.Length];
        CaptureAudioButton.Content = RecordingAudioLabel(_recordingAudio);
        try
        {
            var path = RecordingConfigPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", $"{{\"audio\": \"{_recordingAudio}\"}}\n");
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string? FrameDirectory => Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");

    /// <summary>Only screenshots freeze and dim the screen; a recording keeps showing the live desktop.</summary>
    private bool UseCaptureFreeze => _captureMode == "screenshot";

    private string? CaptureFreezeFile => FrameDirectory is { Length: > 0 } directory ? Path.Combine(directory, $"capture-freeze-{DisplayIndex}") : null;

    /// <summary>Lightly dims the screen without blurring and asks the compositor to freeze it until the file is removed.</summary>
    private void BeginCaptureFreeze()
    {
        CaptureBlur.IsVisible = false;
        CaptureDim.IsVisible = true;
        if (GlassPanel.RealtimeMode) PublishBlurRegions();
        if (CaptureFreezeFile is not { } file) return;
        try { File.WriteAllText(file, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Removes the dim and lets the compositor show the live screen again.</summary>
    private void EndCaptureFreeze()
    {
        CaptureDim.IsVisible = false;
        CaptureBlur.IsVisible = false;
        if (GlassPanel.RealtimeMode) PublishBlurRegions();
        if (CaptureFreezeFile is not { } file) return;
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Sends the capture once the dim and the capture UI are gone from the frame, then releases the freeze after the
    /// compositor has had time to take the picture (it composes the frozen scene plus the shell, without the dim).
    /// </summary>
    private async Task SubmitAfterHideAsync(Rect? crop)
    {
        CaptureDim.IsVisible = false;
        CaptureBlur.IsVisible = false;
        if (GlassPanel.RealtimeMode) PublishBlurRegions();
        await Task.Delay(180);
        SubmitCapture(crop);
        await Task.Delay(800);
        EndCaptureFreeze();
    }

    private void StopShellPanelTimers()
    {
        _dockLeaveTimer.Stop();
        _dockHideTimer.Stop();
        _drawerHideTimer.Stop();
        _quickPanelHideTimer.Stop();
        _hardwarePopupHideTimer.Stop();
        _hardwarePopupCloseTimer.Stop();
        _notificationPanelHideTimer.Stop();
        _dynamicIslandHideTimer.Stop();
        _notificationToastTimer.Stop();
        _trayMenuLeaveTimer.Stop();
        _dockMenuLeaveTimer.Stop();
    }

    private void ShowCaptureMenu(string mode)
    {
        CloseCaptureUi();
        _captureMode = mode;
        _captureMenuActive = true;
        if (UseCaptureFreeze) BeginCaptureFreeze();
        CaptureMenuTitle.Text = mode == "record" ? "Screen record" : "Screenshot";
        CaptureAudioButton.IsVisible = mode == "record";
        if (mode == "record") LoadRecordingAudio();
        StopShellPanelTimers();
        SetAppsDrawerVisible(false);
        var directory = FrameDirectory;
        // The compositor treats Esc as "cancel" while this file exists.
        if (!string.IsNullOrWhiteSpace(directory)) { try { File.WriteAllText(Path.Combine(directory, "capture-menu-active"), "1"); } catch (IOException) { } }
        // Opens with a morph; it still closes at once so it is never part of the picture.
        XIME.Animation.MorphAnimator.MorphOpenFromEdge(CaptureMenu, XIME.Animation.MorphEdge.Top);
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode) PublishBlurRegions();
    }

    /// <summary>Hides the menu, the window picker and the drag-selection overlay.</summary>
    private void CloseCaptureUi()
    {
        var wasActive = _captureMenuActive || _windowPickActive;
        _captureMenuActive = false;
        _windowPickActive = false;
        CaptureMenu.IsVisible = false;
        WindowPicker.IsVisible = false;
        WindowPickerRect.IsVisible = false;
        var directory = FrameDirectory;
        if (!string.IsNullOrWhiteSpace(directory))
        {
            try { File.Delete(Path.Combine(directory, "capture-menu-active")); } catch (IOException) { }
        }
        if (wasActive)
        {
            _overlayRegionSignature = "";
            PublishOverlayRegions();
            if (GlassPanel.RealtimeMode) PublishBlurRegions();
        }
    }

    private void CaptureClose_Click(object? sender, RoutedEventArgs e) { CloseCaptureUi(); EndCaptureFreeze(); }

    private async void CaptureFullscreen_Click(object? sender, RoutedEventArgs e)
    {
        CloseCaptureUi();
        await SubmitAfterHideAsync(null);   // the menu and the dim leave the frame first, then the frozen screen is saved
    }

    private void CaptureRegion_Click(object? sender, RoutedEventArgs e)
    {
        var mode = _captureMode;
        CloseCaptureUi();
        _captureMode = mode;
        BeginRegionSelection();
    }

    private void CaptureWindow_Click(object? sender, RoutedEventArgs e)
    {
        var mode = _captureMode;
        CloseCaptureUi();
        _captureMode = mode;
        _pickableWindows = [];
        var directory = FrameDirectory;
        try
        {
            var path = directory is null ? null : Path.Combine(directory, $"windows-{DisplayIndex}.tsv");
            if (path is not null && File.Exists(path))
            {
                foreach (var line in File.ReadAllLines(path))
                {
                    var values = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Select(value => double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : double.NaN).ToArray();
                    if (values.Length == 4 && values.All(double.IsFinite)) _pickableWindows.Add(new Rect(values[0], values[1], values[2], values[3]));
                }
            }
        }
        catch (IOException) { }
        if (_pickableWindows.Count == 0) { EndCaptureFreeze(); return; }   // nothing to pick
        _windowPickActive = true;
        StopShellPanelTimers();
        if (!string.IsNullOrWhiteSpace(directory)) { try { File.WriteAllText(Path.Combine(directory, "capture-menu-active"), "1"); } catch (IOException) { } }
        WindowPicker.Width = DesktopRoot.Bounds.Width;
        WindowPicker.Height = DesktopRoot.Bounds.Height;
        WindowPicker.IsVisible = true;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode) PublishBlurRegions();
    }

    private Rect? WindowUnder(Point point) => _pickableWindows.Cast<Rect?>().FirstOrDefault(rect => rect!.Value.Contains(point));

    private void WindowPicker_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_windowPickActive) return;
        if (WindowUnder(e.GetPosition(WindowPicker)) is { } rect)
        {
            Canvas.SetLeft(WindowPickerRect, rect.X);
            Canvas.SetTop(WindowPickerRect, rect.Y);
            WindowPickerRect.Width = rect.Width;
            WindowPickerRect.Height = rect.Height;
            WindowPickerRect.IsVisible = true;
        }
        else WindowPickerRect.IsVisible = false;
    }

    private async void WindowPicker_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_windowPickActive || !e.GetCurrentPoint(WindowPicker).Properties.IsLeftButtonPressed) return;
        var picked = WindowUnder(e.GetPosition(WindowPicker));
        e.Handled = true;
        if (picked is null) { CloseCaptureUi(); EndCaptureFreeze(); return; }
        CloseCaptureUi();
        await SubmitAfterHideAsync(picked);
    }

    /// <summary>Starts the drag-selection overlay for the current capture mode.</summary>
    private void BeginRegionSelection()
    {
        var directory = FrameDirectory;
        if (!string.IsNullOrWhiteSpace(directory)) { try { File.WriteAllText(Path.Combine(directory, "screenshot-region-active"), "1"); } catch (IOException) { } }
        _screenshotSelectionActive = true;
        StopShellPanelTimers();
        _screenshotSelectionDragging = false;
        ScreenshotSelectionRect.IsVisible = false;
        // With the freeze the whole-screen dim is CaptureDim; recordings keep the selection's own dim.
        ScreenshotSelectionDim.IsVisible = !UseCaptureFreeze;
        ScreenshotSelection.IsVisible = true;
        ScreenshotSelection.Width = DesktopRoot.Bounds.Width;
        ScreenshotSelection.Height = DesktopRoot.Bounds.Height;
        ScreenshotSelectionDim.Width = ScreenshotSelection.Width;
        ScreenshotSelectionDim.Height = ScreenshotSelection.Height;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode) PublishBlurRegions();
    }

    private static string CapturePath(bool record)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        return record
            ? Path.Combine(Environment.GetEnvironmentVariable("XDG_VIDEOS_DIR") ?? Path.Combine(home, "Videos"), "Screen Recordings", $"VOLTRIX_{stamp}.mp4")
            : Path.Combine(Environment.GetEnvironmentVariable("XDG_PICTURES_DIR") ?? Path.Combine(home, "Pictures"), "Screenshots", $"VOLTRIX_{stamp}.png");
    }

    /// <summary>
    /// Sends the capture to the compositor. <paramref name="crop"/> is in window logical coordinates (null = whole display).
    /// Screenshots write screenshot-request; recordings write record-request (path, crop, display index, audio mode).
    /// </summary>
    private void SubmitCapture(Rect? crop)
    {
        var directory = FrameDirectory;
        if (string.IsNullOrWhiteSpace(directory)) return;
        var cropLine = crop is { } r
            ? FormattableString.Invariant($"{r.X:R} {r.Y:R} {r.Width:R} {r.Height:R} {ClientSize.Width:R} {ClientSize.Height:R}")
            : "";
        try
        {
            if (_captureMode == "record")
            {
                var path = CapturePath(true);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var request = Path.Combine(directory, "record-request");
                File.WriteAllText(request + ".tmp", $"{path}\n{cropLine}\n{DisplayIndex}\n{_recordingAudio}\n");
                File.Move(request + ".tmp", request, true);
            }
            else
            {
                var path = CapturePath(false);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var request = Path.Combine(directory, "screenshot-request");
                // Line 3 = this display, so only this monitor is captured.
                File.WriteAllText(request + ".tmp", $"{path}\n{cropLine}\n{DisplayIndex}\n");
                File.Move(request + ".tmp", request, true);
                ShowScreenshotFlash();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
