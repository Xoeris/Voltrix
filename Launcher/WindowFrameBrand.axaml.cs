using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace VoltDsk;

public partial class WindowFrameBrand : UserControl
{
    public WindowFrameBrand() => InitializeComponent();

    public string Title
    {
        get => TitleLabel.Text ?? string.Empty;
        set => TitleLabel.Text = value;
    }

    public Bitmap? ApplicationIcon
    {
        set
        {
            if (value is not null) AppIcon.Source = value;
        }
    }
}
