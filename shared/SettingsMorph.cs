using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Voltrix.Shared;

/// <summary>
/// Horizone IDEWindow-style Settings Page morph controller: collapses sidebar/rail columns,
/// fades the workspace and header menus out, and scales/slides the Settings shell host in
/// using RequestAnimationFrame cubic ease-out (260 ms).
/// </summary>
internal sealed class SettingsMorph
{
    public const int MorphMs = 260;

    private sealed class AnimState { public bool Cancelled; }

    private readonly Window _owner;
    private readonly Control _shellHost;
    private readonly Control[] _fadeOutTargets;
    private readonly ColumnDefinition[] _collapseColumns;
    private readonly Control[] _headerHideTargets;
    private readonly Control[] _headerShowTargets;
    private readonly Button? _settingsButton;
    private readonly Action? _onOpen;
    private readonly Action? _onClose;

    private readonly Dictionary<object, AnimState> _animations = new();
    private bool _closing;
    private double[]? _snappedWidths;
    private double[]? _snappedMins;
    private int _token;

    public bool IsOpen => _shellHost.IsVisible && !_closing;

    public SettingsMorph(
        Window owner,
        Control shellHost,
        Control[] fadeOutTargets,
        ColumnDefinition[]? collapseColumns = null,
        Control[]? headerHideTargets = null,
        Control[]? headerShowTargets = null,
        Button? settingsButton = null,
        Button? backButton = null,
        Action? onOpen = null,
        Action? onClose = null,
        bool registerHotkeys = true)
    {
        _owner = owner;
        _shellHost = shellHost;
        _fadeOutTargets = fadeOutTargets;
        _collapseColumns = collapseColumns ?? [];
        _headerHideTargets = headerHideTargets ?? [];
        _headerShowTargets = headerShowTargets ?? [];
        _settingsButton = settingsButton;
        _onOpen = onOpen;
        _onClose = onClose;

        EnsureRenderTransform();

        if (settingsButton is not null)
            settingsButton.Click += (_, _) => Toggle();
        if (backButton is not null)
            backButton.Click += (_, _) => Close();

        if (registerHotkeys)
        {
            owner.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.OemComma)
                {
                    Toggle();
                    e.Handled = true;
                    return;
                }
                if (IsOpen && e.Key == Key.Escape)
                {
                    Close();
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
        }
    }

    public void Toggle()
    {
        if (IsOpen) Close();
        else Open();
    }

    public void Open()
    {
        _onOpen?.Invoke();
        if (_shellHost.IsVisible && !_closing) return;
        var wasClosing = _closing;
        _closing = false;

        ColumnsEnter();
        HeaderMorph(true);
        _shellHost.IsVisible = true;

        var from = wasClosing ? _shellHost.Opacity : 0;
        Animate("shellF", from, 1, v => _shellHost.Opacity = v, null, 200, wasClosing ? 0 : 60);
        Animate("shell", wasClosing ? 1 - from : 0, 1, v =>
        {
            SetShellOffset(24 * (1 - v));
            SetShellScale(0.97 + 0.03 * v);
        }, null, MorphMs);
    }

    public void Close()
    {
        if (!_shellHost.IsVisible || _closing) return;
        _closing = true;
        _onClose?.Invoke();

        Animate("shellF", _shellHost.Opacity, 0, v => _shellHost.Opacity = v, () =>
        {
            _shellHost.IsVisible = false;
            _closing = false;
        }, 140);
        Animate("shell", 1, 0, v =>
        {
            SetShellOffset(24 * (1 - v));
            SetShellScale(0.97 + 0.03 * v);
        }, null, MorphMs);

        ColumnsExit();
        HeaderMorph(false);
    }

    private void HeaderMorph(bool on)
    {
        CancelAnimations("tb");
        if (_settingsButton is not null)
            _settingsButton.Tag = on ? "Active" : null;

        if (on)
        {
            foreach (var c in _headerShowTargets) c.IsVisible = true;
            Animate("tb", 0, 1, v =>
            {
                foreach (var c in _headerHideTargets) c.Opacity = 1 - v;
                foreach (var c in _headerShowTargets) c.Opacity = v;
            }, () =>
            {
                foreach (var c in _headerHideTargets) c.IsVisible = false;
            }, 200);
        }
        else
        {
            foreach (var c in _headerHideTargets) c.IsVisible = true;
            Animate("tb", 0, 1, v =>
            {
                foreach (var c in _headerHideTargets) c.Opacity = v;
                foreach (var c in _headerShowTargets) c.Opacity = 1 - v;
            }, () =>
            {
                foreach (var c in _headerShowTargets) c.IsVisible = false;
            }, 200);
        }
    }

