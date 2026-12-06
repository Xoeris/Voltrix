using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Voltrix.Settings;

/// <summary>Small builders so every page shares the same spacing, typography and colours.</summary>
internal static class Ui
{
    public static IBrush Text => Voltrix.Shared.AccentTheme.TextBrush;
    public static IBrush Muted => Voltrix.Shared.AccentTheme.MutedBrush;
    public static IBrush Accent => Voltrix.Shared.AccentTheme.Solid();
    public static readonly IBrush Good = new SolidColorBrush(Color.Parse("#7EE787"));
    public static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#FF7B72"));

    /// <summary>Receives errors thrown by click handlers so a failing command never closes the window.</summary>
    public static Action<string>? ErrorHandler { get; set; }

    public static StackPanel Page(params Control[] cards)
    {
        var panel = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var card in cards) panel.Children.Add(card);
        return panel;
    }

    public static Border Card(string? title, params Control[] rows)
    {
        var stack = new StackPanel { Spacing = 0 };
        if (title is not null)
            stack.Children.Add(new TextBlock
            {
                Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Muted,
                LetterSpacing = 1.2, Margin = new Thickness(0, 0, 0, 10)
            });
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0 || title is null && i > 0)
                stack.Children.Add(new Border { Height = 1, Background = Voltrix.Shared.AccentTheme.BorderBrush, Margin = new Thickness(0, 12) });
            stack.Children.Add(rows[i]);
        }
        return new Border { Classes = { "card" }, Child = stack };
    }

    /// <summary>A setting row: title and description on the left, the control on the right (stacks cleanly when narrow).</summary>
    public static Grid Row(string title, string? description, Control? trailing)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 20,
            RowSpacing = 0
        };
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.Medium, Foreground = Text, TextWrapping = TextWrapping.WrapWithOverflow });
        if (!string.IsNullOrEmpty(description))
            text.Children.Add(new TextBlock { Text = description, FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.WrapWithOverflow });
        Grid.SetRow(text, 0);
        Grid.SetColumn(text, 0);
        grid.Children.Add(text);
        if (trailing is not null)
        {
            trailing.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(trailing, 0);
            Grid.SetColumn(trailing, 1);
            grid.Children.Add(trailing);

            var stacked = false;
            void UpdateLayout(double width)
            {
                if (width <= 0) return;
                if (!trailing.IsMeasureValid) trailing.Measure(Size.Infinity);
                var trailingWidth = Math.Max(trailing.DesiredSize.Width, trailing.MinWidth);
                var shouldStack = width < 180 + grid.ColumnSpacing + trailingWidth;
                if (shouldStack == stacked) return;
                stacked = shouldStack;
                if (stacked)
                {
                    Grid.SetColumnSpan(text, 2);
                    Grid.SetRow(trailing, 1);
                    Grid.SetColumn(trailing, 0);
                    Grid.SetColumnSpan(trailing, 2);
                    grid.RowSpacing = 10;
                }
                else
                {
                    Grid.SetColumnSpan(text, 1);
                    Grid.SetRow(trailing, 0);
                    Grid.SetColumn(trailing, 1);
                    Grid.SetColumnSpan(trailing, 1);
                    grid.RowSpacing = 0;
                }
            }

            grid.SizeChanged += (_, e) => UpdateLayout(e.NewSize.Width);
            trailing.SizeChanged += (_, _) => UpdateLayout(grid.Bounds.Width);
        }
        return grid;
    }

    public static TextBlock Label(string text, double size = 13, IBrush? brush = null, FontWeight weight = FontWeight.Normal) =>
        new() { Text = text, FontSize = size, Foreground = brush ?? Text, FontWeight = weight, TextWrapping = TextWrapping.WrapWithOverflow };

    /// <summary>A single-line label that scrolls on hover when it does not fit.</summary>
    public static TextBlock Line(string text, double size = 13, IBrush? brush = null, FontWeight weight = FontWeight.Normal) =>
        new Voltrix.Shared.MarqueeTextBlock { Text = text, FontSize = size, Foreground = brush ?? Text, FontWeight = weight, TextTrimming = TextTrimming.CharacterEllipsis };

    public static TextBlock Status() => new() { FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.WrapWithOverflow, MinHeight = 18 };

    public static void Report(TextBlock status, bool ok, string message)
    {
        status.Foreground = ok ? Good : Bad;
        status.Text = message;
    }

    public static Button Action(string text, Func<Task> onClick, bool primary = false)
    {
        var button = new Button { Content = text, Classes = { "action" } };
        if (primary) button.Classes.Add("primary");
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await onClick(); }
            catch (Exception ex) { ErrorHandler?.Invoke(ex.Message); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    public static ToggleSwitch Toggle(bool on, Func<bool, Task> changed)
    {
        var toggle = new ToggleSwitch { IsChecked = on, OnContent = null, OffContent = null };
        // Click fires only for the user's own toggling, so loading a saved value into the switch can never run the command,
        // and a switch is locked while its command runs (a second click used to be dropped silently).
        toggle.Click += async (_, _) =>
        {
            if (!toggle.IsEnabled) return;
            toggle.IsEnabled = false;
            try { await changed(toggle.IsChecked == true); }
            catch (Exception ex) { ErrorHandler?.Invoke(ex.Message); }
            finally { toggle.IsEnabled = true; }
        };
        return toggle;
    }

    public static StackPanel Buttons(params Control[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    /// <summary>Runs <paramref name="apply"/> once the user stops changing the value for <paramref name="delayMs"/>.</summary>
    public static Action<T> Debounced<T>(int delayMs, Func<T, Task> apply)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMs) };
        T? latest = default;
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            try { await apply(latest!); }
            catch (Exception ex) { ErrorHandler?.Invoke(ex.Message); }
        };
        return value => { latest = value; timer.Stop(); timer.Start(); };
    }
}
