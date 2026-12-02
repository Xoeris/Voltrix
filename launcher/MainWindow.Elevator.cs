using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace VoltDsk;

/// <summary>
/// ElevatorMenu for the Dock, MiniDock and FavDock (see ElevatorMenu.cs). Each row keeps the full list of its apps and shows one page of it,
/// sized by the row's width, with the elevator button in the middle. The mouse wheel over a row, a click on the button, or a hold on it that
/// opens the radial picker change the page. A row whose apps all fit shows no button and behaves as before.
/// </summary>
public partial class MainWindow
{
    private const string DockKey = "dock", MiniKey = "mini", FavKey = "fav";
    private IReadOnlyList<DesktopApp> _dockAll = [], _miniAll = [], _favAll = [];
    private int _dockPage, _miniPage, _favPage;
    private readonly Dictionary<string, int> _elevatorGen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _elevatorPendingPage = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DispatcherTimer> _elevatorTimers = new(StringComparer.Ordinal);
    private bool _elevatorWheelWired, _elevatorPickerOpen;
    private string _elevatorKey = DockKey;
    private ElevatorButton? _elevatorSource;
    private long _elevatorWheelAt;

    private void WireElevator()
    {
        if (_elevatorWheelWired) return;
        _elevatorWheelWired = true;
        foreach (var (panel, key) in new (Control Panel, string Key)[] { (DockPanel, DockKey), (MiniDock, MiniKey), (FavDock, FavKey) })
        {
            var rowKey = key;
            panel.ClipToBounds = true;
            panel.AddHandler(InputElement.PointerWheelChangedEvent, (object? _, PointerWheelEventArgs e) =>
            {
                if (PageCount(rowKey) <= 1) return;       // nothing to page: the wheel keeps its old meaning (the Dock still scrolls)
                e.Handled = true;
                var now = Environment.TickCount64;
                var delta = Math.Abs(e.Delta.Y) >= Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
                if (now - _elevatorWheelAt < 90 || Math.Abs(delta) < 0.01) return;   // a touchpad sends a stream of small steps
                _elevatorWheelAt = now;
                ElevatorMove(rowKey, delta < 0 ? +1 : -1);   // wheel down = next layer, like a swipe down in XIME
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
    }

    private double DockRowWidth() => DockPanel.Width - 12 * 2 - 18 * 2 - 4;
    private double MiniRowWidth() => MiniDock.Width - 12 * 2 - 4;

    /// <summary>The FavDock grows with its icons, up to the free space to the right of the Dock; beyond that it pages.</summary>
    private double FavRowWidth()
    {
        var rail = DesktopRoot.ColumnDefinitions[0].Width.Value;
        var area = DesktopRoot.Bounds.Width - rail;
        if (area <= 0) return 252 - 28;
        var dockRight = (area + DockPanel.Width) / 2;
        return Math.Max(252, area - dockRight - 24) - 28;
    }

    private double RowWidth(string key) => key == MiniKey ? MiniRowWidth() : key == FavKey ? FavRowWidth() : DockRowWidth();
    /// <summary>(icons that fit on one page, icons per page when paged). MiniDock and FavDock each show at most 4 icons per page with the
    /// Elevator Menu always centered between them (paging when > 4 apps). Dock reserves the center slot for the always-visible Elevator Menu
    /// with an even number of app slots split equally left and right.</summary>
    private (int Fit, int Size) Slots(string key)
    {
        if (key == MiniKey || key == FavKey) return (4, 4);
        var capacity = ElevatorPager.Capacity(RowWidth(key), 3);
        var perPage = Math.Max(2, ((capacity - 1) / 2) * 2);
        return (perPage, perPage);
    }

    private IReadOnlyList<DesktopApp> AllOf(string key) => key == MiniKey ? _miniAll : key == FavKey ? _favAll : _dockAll;
    private int PageCount(string key) { var (fit, size) = Slots(key); return ElevatorPager.PageCount(AllOf(key).Count, fit, size); }

    private ref int PageOf(string key)
    {
        if (key == MiniKey) return ref _miniPage;
        if (key == FavKey) return ref _favPage;
        return ref _dockPage;
    }

    private ItemsControl ListOf(string key) => key == MiniKey ? MiniDockAppsList : key == FavKey ? FavDockAppsList : DockAppsList;

    /// <summary>Shows the current page of a row (called whenever its apps change, and after a page change).</summary>
    private void ApplyElevator(string key)
    {
        WireElevator();
        ref var page = ref PageOf(key);
        var (fit, size) = Slots(key);
        var items = ElevatorPager.Layout(AllOf(key), fit, size, ref page, (current, total) => DesktopApp.Elevator(key, current, total), () => DesktopApp.Spacer(key));
        ListOf(key).ItemsSource = new ObservableCollection<DesktopApp>(items);
    }

    private void SetDockApps(IReadOnlyList<DesktopApp> apps) { _dockAll = apps; ApplyElevator(DockKey); }
    private void SetMiniDockApps(IReadOnlyList<DesktopApp> apps) { _miniAll = apps; ApplyElevator(MiniKey); }
    private void SetFavDockApps(IReadOnlyList<DesktopApp> apps) { _favAll = apps; ApplyElevator(FavKey); }

    /// <summary>Moves a row to another layer with Android XIME's transition: app icons slide out/in while the ElevatorButton stays fixed
    /// so its independent up/down arrow animation is clearly visible. Interruptible on rapid scroll: stale timers/posts are cancelled via
    /// a per-row generation counter and rapid steps commit immediately from the pending target page.</summary>
    private void ElevatorMove(string key, int value, bool absolute = false)
    {
        var pages = PageCount(key);
        if (pages <= 1) return;

        var wasInFlight = _elevatorTimers.TryGetValue(key, out var prevTimer);
        if (wasInFlight)
        {
            prevTimer!.Stop();
            _elevatorTimers.Remove(key);
        }

        var current = wasInFlight && _elevatorPendingPage.TryGetValue(key, out var pending) ? pending : PageOf(key);
        var target = absolute ? value : current + value;
        target = ((target % pages) + pages) % pages;
        if (target == current && !wasInFlight) return;

        var gen = _elevatorGen.TryGetValue(key, out var g) ? g + 1 : 1;
        _elevatorGen[key] = gen;
        _elevatorPendingPage[key] = target;

        var dir = absolute ? (target > current ? 1 : -1) : (value >= 0 ? 1 : -1);
        ElevatorButton.BeginArrowTransition(key, current, target, pages);
        var list = ListOf(key);

        void CommitAndEnter()
        {
            if (!_elevatorGen.TryGetValue(key, out var curGen) || curGen != gen) return;
            _elevatorTimers.Remove(key);
            _elevatorPendingPage.Remove(key);
            PageOf(key) = target;
            ApplyElevator(key);

            Dispatcher.UIThread.Post(() =>
            {
                if (!_elevatorGen.TryGetValue(key, out var loadedGen) || loadedGen != gen) return;
                var enterY = dir > 0 ? 20.0 : -20.0;
                var animating = new List<(Control Container, Avalonia.Media.TranslateTransform Transform)>();
                foreach (var container in list.GetRealizedContainers())
                {
                    if (container.DataContext is DesktopApp { IsElevator: true }) continue;
                    var tt = new Avalonia.Media.TranslateTransform(0, enterY);
                    container.Transitions = null;
                    container.RenderTransform = tt;
                    container.Opacity = 0;
                    animating.Add((container, tt));
                }

                Dispatcher.UIThread.Post(() =>
                {
                    if (!_elevatorGen.TryGetValue(key, out var renderGen) || renderGen != gen) return;
                    foreach (var (container, tt) in animating)
                    {
                        tt.Transitions = new Avalonia.Animation.Transitions
                        {
                            new Avalonia.Animation.DoubleTransition
                            {
                                Property = Avalonia.Media.TranslateTransform.YProperty,
                                Duration = TimeSpan.FromMilliseconds(240),
                                Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                            }
                        };
                        container.Transitions = new Avalonia.Animation.Transitions
                        {
                            new Avalonia.Animation.DoubleTransition
                            {
                                Property = OpacityProperty,
                                Duration = TimeSpan.FromMilliseconds(200),
                                Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                            }
                        };
                        tt.Y = 0;
                        container.Opacity = 1;
                    }
                }, DispatcherPriority.Render);
            }, DispatcherPriority.Loaded);
        }

        // When spamming scroll while a previous exit is still running, swap immediately so icons never get stuck invisible or out of sync.
        if (wasInFlight)
        {
            CommitAndEnter();
            return;
        }

        // Kick any realized ElevatorButton immediately so its 300ms arrow glide begins on frame 0 while icons exit.
        foreach (var container in list.GetRealizedContainers())
        {
            if (container.DataContext is DesktopApp { IsElevator: true })
            {
                container.InvalidateVisual();
                continue;
            }
            var tt = container.RenderTransform as Avalonia.Media.TranslateTransform ?? new Avalonia.Media.TranslateTransform(0, 0);
            tt.Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.DoubleTransition
                {
                    Property = Avalonia.Media.TranslateTransform.YProperty,
                    Duration = TimeSpan.FromMilliseconds(120),
                    Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                }
            };
            container.RenderTransform = tt;
            container.Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.DoubleTransition
                {
                    Property = OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(120),
                    Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                }
            };
            tt.Y = dir > 0 ? -20 : 20;
            container.Opacity = 0;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            CommitAndEnter();
        };
        _elevatorTimers[key] = timer;
        timer.Start();
    }

    private static string KeyOf(ElevatorButton button) =>
        button.Tag is string id && id.StartsWith(ElevatorPager.IdPrefix, StringComparison.Ordinal) ? id[ElevatorPager.IdPrefix.Length..] : DockKey;

    private void Elevator_Step(ElevatorButton button, int direction) => ElevatorMove(KeyOf(button), direction);

    private void Elevator_HoldStarted(ElevatorButton button)
    {
        var key = KeyOf(button);
        var pages = PageCount(key);
        if (pages < 2) return;
        _elevatorKey = key;
        _elevatorSource = button;
        _elevatorPickerOpen = true;
        ElevatorPickerView.Open(pages, PageOf(key));
        var middle = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), ElevatorPickerHost) ?? new Point(ElevatorPickerHost.Bounds.Width / 2, ElevatorPickerHost.Bounds.Height - 100);
        // The picker opens above the button (its arc points up); keep it fully on screen.
        var centreX = Math.Clamp(middle.X, ElevatorPicker.Extent / 2 + 8, Math.Max(ElevatorPicker.Extent / 2 + 8, ElevatorPickerHost.Bounds.Width - ElevatorPicker.Extent / 2 - 8));
        var centreY = Math.Max(ElevatorPicker.Extent / 2 + 8, middle.Y - 20);
        Canvas.SetLeft(ElevatorPickerView, centreX - ElevatorPicker.Extent / 2);
        Canvas.SetTop(ElevatorPickerView, centreY - ElevatorPicker.Extent / 2);
        ElevatorPickerHost.IsVisible = true;
        ElevatorPickerHost.Opacity = 1;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
    }

    private void Elevator_HoldMoved(ElevatorButton button, Point position)
    {
        if (!_elevatorPickerOpen) return;
        if (button.TranslatePoint(position, ElevatorPickerView) is { } inPicker) ElevatorPickerView.Pointer(inPicker);
    }

    private void Elevator_HoldEnded(ElevatorButton button)
    {
        if (!_elevatorPickerOpen) return;
        var key = _elevatorKey;
        var result = ElevatorPickerView.Result;
        _elevatorPickerOpen = false;
        _elevatorSource = null;
        ElevatorPickerView.Close();
        ElevatorPickerHost.Opacity = 0;
        DispatcherTimer.RunOnce(() =>
        {
            if (_elevatorPickerOpen) return;
            ElevatorPickerHost.IsVisible = false;
            _overlayRegionSignature = "";
            PublishOverlayRegions();
        }, TimeSpan.FromMilliseconds(200));
        ElevatorMove(key, result, absolute: true);
    }
}