    private void ColumnsEnter()
    {
        ++_token;
        CancelAnimations("s:");
        if (_collapseColumns.Length > 0 && _snappedWidths is null)
        {
            _snappedWidths = _collapseColumns.Select(c => c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth).ToArray();
            _snappedMins = _collapseColumns.Select(c => c.MinWidth).ToArray();
            foreach (var col in _collapseColumns) col.MinWidth = 0;
        }
        foreach (var t in _fadeOutTargets) t.IsHitTestVisible = false;
        for (var i = 0; i < _collapseColumns.Length; i++)
        {
            var col = _collapseColumns[i];
            var start = col.Width.IsAbsolute ? col.Width.Value : col.ActualWidth;
            Animate("s:c" + i, start, 0, v => col.Width = new GridLength(v), null, MorphMs);
        }
        Animate("s:main", _fadeOutTargets.Length > 0 ? _fadeOutTargets[0].Opacity : 1, 0, v =>
        {
            foreach (var t in _fadeOutTargets) t.Opacity = v;
        }, null, 150);
    }

    private void ColumnsExit()
    {
        var token = ++_token;
        CancelAnimations("s:");
        var snap = _snappedWidths;
        var mins = _snappedMins;
        if (snap is not null)
        {
            for (var i = 0; i < _collapseColumns.Length; i++)
            {
                var col = _collapseColumns[i];
                var start = col.Width.IsAbsolute ? col.Width.Value : col.ActualWidth;
                Animate("s:c" + i, start, snap[i], v => col.Width = new GridLength(v), null, MorphMs);
            }
        }
        Animate("s:main", _fadeOutTargets.Length > 0 ? _fadeOutTargets[0].Opacity : 0, 1, v =>
        {
            foreach (var t in _fadeOutTargets) t.Opacity = v;
        }, null, 200, 60);

        DispatcherTimer.RunOnce(() =>
        {
            if (token != _token) return;
            CancelAnimations("s:");
            if (snap is not null)
            {
                for (var i = 0; i < _collapseColumns.Length; i++)
                {
                    _collapseColumns[i].Width = new GridLength(snap[i]);
                    if (mins is not null) _collapseColumns[i].MinWidth = mins[i];
                }
            }
            foreach (var t in _fadeOutTargets)
            {
                t.Opacity = 1;
                t.IsHitTestVisible = true;
            }
            _snappedWidths = null;
            _snappedMins = null;
        }, TimeSpan.FromMilliseconds(MorphMs + 20));
    }

