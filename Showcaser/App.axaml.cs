extern alias LauncherAsm;
extern alias LockerAsm;
extern alias ManagerAsm;

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

namespace Voltrix.Showcaser;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // Merge the real VoltDsk App.axaml styles & resources so every real Launcher/Locker/Manager control renders 1:1.
        try
        {
            var dskApp = new LauncherAsm::VoltDsk.App();
            AvaloniaXamlLoader.Load(dskApp);
            foreach (var kv in dskApp.Resources)
                Resources[kv.Key] = kv.Value;
            foreach (var style in dskApp.Styles)
                Styles.Add(style);
        }
        catch { }

        // Initialize AccentTheme across all three live Voltrix assemblies so DynamicResource Accent* brushes stay in sync.
        var defaultAccent = Color.Parse("#FFDE00");
        LauncherAsm::Voltrix.Shared.AccentTheme.Initialize(this, defaultAccent);
        LockerAsm::Voltrix.Shared.AccentTheme.Initialize(this, defaultAccent);
        ManagerAsm::Voltrix.Shared.AccentTheme.Initialize(this, defaultAccent);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Program.DumpDir is { } dir)
            {
                Textures.Capture().Dump(dir);
                Environment.Exit(0);
            }

            // Capture in a child process: the real shell's polling timers would otherwise
            // keep running on this UI thread and drop frames during playback.
            var cache = Directory.CreateTempSubdirectory("voltrix-showcaser-tex-").FullName;
            using (var capture = System.Diagnostics.Process.Start(Environment.ProcessPath!, new[] { "--dump-textures", cache }))
                capture.WaitForExit(60_000);
            var textures = Textures.Load(cache);
            Directory.Delete(cache, true);

            var film = new Film(textures, Program.RepoRoot);
            // Stills are drawn the way a 1080p render draws them.
            if (Program.Frames is not null) film.Detail = 1;
            if (Program.Frames is { } frames)
            {
                // Offscreen stills for checking the film without a display.
                Directory.CreateDirectory(frames.Dir);
                foreach (var time in frames.Times)
                {
                    using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(1920, 1080));
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    film.Draw(surface.Canvas, time);
                    surface.Canvas.Flush();
                    Console.WriteLine($"frame {time:0.0} {watch.ElapsedMilliseconds} ms");
                    using var image = surface.Snapshot();
                    using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
                    File.WriteAllBytes(Path.Combine(frames.Dir, $"{(int)(time * 10):000}.jpg"), data.ToArray());
                }
                Environment.Exit(0);
            }
            desktop.MainWindow = new ShowcaseWindow(film);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
