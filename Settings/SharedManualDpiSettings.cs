using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Voltrix.Shared;

/// <summary>Legacy manual DPI controls. Windows now use automatic display DPI.</summary>
public static class ManualDpiScale
{
    public const double Minimum = 100;
    public const double Maximum = 200;

    public static void ApplySaved(Window window) { }

    public static void Apply(Window window, double percent, bool persist = true) { }
}

/// <summary>Compatibility placeholder for legacy manual DPI settings.</summary>
public sealed class DpiSettingsSection : Border
{
    public DpiSettingsSection()
    {
        Child = new MarqueeTextBlock
        {
            Text = "Automatic display DPI: 100%",
            FontSize = 13,
            Foreground = Brush.Parse("#9E9EA8"),
            Margin = new Thickness(4),
        };
    }

    public Window? TargetWindow { get; set; }
}
