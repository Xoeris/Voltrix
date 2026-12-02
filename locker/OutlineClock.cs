using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Globalization;
namespace VoltLck;
public sealed class OutlineClock : Control
{
    public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<OutlineClock, string>(nameof(Text), "00");
    public string Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public static readonly StyledProperty<bool> IsOutlinedProperty = AvaloniaProperty.Register<OutlineClock, bool>(nameof(IsOutlined), true);
    public bool IsOutlined { get => GetValue(IsOutlinedProperty); set => SetValue(IsOutlinedProperty, value); }
    static OutlineClock() { AffectsRender<OutlineClock>(TextProperty, IsOutlinedProperty); }
    public override void Render(DrawingContext context)
    {
        var text = new FormattedText(Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Black), 142, Voltrix.Shared.AccentTheme.Solid());
        var geometry = text.BuildGeometry(new Point(0, (Bounds.Height - text.Height) / 2));
        if (geometry is not null) context.DrawGeometry(IsOutlined ? null : Voltrix.Shared.AccentTheme.Solid(), IsOutlined ? new Pen(Voltrix.Shared.AccentTheme.Solid(), 1.8) : null, geometry);
    }
}
