using Avalonia;
using Avalonia.Controls;

namespace VoltDsk;

public sealed class ChamferBorder : Border
{
    public bool ChamferTopLeftOnly { get; set; }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        Clip = ChamferTopLeftOnly
            ? ChamferGeometry.CreateTopLeft(new Rect(finalSize), 18, 4)
            : ChamferGeometry.Create(new Rect(finalSize), 48);
        return arranged;
    }
}