    private void EnsureRenderTransform()
    {
        _shellHost.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        if (_shellHost.RenderTransform is not TransformGroup g || g.Children.Count < 2
            || g.Children[0] is not ScaleTransform || g.Children[1] is not TranslateTransform)
        {
            var tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform(0.97, 0.97));
            tg.Children.Add(new TranslateTransform(0, 24));
            _shellHost.RenderTransform = tg;
        }
    }

    private void SetShellOffset(double y)
    {
        if (_shellHost.RenderTransform is TransformGroup g && g.Children[1] is TranslateTransform t) t.Y = y;
    }

    private void SetShellScale(double k)
    {
        if (_shellHost.RenderTransform is TransformGroup g && g.Children[0] is ScaleTransform sc)
        {
            sc.ScaleX = k;
            sc.ScaleY = k;
        }
    }

    private void Animate(object key, double from, double to, Action<double> apply, Action? done = null, int ms = MorphMs, int delayMs = 0)
    {
        if (_animations.Remove(key, out var old)) old.Cancelled = true;
        if (delayMs <= 0 && (ms <= 0 || Math.Abs(from - to) < 0.001))
        {
            apply(to);
            done?.Invoke();
            return;
        }
        var state = new AnimState();
        _animations[key] = state;
        var clock = Stopwatch.StartNew();
        void Frame(TimeSpan _)
        {
            if (state.Cancelled) return;
            var elapsed = clock.Elapsed.TotalMilliseconds - delayMs;
            if (elapsed < 0) { _owner.RequestAnimationFrame(Frame); return; }
            var t = ms <= 0 ? 1 : Math.Min(1, elapsed / ms);
            apply(from + (to - from) * (1 - Math.Pow(1 - t, 3)));
            if (t < 1) { _owner.RequestAnimationFrame(Frame); return; }
            if (_animations.TryGetValue(key, out var current) && ReferenceEquals(current, state)) _animations.Remove(key);
            done?.Invoke();
        }
        _owner.RequestAnimationFrame(Frame);
    }

    private void CancelAnimations(string prefix)
    {
        foreach (var k in _animations.Keys.Where(k => k is string str && str.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _animations[k].Cancelled = true;
            _animations.Remove(k);
        }
    }

    // ---- Shared Settings Page UI builder ---------------------------------------------------------

    public static IBrush ResolveBrush(string[] keys, IBrush fallback)
    {
        var app = Application.Current;
        if (app is null) return fallback;
        foreach (var key in keys)
        {
            if (app.TryFindResource(key, app.ActualThemeVariant, out var res) && res is IBrush brush)
                return brush;
        }
        return fallback;
    }

    public static Control BuildCategoryPage(
        (string Name, Action<StackPanel> Populate)[] categories,
        string activeCategory,
        Action<string> onSelectCategory)
    {
        var panelBrush = ResolveBrush(["VoltPanelBrush", "ThemeHeaderBackgroundBrush", "XcuTabBarBgBrush", "PanelBrush"], Brushes.Transparent);
        var surfaceBrush = ResolveBrush(["VoltSubtleBrush", "T_232528", "XcuToastBgBrush", "SurfaceBrush"], Brushes.Transparent);
        var borderBrush = ResolveBrush(["VoltBorderBrush", "ThemeBorderBrush", "XcuTabBarBorderBrush", "BorderBrush"], Brushes.Gray);
        var textBrush = ResolveBrush(["VoltTextBrush", "T_E0E0E0", "XcuToastFgBrush", "TextBrush"], Brushes.White);
        var mutedBrush = ResolveBrush(["VoltSubtextBrush", "T_9DA1A6", "MutedBrush"], Brushes.Gray);
        var accentBrush = ResolveBrush(["AccentBrush", "T_FFC94A"], Brushes.Gold);

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("210,*") };

        var rail = new Border
        {
            Background = panelBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(12, 16)
        };
        var railStack = new StackPanel { Spacing = 4 };
        foreach (var (name, _) in categories)
        {
            var active = name == activeCategory;
            var btn = new Button
            {
                Content = name,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8),
                CornerRadius = new CornerRadius(8),
                Background = active ? surfaceBrush : Brushes.Transparent,
                BorderBrush = active ? accentBrush : Brushes.Transparent,
                BorderThickness = new Thickness(active ? 1 : 0),
                Foreground = active ? textBrush : mutedBrush,
                FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
                FontSize = 13,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            var captured = name;
            btn.Click += (_, _) => onSelectCategory(captured);
            railStack.Children.Add(btn);
        }
        rail.Child = railStack;
        Grid.SetColumn(rail, 0);
        layout.Children.Add(rail);

        var contentStack = new StackPanel { Spacing = 12, MaxWidth = 680, Margin = new Thickness(32, 24) };
        contentStack.Children.Add(new TextBlock
        {
            Text = activeCategory,
            FontSize = 22,
            FontWeight = FontWeight.SemiBold,
            Foreground = textBrush,
            Margin = new Thickness(0, 0, 0, 6)
        });

        var match = categories.FirstOrDefault(c => c.Name == activeCategory);
        (match.Populate ?? categories[0].Populate)(contentStack);

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = contentStack
        };
        Grid.SetColumn(scroller, 1);
        layout.Children.Add(scroller);
        return layout;
    }

    public static Border Card(string title, string? subtitle, Control control)
    {
        var surfaceBrush = ResolveBrush(["VoltSubtleBrush", "T_232528", "XcuToastBgBrush", "SurfaceBrush"], Brushes.Transparent);
        var borderBrush = ResolveBrush(["VoltBorderBrush", "ThemeBorderBrush", "XcuTabBarBorderBrush", "BorderBrush"], Brushes.Gray);
        var textBrush = ResolveBrush(["VoltTextBrush", "T_E0E0E0", "XcuToastFgBrush", "TextBrush"], Brushes.White);
        var mutedBrush = ResolveBrush(["VoltSubtextBrush", "T_9DA1A6", "MutedBrush"], Brushes.Gray);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 16,
            RowSpacing = 0
        };
        var labels = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.Medium, Foreground = textBrush, TextWrapping = TextWrapping.WrapWithOverflow });
        if (!string.IsNullOrEmpty(subtitle))
            labels.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = mutedBrush, TextWrapping = TextWrapping.WrapWithOverflow });
        Grid.SetRow(labels, 0);
        Grid.SetColumn(labels, 0);
        Grid.SetRow(control, 0);
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(labels);
        grid.Children.Add(control);

        var stacked = false;
        void UpdateLayout(double width)
        {
            if (width <= 0) return;
            if (!control.IsMeasureValid) control.Measure(Size.Infinity);
            var controlWidth = Math.Max(control.DesiredSize.Width, control.MinWidth);
            var shouldStack = width < 180 + grid.ColumnSpacing + controlWidth;
            if (shouldStack == stacked) return;
            stacked = shouldStack;
            if (stacked)
            {
                Grid.SetColumnSpan(labels, 2);
                Grid.SetRow(control, 1);
                Grid.SetColumn(control, 0);
                Grid.SetColumnSpan(control, 2);
                grid.RowSpacing = 10;
            }
            else
            {
                Grid.SetColumnSpan(labels, 1);
                Grid.SetRow(control, 0);
                Grid.SetColumn(control, 1);
                Grid.SetColumnSpan(control, 1);
                grid.RowSpacing = 0;
            }
        }

        grid.SizeChanged += (_, e) => UpdateLayout(e.NewSize.Width);
        control.SizeChanged += (_, _) => UpdateLayout(grid.Bounds.Width);
        return new Border
        {
            Background = surfaceBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 13),
            Child = grid
        };
    }
}
