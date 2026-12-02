using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Voltrix.Shared;

/// <summary>Result of a Voltrix exit confirmation dialog.</summary>
public enum ExitConfirmResult
{
    Cancel,
    Confirm,
    Secondary,
}

/// <summary>
/// Voltrix-styled modal exit confirmation dialog rendered cleanly on the window's OverlayLayer
/// (works identically on Wayland and XWayland without child-window placement flicker).
/// Supports 2-button (Cancel / Exit) and 3-button (Save & Exit / Discard / Cancel) flows,
/// smooth fade/scale animation, Escape/Enter shortcuts, and re-entrancy protection.
/// </summary>
public static class ExitConfirmDialog
{
    private static readonly HashSet<Window> ActiveWindows = [];

    private static string SuppressConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".config", "voltrix", "exit-confirm-suppress.json");

    private static string BuildSuppressKey(string title) =>
        $"{AppDomain.CurrentDomain.FriendlyName}::{title}";

    public static bool IsSuppressed(string title)
    {
        try
        {
            var path = SuppressConfigPath;
            if (!File.Exists(path)) return false;
            var keys = JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(path));
            return keys is not null && keys.Contains(BuildSuppressKey(title));
        }
        catch { return false; }
    }

    private static void SaveSuppressed(string title)
    {
        try
        {
            var path = SuppressConfigPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            HashSet<string> keys = [];
            if (File.Exists(path))
            {
                try { keys = JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(path)) ?? []; }
                catch { keys = []; }
            }
            if (keys.Add(BuildSuppressKey(title)))
            {
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(keys, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, path, overwrite: true);
            }
        }
        catch { }
    }

    /// <summary>Returns true if an exit confirmation dialog is currently displayed in <paramref name="owner"/>.</summary>
    public static bool IsOpen(Window owner) => ActiveWindows.Contains(owner);

    /// <summary>Shows a 2-button exit confirmation dialog and returns true if the user confirmed exit.</summary>
    public static async Task<bool> ConfirmAsync(
        Window owner,
        string title,
        string message,
        string confirmLabel = "Exit",
        string cancelLabel = "Cancel",
        bool destructive = true)
    {
        var result = await ShowAsync(owner, title, message, confirmLabel, cancelLabel, secondaryLabel: null, destructive: destructive);
        return result == ExitConfirmResult.Confirm;
    }

    /// <summary>
    /// Shows a 2- or 3-button exit confirmation dialog:
    ///   • Primary (<paramref name="confirmLabel"/>) → <see cref="ExitConfirmResult.Confirm"/>
    ///   • Optional secondary (<paramref name="secondaryLabel"/>) → <see cref="ExitConfirmResult.Secondary"/>
    ///   • Cancel (<paramref name="cancelLabel"/> / Escape / backdrop click) → <see cref="ExitConfirmResult.Cancel"/>
    /// </summary>
    public static Task<ExitConfirmResult> ShowAsync(
        Window owner,
        string title,
        string message,
        string confirmLabel = "Exit",
        string cancelLabel = "Cancel",
        string? secondaryLabel = null,
        bool destructive = true)
    {
        if (IsSuppressed(title))
            return Task.FromResult(ExitConfirmResult.Confirm);

        if (!ActiveWindows.Add(owner))
            return Task.FromResult(ExitConfirmResult.Cancel);

        var layer = OverlayLayer.GetOverlayLayer(owner);
        if (layer is null)
        {
            ActiveWindows.Remove(owner);
            return Task.FromResult(ExitConfirmResult.Confirm);
        }

        var tcs = new TaskCompletionSource<ExitConfirmResult>();
        var isLight = AccentTheme.IsLight;
        var surfaceBg = new SolidColorBrush(Color.Parse(isLight ? "#F6F6FA" : "#1C1C22"));
        var borderBrush = new SolidColorBrush(Color.Parse(isLight ? "#D0D0DA" : "#32323D"));
        var titleFg = new SolidColorBrush(Color.Parse(isLight ? "#14141A" : "#F2F2F7"));
        var bodyFg = new SolidColorBrush(Color.Parse(isLight ? "#4A4A58" : "#A6A6B6"));
        var cancelBg = new SolidColorBrush(Color.Parse(isLight ? "#E4E4EC" : "#2A2A34"));
        var cancelFg = new SolidColorBrush(Color.Parse(isLight ? "#1C1C24" : "#E4E4EE"));
        IBrush primaryBg = destructive ? new SolidColorBrush(Color.Parse("#D94242")) : AccentTheme.Solid();
        IBrush primaryFg = destructive ? Brushes.White : new SolidColorBrush(Color.Parse("#141418"));

        var scale = new ScaleTransform(0.94, 0.94);

        Button MakeButton(string text, IBrush bg, IBrush fg, IBrush? border = null) => new()
        {
            Content = text,
            MinWidth = 96,
            Padding = new Thickness(16, 8),
            CornerRadius = new CornerRadius(8),
            Background = bg,
            Foreground = fg,
            BorderBrush = border ?? Brushes.Transparent,
            BorderThickness = new Thickness(border is null ? 0 : 1),
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };

        var cancelBtn = MakeButton(cancelLabel, cancelBg, cancelFg, borderBrush);
        var confirmBtn = MakeButton(confirmLabel, primaryBg, primaryFg);
        Button? secondaryBtn = secondaryLabel is { Length: > 0 }
            ? MakeButton(secondaryLabel, AccentTheme.Solid(0x28), AccentTheme.Solid(), AccentTheme.Solid(0x88))
            : null;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 6, 0, 0),
        };
        buttons.Children.Add(cancelBtn);
        if (secondaryBtn is not null) buttons.Children.Add(secondaryBtn);
        buttons.Children.Add(confirmBtn);

        var dontShowAgain = new CheckBox
        {
            Content = "Don't show this again",
            FontSize = 12.5,
            Foreground = bodyFg,
            Margin = new Thickness(0, 2, 0, 0),
        };

        var card = new Border
        {
            Width = 440,
            MaxWidth = 520,
            Padding = new Thickness(24),
            CornerRadius = new CornerRadius(14),
            Background = surfaceBg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 32, Spread = 0, OffsetY = 12, Color = Color.Parse("#A0000000") }),
            RenderTransformOrigin = RelativePoint.Center,
            RenderTransform = scale,
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = titleFg, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = message, FontSize = 13, Foreground = bodyFg, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
                    dontShowAgain,
                    buttons,
                },
            },
        };

        var backdrop = new Grid
        {
            Background = new SolidColorBrush(Color.Parse("#A8000000")),
            Opacity = 0,
            Width = owner.Bounds.Width,
            Height = owner.Bounds.Height,
            ZIndex = 1000,
        };
        backdrop.Children.Add(card);

        void SyncSize(object? _, SizeChangedEventArgs __)
        {
            backdrop.Width = owner.Bounds.Width;
            backdrop.Height = owner.Bounds.Height;
        }

        var completed = false;
        void CloseWith(ExitConfirmResult result)
        {
            if (completed) return;
            completed = true;
            if (result == ExitConfirmResult.Confirm && dontShowAgain.IsChecked == true)
                SaveSuppressed(title);
            owner.SizeChanged -= SyncSize;
            owner.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            ActiveWindows.Remove(owner);

            var dur = TimeSpan.FromMilliseconds(120);
            var easing = new CubicEaseOut();
            var fadeOut = new Animation
            {
                Duration = dur,
                Easing = easing,
                FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame { Cue = new Cue(0d), Setters = { new Setter(Visual.OpacityProperty, backdrop.Opacity) } },
                    new KeyFrame { Cue = new Cue(1d), Setters = { new Setter(Visual.OpacityProperty, 0d) } },
                },
            };
            void Finish() { layer.Children.Remove(backdrop); tcs.TrySetResult(result); }
            try { _ = fadeOut.RunAsync(backdrop).ContinueWith(_ => Dispatcher.UIThread.Post(Finish)); }
            catch { Finish(); }   // an animation problem must never swallow the answer
        }

        void OnKeyDown(object? _, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; CloseWith(ExitConfirmResult.Cancel); }
            else if (e.Key == Key.Enter) { e.Handled = true; CloseWith(ExitConfirmResult.Confirm); }
        }

        cancelBtn.Click += (_, _) => CloseWith(ExitConfirmResult.Cancel);
        confirmBtn.Click += (_, _) => CloseWith(ExitConfirmResult.Confirm);
        if (secondaryBtn is not null) secondaryBtn.Click += (_, _) => CloseWith(ExitConfirmResult.Secondary);
        backdrop.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, backdrop)) { e.Handled = true; CloseWith(ExitConfirmResult.Cancel); }
        };

        owner.SizeChanged += SyncSize;
        owner.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        Canvas.SetLeft(backdrop, 0);
        Canvas.SetTop(backdrop, 0);
        layer.Children.Add(backdrop);
        Dispatcher.UIThread.Post(() => confirmBtn.Focus(), DispatcherPriority.Loaded);

        try
        {
        var inDur = TimeSpan.FromMilliseconds(160);
        var inEase = new CubicEaseOut();
        _ = new Animation
        {
            Duration = inDur,
            Easing = inEase,
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0d), Setters = { new Setter(Visual.OpacityProperty, 0d) } },
                new KeyFrame { Cue = new Cue(1d), Setters = { new Setter(Visual.OpacityProperty, 1d) } },
            },
        }.RunAsync(backdrop);
        _ = new Animation
        {
            Duration = inDur,
            Easing = inEase,
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0d), Setters = { new Setter(ScaleTransform.ScaleXProperty, 0.94d), new Setter(ScaleTransform.ScaleYProperty, 0.94d) } },
                new KeyFrame { Cue = new Cue(1d), Setters = { new Setter(ScaleTransform.ScaleXProperty, 1d), new Setter(ScaleTransform.ScaleYProperty, 1d) } },
            },
        }.RunAsync(card);   // a Visual: aiming it at the ScaleTransform threw InvalidCastException and the answer was lost
        }
        catch { backdrop.Opacity = 1; scale.ScaleX = scale.ScaleY = 1; }   // no animation: the dialog still works

        return tcs.Task;
    }
}
