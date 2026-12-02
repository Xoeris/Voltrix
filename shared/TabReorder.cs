using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Voltrix.Shared;

/// <summary>
/// Drag-to-reorder and drag-to-tear-off for a horizontal tab strip with smooth slide, peel-out,
/// and window-spawn transitions. Works reliably on both Wayland (where leaving the surface sends
/// wl_pointer::leave and drops capture) and XWayland.
/// </summary>
public static class TabReorder
{
    private const double Threshold = 6;
    private const double PeelStart = 20;
    // How far outside the tab strip the pointer must be before the tab detaches into a floating tab.
    // 32 px is deliberate enough that a wobbly sideways reorder never detaches, yet responsive when pulling down.
    private const double DragOutDistance = 40;

    // ───────────────────────── dragging a tab out of its window (Windows 11 / Chrome style) ─────────────────────────
    // Pulling a tab off the strip detaches it into a floating tab card following the cursor.
    // Dropped on another window of the same app (same process or another process) it moves into that window's tab strip;
    // dropped back on its own tab strip (or Esc) it stays; dropped anywhere else (including over its own window body
    // when maximized) it opens in a new window with a morph transition on mouse release.

    /// <summary>A tab being dragged out of <see cref="Source"/>; <see cref="Tab"/> is the app's own tab object (or null for cross-process drops, where <see cref="Payload"/> carries the transfer data).</summary>
    public sealed class TabDrag(string kind, Window? source, object? tab, string? payload = null)
    {
        public string Kind { get; } = kind;
        public Window? Source { get; } = source;
        public object? Tab { get; } = tab;
        public string? Payload { get; } = payload;
        internal string Token { get; } = Guid.NewGuid().ToString("N");
        internal bool Settled { get; set; }   // a window took it, or it was dropped back on its own tab strip
        internal Action<Point, string?>? UpdateSourceGhost { get; set; }
        internal Action<PixelPoint>? UpdateLastScreen { get; set; }
    }

    private static readonly DataFormat<string> TabFormat = DataFormat.CreateStringApplicationFormat("voltrix.tab");
    private static TabDrag? _activeDrag;

    private static bool TryParseTransfer(DragEventArgs e, string kind, out TabDrag? drag)
    {
        drag = null;
        var value = e.DataTransfer.TryGetValue(TabFormat);
        if (string.IsNullOrEmpty(value)) return false;
        var parts = value.Split('\n', 4);
        if (parts.Length < 3 || parts[0] != kind) return false;
        if (_activeDrag is { } active && active.Kind == kind && parts[1] == Environment.ProcessId.ToString() && parts[2] == active.Token)
        {
            drag = active;
            return true;
        }
        // Cross-process drag of the same app kind carrying a payload (e.g. folder path / working directory).
        var payload = parts.Length >= 4 ? parts[3] : "";
        if (payload.Length == 0) return false;
        drag = new TabDrag(kind, null, null, payload);
        return true;
    }

    private static bool IsOverTabStrip(Window window, Panel strip, Point winPos)
    {
        var origin = strip.TranslatePoint(default, window);
        if (origin is not { } o) return false;
        // Generous ±14 px vertical band around the tab strip counts as "dock back into this tab bar".
        var rect = new Rect(0, Math.Max(0, o.Y - 14), window.Bounds.Width, strip.Bounds.Height + 28);
        return rect.Contains(winPos);
    }

