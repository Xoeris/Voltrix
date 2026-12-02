using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Voltrix.Terminal;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Voltrix.Shared.AccentTheme.Initialize(this, Avalonia.Media.Color.Parse("#FFC94A"));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Voltrix.Shared.X11Display.EnsureForChildren();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(LaunchOptions.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray()));
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>Command line: <c>[--working-directory DIR] [-e COMMAND [ARGS...]]</c>.</summary>
internal sealed record LaunchOptions(string WorkingDirectory, string[] Command)
{
    public static LaunchOptions Parse(string[] args)
    {
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[]? command = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "-e" or "--exec" && i + 1 < args.Length) { command = args[(i + 1)..]; break; }
            if (args[i] is "-d" or "--working-directory" && i + 1 < args.Length) directory = args[++i];
            else if (args[i].StartsWith("--working-directory=", StringComparison.Ordinal)) directory = args[i]["--working-directory=".Length..];
        }
        return new LaunchOptions(directory, command ?? DefaultShell());
    }

    public static string[] DefaultShell()
    {
        var shell = Environment.GetEnvironmentVariable("SHELL");
        return [string.IsNullOrWhiteSpace(shell) || !File.Exists(shell) ? "/bin/bash" : shell];
    }
}
