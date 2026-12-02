using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Avalonia.Controls;

namespace VoltDsk;

public partial class MainWindow
{
    private static readonly DateTime DragTabProcessStartUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime();
    private static bool _dragTabStartupCleaned;
    private static readonly TimeSpan DragTabStaleTimeout = TimeSpan.FromSeconds(30);

    private DateTime _lastDragTabWriteUtc;
    private int _cachedDragTabPid;
    private string? _cachedDragTabTitle;
    private string? _cachedDragTabBadge;
    private bool _dragTabRafActive;
    private double _lastDragTabX = double.NaN;
    private double _lastDragTabY = double.NaN;
    private long _lastDragTabExistsCheckMs;
    private long _lastDragTabMoveMs;
    private string? _cachedDragTabPath;
    private string? _cachedPointerPath;

    private string DragTabRuntimePath()
    {
        if (_cachedDragTabPath is not null) return _cachedDragTabPath;
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrWhiteSpace(runtime))
            runtime = $"/run/user/{Environment.GetEnvironmentVariable("UID") ?? "1000"}";
        return _cachedDragTabPath = Path.Combine(runtime, "voltrix-drag-tab.json");
    }

    private void CleanStaleDragTabOnStartup(string path)
    {
        if (_dragTabStartupCleaned) return;
        _dragTabStartupCleaned = true;
        try
        {
            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) < DragTabProcessStartUtc)
                File.Delete(path);
        }
        catch { }
    }

    private bool IsDragTabStale(string path)
    {
        if (!File.Exists(path)) return true;
        try
        {
            if (_cachedDragTabPid > 0 && !Directory.Exists($"/proc/{_cachedDragTabPid}"))
            {
                try { File.Delete(path); } catch { }
                return true;
            }
            var writeUtc = File.GetLastWriteTimeUtc(path);
            if (DateTime.UtcNow - writeUtc > DragTabStaleTimeout)
            {
                try { File.Delete(path); } catch { }
                return true;
            }
        }
        catch
        {
            return true;
        }
        return false;
    }

    private string? PointerRuntimePath()
    {
        if (_cachedPointerPath is not null) return _cachedPointerPath;
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return null;
        return _cachedPointerPath = Path.Combine(directory, $"overlay-pointer-{DisplayIndex}");
    }

    private void MoveFloatingDragTab(double pointerX, double pointerY)
    {
        var tx = Math.Round(Math.Max(4, pointerX - 36));
        var ty = Math.Round(Math.Max(4, pointerY + 12));
        if (Math.Abs(tx - _lastDragTabX) < 1.0 && Math.Abs(ty - _lastDragTabY) < 1.0) return;
        _lastDragTabX = tx;
        _lastDragTabY = ty;
        // TranslateTransform avoids full-Canvas Measure/Arrange layout passes on every frame (zero frame drops).
        if (FloatingDragTabCard?.RenderTransform is Avalonia.Media.TranslateTransform tt)
        {
            tt.X = tx;
            tt.Y = ty;
        }
    }

    private void UpdateFloatingDragTab(double pointerX, double pointerY, bool isCursorDisplay)
    {
        if (FloatingDragTabCard is null) return;

        var path = DragTabRuntimePath();
        CleanStaleDragTabOnStartup(path);
        if (!isCursorDisplay || IsDragTabStale(path))
        {
            if (FloatingDragTabCard.IsVisible)
                FloatingDragTabCard.IsVisible = false;
            return;
        }

        try
        {
            var writeUtc = File.GetLastWriteTimeUtc(path);
            if (writeUtc != _lastDragTabWriteUtc)
            {
                _lastDragTabWriteUtc = writeUtc;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                _cachedDragTabPid = root.TryGetProperty("pid", out var pidEl) && pidEl.TryGetInt32(out var pid) ? pid : 0;
                if (_cachedDragTabPid > 0 && !Directory.Exists($"/proc/{_cachedDragTabPid}"))
                {
                    try { File.Delete(path); } catch { }
                    FloatingDragTabCard.IsVisible = false;
                    return;
                }
                _cachedDragTabTitle = root.TryGetProperty("title", out var tEl) ? tEl.GetString() : "Tab";
                _cachedDragTabBadge = root.TryGetProperty("badge", out var bEl) ? bEl.GetString() : "↗ New window";
                if (FloatingDragTabTitle is not null)
                    FloatingDragTabTitle.Text = string.IsNullOrWhiteSpace(_cachedDragTabTitle) ? "Tab" : _cachedDragTabTitle;
                if (FloatingDragTabBadgeText is not null)
                    FloatingDragTabBadgeText.Text = string.IsNullOrWhiteSpace(_cachedDragTabBadge) ? "↗ New window" : _cachedDragTabBadge;
            }
        }
        catch
        {
            return;
        }

        MoveFloatingDragTab(pointerX, pointerY);
        if (!FloatingDragTabCard.IsVisible)
            FloatingDragTabCard.IsVisible = true;

        if (!_dragTabRafActive)
        {
            _dragTabRafActive = true;
            _lastDragTabExistsCheckMs = Environment.TickCount64;
            RequestAnimationFrame(StepFloatingDragTab);
        }
    }

    private void StepFloatingDragTab(TimeSpan _)
    {
        if (!IsVisible || FloatingDragTabCard is null || !FloatingDragTabCard.IsVisible || !IsCursorOwnerWindow(this))
        {
            _dragTabRafActive = false;
            if (FloatingDragTabCard is not null && FloatingDragTabCard.IsVisible)
                FloatingDragTabCard.IsVisible = false;
            return;
        }

        var now = Environment.TickCount64;
        if (now - _lastDragTabExistsCheckMs >= 80)
        {
            _lastDragTabExistsCheckMs = now;
            if (IsDragTabStale(DragTabRuntimePath()))
            {
                _dragTabRafActive = false;
                FloatingDragTabCard.IsVisible = false;
                return;
            }
        }

        if (now - _lastDragTabMoveMs >= 16)
        {
            _lastDragTabMoveMs = now;
            var ptrFile = PointerRuntimePath();
            if (ptrFile is not null)
            {
                try
                {
                    var text = File.ReadAllText(ptrFile);
                    var sp = text.IndexOf(' ');
                    if (sp > 0
                        && double.TryParse(text.AsSpan(0, sp), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                        && double.TryParse(text.AsSpan(sp + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                    {
                        MoveFloatingDragTab(x, y);
                    }
                }
                catch { }
            }
        }

        RequestAnimationFrame(StepFloatingDragTab);
    }
}
