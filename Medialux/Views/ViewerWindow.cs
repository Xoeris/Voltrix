using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Medialux.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Medialux.Views;

/// <summary>The viewer on its own: one window showing a photo or video (and its folder neighbours), without the
/// library, tray icon or audio engine. Other apps open it with <c>Medialux --view FILE</c>.</summary>
public sealed class ViewerWindow : Window
{
    private readonly MediaViewerOverlay _viewer = new();

    public ViewerWindow(string path)
    {
        Title = "Medialux";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Medialux/Assets/logo.ico")));
        Width = 1100;
        Height = 720;
        MinWidth = 760;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.Parse("#0A0A0F"));
        Content = _viewer;

        _viewer.UseAsStandalone(OpenInFullApp);
        var gallery = App.Services.GetRequiredService<MediaGalleryService>();
        var (list, item) = MediaGalleryService.ForFile(path);
        gallery.ApplyFavorites(list);

        KeyDown += (_, e) => e.Handled = _viewer.HandleKeyDown(e);
        Opened += (_, _) =>
        {
            if (item is null) return;
            Title = item.FileName + " - Medialux";
            _viewer.Open(list, item);
        };
        _viewer.Closed += Close;
        Closing += (_, _) =>
        {
            _viewer.Closed -= Close;
            _viewer.Close(); // stops video playback
        };
    }

    private void OpenInFullApp(string path)
    {
        try
        {
            var exe = Environment.ProcessPath ?? "Medialux";
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            start.ArgumentList.Add(App.FullAppFlag);
            start.ArgumentList.Add(path);
            Process.Start(start);
            Close();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Medialux: could not open the full app: " + e.Message);
        }
    }
}
