using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using VoltArx.Services;

namespace VoltArx;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Theme.Initialize();
        Voltrix.Shared.AccentTheme.Initialize(this, Avalonia.Media.Color.Parse("#FFC94A"));
        Theme.Apply(Voltrix.Shared.AccentTheme.IsLight);
        Voltrix.Shared.AccentTheme.ThemeModeChanged += () => Theme.Apply(Voltrix.Shared.AccentTheme.IsLight);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
            if (args.Length >= 2 && args[0] == "--compress")
            {
                var sources = args.Skip(1).Where(p => File.Exists(p) || Directory.Exists(p)).Distinct(StringComparer.Ordinal).ToList();
                desktop.MainWindow = sources.Count > 0
                    ? new Views.CompressWindow(sources)
                    : new MainWindow(null);
            }
            else if (args.Length >= 2 && args[0] is "--extract-to" or "--extract-here" or "--extract-here-delete")
            {
                var archives = args.Skip(1).Where(File.Exists).Distinct(StringComparer.Ordinal).ToList();
                var mode = args[0] switch
                {
                    "--extract-here" => Views.ExtractMode.ExtractHere,
                    "--extract-here-delete" => Views.ExtractMode.ExtractHereAndDelete,
                    _ => Views.ExtractMode.ExtractTo,
                };
                desktop.MainWindow = archives.Count > 0
                    ? new Views.ExtractWindow(archives, mode)
                    : new MainWindow(null);
            }
            else
            {
                // An archive given on the command line opens straight away.
                desktop.MainWindow = new MainWindow(args.FirstOrDefault(File.Exists));
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