    /// <summary>
    /// Lets <paramref name="window"/> take tabs of the same <paramref name="kind"/> dragged from its other windows
    /// (both same-process and cross-process). <paramref name="adopt"/> gets the drag and the strip index to insert at,
    /// moves the tab and returns true.
    /// </summary>
    public static void AcceptTabDrops(Window window, Panel strip, string kind, Func<TabDrag, int, bool> adopt)
    {
        DragDrop.SetAllowDrop(window, true);
        Border? targetPreview = null;

        void HideTargetPreview()
        {
            if (targetPreview is null) return;
            var layer = OverlayLayer.GetOverlayLayer(window);
            layer?.Children.Remove(targetPreview);
            targetPreview = null;
        }

        void ShowTargetPreview(Point winPos)
        {
            var layer = OverlayLayer.GetOverlayLayer(window);
            if (layer is null) return;
            if (targetPreview is null)
            {
                targetPreview = new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#EE1A1A22")),
                    BorderBrush = AccentTheme.Solid(),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 5),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "↘ Move tab here",
                        FontSize = 11,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = AccentTheme.Solid(),
                    },
                };
                layer.Children.Add(targetPreview);
            }
            Canvas.SetLeft(targetPreview, Math.Clamp(winPos.X - 36, 4, Math.Max(4, window.Bounds.Width - 160)));
            Canvas.SetTop(targetPreview, Math.Clamp(winPos.Y + 12, 4, Math.Max(4, window.Bounds.Height - 40)));
        }

        // handledEventsToo: content such as a terminal marks every drag event handled for its own file drops.
        window.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (!TryParseTransfer(e, kind, out var drag) || drag is null) return;
            var winPos = e.GetPosition(window);
            if (ReferenceEquals(drag.Source, window))
            {
                var overStrip = IsOverTabStrip(window, strip, winPos);
                drag.UpdateSourceGhost?.Invoke(winPos, overStrip ? "↩ Keep here" : "↗ New window");
                try { drag.UpdateLastScreen?.Invoke(window.PointToScreen(winPos)); } catch { }
                // Accept drop on own window so DropEvent fires and we can distinguish tab-strip cancel vs body tear-off.
                e.DragEffects = DragDropEffects.Move;
                e.Handled = true;
                return;
            }
            ShowTargetPreview(winPos);
            e.DragEffects = DragDropEffects.Move;
            e.Handled = true;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(DragDrop.DragLeaveEvent, (_, _) => HideTargetPreview(), RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            HideTargetPreview();
            if (!TryParseTransfer(e, kind, out var drag) || drag is null) return;
            var winPos = e.GetPosition(window);
            e.Handled = true;
            if (ReferenceEquals(drag.Source, window))
            {
                try { drag.UpdateLastScreen?.Invoke(window.PointToScreen(winPos)); } catch { }
                // Only cancel if dropped back onto its own tab strip; dropping over the window body tears off into a new window!
                if (IsOverTabStrip(window, strip, winPos))
                {
                    drag.Settled = true;
                    e.DragEffects = DragDropEffects.None;
                }
                else
                {
                    drag.Settled = false;
                    e.DragEffects = DragDropEffects.None;
                }
                return;
            }
            e.DragEffects = DragDropEffects.Move;
            var x = e.GetPosition(strip).X;
            var index = strip.Children.Count(child => child.Bounds.X + child.Bounds.Width / 2 < x);
            drag.Settled = adopt(drag, index);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>Publishes the cursor release point so the Voltrix compositor GPU-morphs the new window directly from the floating tab card.</summary>
    public static void PublishMorphSpawn(PixelPoint screen)
    {
        if (screen.X <= 0 && screen.Y <= 0) return;
        try
        {
            var rt = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (string.IsNullOrWhiteSpace(rt)) return;
            var path = Path.Combine(rt, "voltrix-morph-spawn");
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, $"{screen.X} {screen.Y}\n");
            File.Move(tmp, path, true);
        }
        catch { }
    }

    /// <summary>The Voltrix compositor performs the GPU morph from the floating tab release point; keep the window at its full target size on frame 1 so there is zero layout stutter.</summary>
    public static void AnimateWindowOpen(Window window) { }

    private static void AnimateNeighborSlide(Control neighbor, double fromOffsetX)
    {
        if (Math.Abs(fromOffsetX) < 1) return;
        // A transition, not an Animation: Avalonia animates Transform properties through TransformAnimator, which
        // needs a Visual target and throws InvalidCastException for a transform.
        var tt = new TranslateTransform(fromOffsetX, 0);
        neighbor.RenderTransform = tt;
        tt.Transitions = [new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut() }];
        Dispatcher.UIThread.Post(() => tt.X = 0, DispatcherPriority.Render);
        DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(neighbor.RenderTransform, tt)) neighbor.RenderTransform = null;
        }, TimeSpan.FromMilliseconds(200));
    }

    /// <param name="header">The tab header, a direct child of <paramref name="strip"/>.</param>
    /// <param name="strip">The horizontal panel that holds the headers.</param>
    /// <param name="moved">Called with (oldIndex, newIndex) whenever the header changes slot.</param>
    /// <param name="tornOff">Called with the screen position when the tab is torn off into a new window.</param>
    /// <param name="canTearOff">Optional predicate (e.g. <c>() => _tabs.Count >= 2</c>) controlling whether tear-off is allowed.</param>
    /// <param name="getLabel">Optional label provider for the floating tear-off preview card.</param>
    public static void Attach(
        Control header,
        Panel strip,
        Action<int, int> moved,
        Action<PixelPoint>? tornOff = null,
        Func<bool>? canTearOff = null,
        Func<string>? getLabel = null,
        string? dragKind = null,
        object? dragTab = null,
        Func<string?>? getPayload = null,
        Action? adoptedExternally = null)
    {
        Point? pressed = null;
        PointerPressedEventArgs? pressArgs = null;
        var grab = 0.0;
        var anchorX = 0.0;   // last pointer X while inside the strip
        var dragging = false;
        var isReordering = false;
        var fired = false;
        PixelPoint lastScreen = default;
        Border? ghost = null;
        TextBlock? ghostText = null;
        Border? ghostBadge = null;
        TextBlock? ghostBadgeText = null;
        ScaleTransform? ghostScale = null;
        TopLevel? hookedTop = null;
        var transform = new TranslateTransform();

        static string DragTabStateFile()
        {
            var rt = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (string.IsNullOrWhiteSpace(rt)) rt = Path.GetTempPath();
            return Path.Combine(rt, "voltrix-drag-tab.json");
        }

        static void PublishDragTab(string title, string badge)
        {
            try
            {
                var path = DragTabStateFile();
                var tmp = path + ".tmp";
                var json = System.Text.Json.JsonSerializer.Serialize(new { pid = Environment.ProcessId, title, badge });
                File.WriteAllText(tmp, json);
                File.Move(tmp, path, true);
            }
            catch { }
        }

        static void ClearDragTab()
        {
            try { File.Delete(DragTabStateFile()); } catch { }
        }

        static string? FindPointerFile()
        {
            try
            {
                var rt = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
                if (string.IsNullOrWhiteSpace(rt)) return null;
                foreach (var dir in Directory.GetDirectories(rt, "voltrix-frame-*"))
                {
                    var f = Path.Combine(dir, "overlay-pointer-0");
                    if (File.Exists(f)) return f;
                }
            }
            catch { }
            return null;
        }

        static bool TryReadGlobalCursor(string? path, out Point pt)
        {
            pt = default;
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                var text = File.ReadAllText(path).Trim();
                var sp = text.IndexOf(' ');
                if (sp <= 0) return false;
                if (double.TryParse(text.AsSpan(0, sp), System.Globalization.CultureInfo.InvariantCulture, out var x)
                    && double.TryParse(text.AsSpan(sp + 1), System.Globalization.CultureInfo.InvariantCulture, out var y))
                {
                    pt = new Point(x, y);
                    return true;
                }
            }
            catch { }
            return false;
        }

        bool CanTear() => tornOff is not null && (canTearOff is null || canTearOff());
        // A tab can always be dragged into another window; only opening a new window needs CanTear().
        bool CanDragOut() => (dragKind is not null && dragTab is not null) || CanTear();

        async void StartDragOut(PointerEventArgs currentEvent, Point startWinPos)
        {
            var pointer = currentEvent.Pointer;
            if (!currentEvent.GetCurrentPoint(header).Properties.IsLeftButtonPressed) { Finish(pointer); return; }
            if (_activeDrag is not null || pressArgs is not { } press || TopLevel.GetTopLevel(header) is not Window source) { Finish(pointer); return; }
            fired = true;
            UnhookWindow();
            transform.X = 0;
            transform.Y = 0;
            header.RenderTransform = null;
            header.ZIndex = 0;
            header.Opacity = 0.28;  // the tab is detached into the floating tab card while it travels
            if (pointer.Captured == header) pointer.Capture(null);
            // Publish the detached tab to VoltDsk's fullscreen overlay so the floating tab card glides smoothly across
            // the ENTIRE desktop (outside any app window, over empty desktop, and over other app windows).
            DismissGhost(launchBurst: false);
            var tabTitle = getLabel?.Invoke();
            if (string.IsNullOrWhiteSpace(tabTitle)) tabTitle = "Tab";
            var lastBadge = "↗ New window";
            PublishDragTab(tabTitle, lastBadge);
            var pointerFile = FindPointerFile();
            DispatcherTimer? cursorPoll = null;
            if (pointerFile is not null)
            {
                cursorPoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(32) };
                cursorPoll.Tick += (_, _) =>
                {
                    if (TryReadGlobalCursor(pointerFile, out var g))
                        lastScreen = new PixelPoint((int)Math.Round(g.X), (int)Math.Round(g.Y));
                };
                cursorPoll.Start();
            }
            var payload = getPayload?.Invoke() ?? "";
            var escaped = false;
            var orphaned = false;
            TabDrag? drag = null;
            drag = new TabDrag(dragKind ?? "", source, dragTab ?? header, payload)
            {
                UpdateSourceGhost = (_, badge) =>
                {
                    if (orphaned || escaped) return;
                    var b = badge ?? "↗ New window";
                    if (b != lastBadge) { lastBadge = b; PublishDragTab(tabTitle, b); }
                },
                UpdateLastScreen = pt => { if (pt.X != 0 || pt.Y != 0) lastScreen = pt; },
            };
            _activeDrag = drag;

            // On Wayland, if wl_data_device.start_drag is rejected (stale serial or released button), DoDragDropAsync
            // may never resolve. Receiving normal pointer/key/deactivation events proves no compositor DnD grab is active,
            // so immediately clear the overlay and restore the tab instead of leaving the floating card stuck.
            void CancelOrphanedDrag()
            {
                if (orphaned) return;
                orphaned = true;
                cursorPoll?.Stop();
                ClearDragTab();
                header.Opacity = 1;
                if (ReferenceEquals(_activeDrag, drag)) _activeDrag = null;
                pressed = null;
                pressArgs = null;
                dragging = false;
                fired = false;
            }

            void OnKey(object? sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    escaped = true;
                    e.Handled = true;
                    CancelOrphanedDrag();
                    return;
                }
                if (e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin))
                    CancelOrphanedDrag();
            }
            void OnDragPointerReleased(object? sender, PointerReleasedEventArgs e) => CancelOrphanedDrag();
            void OnDragPointerPressed(object? sender, PointerPressedEventArgs e) => CancelOrphanedDrag();
            void OnDragPointerMoved(object? sender, PointerEventArgs e)
            {
                if (!e.GetCurrentPoint(source).Properties.IsLeftButtonPressed)
                    CancelOrphanedDrag();
            }
            void OnDragDeactivated(object? sender, EventArgs e) => CancelOrphanedDrag();
            void OnDragClosed(object? sender, EventArgs e) => CancelOrphanedDrag();

            source.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: true);
            source.AddHandler(InputElement.PointerReleasedEvent, OnDragPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            source.AddHandler(InputElement.PointerPressedEvent, OnDragPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            source.AddHandler(InputElement.PointerMovedEvent, OnDragPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            source.Deactivated += OnDragDeactivated;
            source.Closed += OnDragClosed;
            var started = System.Diagnostics.Stopwatch.StartNew();
            DragDropEffects result = DragDropEffects.None;
            try
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.Create(TabFormat, $"{drag.Kind}\n{Environment.ProcessId}\n{drag.Token}\n{payload}"));
                result = await DragDrop.DoDragDropAsync(press, transfer, DragDropEffects.Move);
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
            {
                Console.Error.WriteLine($"TabReorder: the tab drag could not start: {error.Message}");
                started.Reset();
            }
            finally
            {
                cursorPoll?.Stop();
                ClearDragTab();
                source.RemoveHandler(InputElement.KeyDownEvent, OnKey);
                source.RemoveHandler(InputElement.PointerReleasedEvent, OnDragPointerReleased);
                source.RemoveHandler(InputElement.PointerPressedEvent, OnDragPointerPressed);
                source.RemoveHandler(InputElement.PointerMovedEvent, OnDragPointerMoved);
                source.Deactivated -= OnDragDeactivated;
                source.Closed -= OnDragClosed;
                if (ReferenceEquals(_activeDrag, drag)) _activeDrag = null;
                header.Opacity = 1;
                pressed = null;
                pressArgs = null;
                dragging = false;
                fired = false;
            }
            var refused = started.ElapsedMilliseconds < 150;
            var movedToOtherProcess = !drag.Settled && !orphaned && result == DragDropEffects.Move;
            var willTear = !drag.Settled && !movedToOtherProcess && !escaped && !orphaned && !refused && CanTear();
            DismissGhost(launchBurst: willTear);
            if (movedToOtherProcess) { adoptedExternally?.Invoke(); return; }
            if (willTear)
            {
                PublishMorphSpawn(lastScreen);
                tornOff!(lastScreen);
            }
        }

        static PixelPoint SafeScreen(Control control, Point point)
        {
            try { return control.IsAttachedToVisualTree() ? control.PointToScreen(point) : default; }
            catch { return default; }
        }

        void DismissGhost(bool launchBurst)
        {
            var g = ghost;
            var s = ghostScale;
            var owner = hookedTop ?? TopLevel.GetTopLevel(header);
            ghost = null;
            ghostText = null;
            ghostBadge = null;
            ghostBadgeText = null;
            ghostScale = null;
            if (g is null) return;

            var layer = owner is not null ? OverlayLayer.GetOverlayLayer(owner) : null;
            if (layer is null) return;

            var targetScale = launchBurst ? 1.12 : 0.88;
            g.Opacity = 0;
            if (s is not null) { s.ScaleX = targetScale; s.ScaleY = targetScale; }
            DispatcherTimer.RunOnce(() => layer.Children.Remove(g), TimeSpan.FromMilliseconds(launchBurst ? 170 : 130));
        }

        void UpdateGhost(TopLevel top, Point winPos, double progress, bool armed, string? badgeLabel = null)
        {
            var layer = OverlayLayer.GetOverlayLayer(top);
            if (layer is null) return;
            var label = getLabel?.Invoke();
            var title = string.IsNullOrWhiteSpace(label) ? "Tab" : label;
            var badgeText = badgeLabel ?? "↗ New window";
            if (ghost is null)
            {
                ghostText = new TextBlock
                {
                    FontSize = 12,
                    FontWeight = FontWeight.Medium,
                    Foreground = Brushes.White,
                    MaxWidth = 220,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Text = title,
                };
                ghostBadgeText = new TextBlock
                {
                    Text = badgeText,
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = AccentTheme.Solid(),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ghostBadge = new Border
                {
                    Background = AccentTheme.Solid(0x30),
                    BorderBrush = AccentTheme.Solid(0xAA),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    Opacity = 0,
                    Transitions = new Transitions
                    {
                        new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = new CubicEaseOut() },
                    },
                    Child = ghostBadgeText,
                };
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(ghostText);
                row.Children.Add(ghostBadge);

                ghostScale = new ScaleTransform(0.92, 0.92)
                {
                    Transitions = new Transitions
                    {
                        new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(120), Easing = new CubicEaseOut() },
                        new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(120), Easing = new CubicEaseOut() },
                    },
                };
                ghost = new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#EE1A1A22")),
                    BorderBrush = AccentTheme.Solid(0x88),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(11, 6),
                    BoxShadow = new BoxShadows(new BoxShadow { Blur = 20, Spread = 0, OffsetY = 8, Color = Color.Parse("#88000000") }),
                    IsHitTestVisible = false,
                    RenderTransformOrigin = RelativePoint.Center,
                    RenderTransform = ghostScale,
                    Opacity = 0.45,
                    Transitions = new Transitions
                    {
                        new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(110), Easing = new CubicEaseOut() },
                    },
                    Child = row,
                };
                layer.Children.Add(ghost);
            }
            else
            {
                if (ghostText is not null) ghostText.Text = title;
                if (ghostBadgeText is not null) ghostBadgeText.Text = badgeText;
            }

            var targetScale = armed ? 1.02 : 0.92 + 0.08 * progress;
            if (ghostScale is not null)
            {
                ghostScale.ScaleX = targetScale;
                ghostScale.ScaleY = targetScale;
            }
            ghost.Opacity = armed ? 0.98 : 0.45 + 0.45 * progress;
            ghost.BorderBrush = armed ? AccentTheme.Solid() : AccentTheme.Solid(0x66);
            if (ghostBadge is not null) ghostBadge.Opacity = armed ? 1.0 : 0.0;

            var maxLeft = Math.Max(4, top.Bounds.Width - 220);
            var maxTop = Math.Max(4, top.Bounds.Height - 40);
            Canvas.SetLeft(ghost, Math.Clamp(winPos.X - 36, 4, maxLeft));
            Canvas.SetTop(ghost, Math.Clamp(winPos.Y + 12, 4, maxTop));
        }

        void Finish(IPointer? pointer)
        {
            // Clear state BEFORE releasing capture so PointerCaptureLost becomes a no-op.
            pressed = null;
            dragging = false;
            DismissGhost(launchBurst: false);
            UnhookWindow();

            transform.X = 0;
            transform.Y = 0;
            header.RenderTransform = null;
            header.ZIndex = 0;
            header.Opacity = 1;
            if (pointer?.Captured == header) pointer.Capture(null);
            pressArgs = null;
        }

        void OnWindowPointerExited(object? sender, PointerEventArgs e)
        {
            // Leaving the window mid-drag is a drag out (to another window or the desktop), never an instant new window.
            if (pressed is null || fired || isReordering || !dragging || !CanDragOut()) return;
            if (!e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) { Finish(e.Pointer); return; }
            var top = hookedTop ?? TopLevel.GetTopLevel(header);
            StartDragOut(e, top is not null ? e.GetPosition(top) : default);
        }

        void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (pressed is null && !dragging) return;
            Finish(e.Pointer);
        }

        void OnWindowDeactivated(object? sender, EventArgs e)
        {
            if (pressed is null && !dragging) return;
            Finish(null);
        }

        void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || (pressed is null && !dragging)) return;
            e.Handled = true;
            Finish(null);
        }

        void HookWindow(TopLevel? top)
        {
            if (ReferenceEquals(hookedTop, top)) return;
            UnhookWindow();
            if (top is null) return;
            hookedTop = top;
            top.AddHandler(InputElement.PointerExitedEvent, OnWindowPointerExited, RoutingStrategies.Direct, handledEventsToo: true);
            top.AddHandler(InputElement.PointerReleasedEvent, OnWindowPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            top.AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
            if (top is Window w) w.Deactivated += OnWindowDeactivated;
        }

        void UnhookWindow()
        {
            if (hookedTop is null) return;
            hookedTop.RemoveHandler(InputElement.PointerExitedEvent, OnWindowPointerExited);
            hookedTop.RemoveHandler(InputElement.PointerReleasedEvent, OnWindowPointerReleased);
            hookedTop.RemoveHandler(InputElement.KeyDownEvent, OnWindowKeyDown);
            if (hookedTop is Window w) w.Deactivated -= OnWindowDeactivated;
            hookedTop = null;
        }

        header.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) return;
            if ((e.Source as Visual)?.FindAncestorOfType<Button>() is not null) return;
            pressed = e.GetPosition(strip);
            pressArgs = e;
            grab = pressed.Value.X - header.Bounds.X;
            anchorX = pressed.Value.X;
            fired = false;
            lastScreen = SafeScreen(header, e.GetPosition(header));
            HookWindow(TopLevel.GetTopLevel(header));
        };

        header.PointerMoved += (_, e) =>
        {
            if (pressed is not { } start || fired) return;
            if (!e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) { Finish(e.Pointer); return; }

            var position = e.GetPosition(strip);
            var screenNow = SafeScreen(header, e.GetPosition(header));
            if (screenNow.X != 0 || screenNow.Y != 0) lastScreen = screenNow;

            var top = hookedTop ?? TopLevel.GetTopLevel(header);
            var winPos = top is not null ? e.GetPosition(top) : default;

            if (!dragging)
            {
                var vertical = CanTear() && Math.Abs(position.Y - start.Y) >= Threshold;
                if (Math.Abs(position.X - start.X) < Threshold && !vertical) return;
                dragging = true;
                e.Pointer.Capture(header);
                // Re-check in case Capture synchronously triggered PointerExited / Finish.
                if (!dragging || fired || pressed is null) return;
                header.ZIndex = 10;
                header.Opacity = 0.88;
                header.RenderTransform = transform;
            }

            // Vertical distance outside the tab strip (up or down).
            var pullAbove = Math.Max(0.0, -position.Y);
            var pullBelow = Math.Max(0.0, position.Y - strip.Bounds.Height);
            var pullPx = Math.Max(pullAbove, pullBelow);
            // Only well past a side edge: the strip sits at the window's top edge, so "outside" alone tore tabs off.
            var outsideWindow = top is not null && (winPos.X < -DragOutDistance || winPos.X > top.Bounds.Width + DragOutDistance);
            // Steeper than ~30 degrees since leaving the strip is a pull-out; a shallower diagonal keeps reordering.
            if (pullPx == 0) anchorX = position.X;
            var pulledOut = pullPx >= 3 * DragOutDistance || pullPx >= DragOutDistance && pullPx >= 0.58 * Math.Abs(position.X - anchorX);

            // A deliberate pull well clear of the strip, or leaving the window, picks the tab up. Opening a new window
            // waits for the release (StartDragOut), so a wobbly sideways drag no longer tears a tab off.
            if (CanDragOut() && (outsideWindow || pulledOut))
            {
                e.Handled = true;
                StartDragOut(e, winPos);
                return;
            }

            if (CanDragOut() && pullPx >= PeelStart)
            {
                var progress = Math.Clamp(pullPx / DragOutDistance, 0.0, 1.0);
                header.Opacity = 0.88 - 0.55 * progress;
                if (top is not null) UpdateGhost(top, winPos, progress, false);
            }
            else
            {
                DismissGhost(launchBurst: false);
                header.Opacity = 0.88;
            }

            transform.Y = 0;

            var current = strip.Children.IndexOf(header);
            if (current < 0 || strip.Children.Count == 0)
            {
                Finish(e.Pointer);
                return;
            }

            var width = header.Bounds.Width;
            var maxLeft = Math.Max(0, strip.Bounds.Width - width);
            var left = Math.Clamp(position.X - grab, 0, Math.Max(maxLeft, 0));
            var center = left + width / 2;

            // The target slot is the number of other tabs whose centre lies left of the dragged tab's centre.
            var target = 0;
            foreach (var other in strip.Children)
                if (!ReferenceEquals(other, header) && other.Bounds.X + other.Bounds.Width / 2 < center) target++;
            target = Math.Clamp(target, 0, strip.Children.Count - 1);

            if (target != current && strip.Children is Avalonia.Collections.IAvaloniaList<Control> list)
            {
                var oldPositions = new Dictionary<Control, double>(strip.Children.Count);
                foreach (var child in strip.Children)
                    if (!ReferenceEquals(child, header)) oldPositions[child] = child.Bounds.X;

                isReordering = true;
                try
                {
                    list.Move(current, target);
                    strip.UpdateLayout();
                }
                finally
                {
                    isReordering = false;
                }

                // Keep the app's tab model in sync immediately on every slot swap.
                moved(current, target);

                foreach (var (child, oldX) in oldPositions)
                {
                    var delta = oldX - child.Bounds.X;
                    if (Math.Abs(delta) >= 1) AnimateNeighborSlide(child, delta);
                }
            }
            transform.X = left - header.Bounds.X;
            e.Handled = true;
        };

        header.PointerReleased += (_, e) =>
        {
            if (pressed is null && !dragging) return;
            Finish(e.Pointer);  // released inside the strip: a reorder (a drag out is finished by StartDragOut)
        };

        header.PointerCaptureLost += (_, _) =>
        {
            if (fired || isReordering) return;
            if (!dragging)
            {
                pressed = null;
                UnhookWindow();
                return;
            }
            // Losing capture (Wayland drops it when the pointer leaves the surface) ends a reorder; it never opens a
            // window by itself any more.
            Dispatcher.UIThread.Post(() =>
            {
                if (dragging && !fired && !isReordering) Finish(null);
            }, DispatcherPriority.Input);
        };

        header.DetachedFromVisualTree += (_, _) =>
        {
            if (isReordering) return;
            DismissGhost(launchBurst: false);
            UnhookWindow();
            pressed = null;
            dragging = false;
        };
    }
}
