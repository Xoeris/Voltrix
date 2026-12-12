using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Medialux.Core;
using Medialux.ViewModels;
using Medialux.Views;
using System.Threading;

namespace Medialux;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;

    /// <summary>Opens files in the full app instead of the single viewer window.</summary>
    public const string FullAppFlag = "--full";

    /// <summary>The file to show when this process is only the viewer window; null for the full app.</summary>
    public static string? ViewerFile { get; set; }

    /// <summary>The photo or video to open in the viewer window for these launch arguments, or null for the full app.</summary>
    public static string? ViewerFileFor(string[] args)
    {
        if (args.Contains(FullAppFlag, StringComparer.OrdinalIgnoreCase)) return null;
        var first = MediaFileArgs(args).FirstOrDefault();
        return first != null && MediaGalleryService.ForFile(first).Item != null ? Path.GetFullPath(first) : null;
    }
    private static readonly TaskCompletionSource<bool> ServicesReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The database warm-up started at launch; the splash waits for it.</summary>
    public static Task LibraryWarmUp { get; private set; } = Task.CompletedTask;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Voltrix.Shared.AccentTheme.Initialize(this, Avalonia.Media.Color.Parse("#0A84C6"), ownColor: true);
        SyncThemeMode();
        Voltrix.Shared.AccentTheme.ThemeModeChanged += SyncThemeMode;
    }

    private void SyncThemeMode()
    {
        var light = Voltrix.Shared.AccentTheme.IsLight;
        void SetBrush(string key, string lightHex, string darkHex)
        {
            if (Resources.TryGetResource(key, ActualThemeVariant, out var res) && res is Avalonia.Media.SolidColorBrush b)
                b.Color = Avalonia.Media.Color.Parse(light ? lightHex : darkHex);
        }
        SetBrush("BgMainBrush", "#F4F5F8", "#1B1B1F");
        SetBrush("BgCardBrush", "#FFFFFF", "#242428");
        SetBrush("BgSidebarBrush", "#EAECEF", "#111116");
        SetBrush("BgSidebarActiveBrush", "#E2E5EE", "#1E2030");
        SetBrush("TextPrimaryBrush", "#181920", "#F0F0F5");
        SetBrush("TextSecondaryBrush", "#5A5E70", "#888899");
        SetBrush("TextMutedBrush", "#8C90A0", "#4A4A5A");
        SetBrush("BorderBrush", "#D4D7E2", "#2E2E38");
        SetBrush("IconHoverBackgroundBrush", "#DCE0EA", "#2D3139");
        SetBrush("IconPressedBackgroundBrush", "#CFD4E0", "#252830");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Loc.Init();
        StartupLog.Mark("Avalonia ready");
        var services = new ServiceCollection();

        if (ViewerFile is { } viewerFile)
        {
            services.AddSingleton<AppSettings>(_ => AppSettings.Load());
            services.AddSingleton<MediaGalleryService>();
            Services = services.BuildServiceProvider();
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime viewer)
                viewer.MainWindow = new ViewerWindow(viewerFile);
            base.OnFrameworkInitializationCompleted();
            return;
        }

        services.AddDbContext<XIME.Core.Data.MusifyDbContext>(ServiceLifetime.Singleton);
        services.AddSingleton<AppSettings>(_ => AppSettings.Load());
        services.AddSingleton<MediaGalleryService>();
        services.AddSingleton<MediaDownloadService>();
        services.AddSingleton<LibraryService>();

        services.AddSingleton<PlayerViewModel>();
        services.AddSingleton<HomeViewModel>();
        services.AddSingleton<SearchViewModel>();
        services.AddSingleton<LibraryViewModel>();
        services.AddSingleton<PlaylistsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<DownloadViewModel>();
        services.AddSingleton<Core.MediaSession.MediaSessionService>();
        services.AddSingleton<CliCommandService>();

        Services = services.BuildServiceProvider();
        ServicesReady.TrySetResult(true);
        // Start VLC and warm up the database in the background while the window is built.
        _ = Services.GetRequiredService<PlayerViewModel>();
        LibraryWarmUp = Task.Run(() => Services.GetRequiredService<LibraryService>().WarmUpAsync());
        Services.GetRequiredService<PlayerViewModel>().MediaReady.ContinueWith(_ => StartupLog.Mark("audio engine ready"));
        LibraryWarmUp.ContinueWith(_ => StartupLog.Mark("library ready"));
        // Reopen where the last session left off: same song, queue and spot, paused (like Medialux Android).
        _ = Services.GetRequiredService<PlayerViewModel>().RestoreSessionAsync(LibraryWarmUp);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = Services.GetRequiredService<AppSettings>();
            // Only closing the main window for real (tray Exit, or Close with the tray option off) ends Medialux.
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            new TrayIconService(Services.GetRequiredService<PlayerViewModel>()).Install(this);
            // macOS never starts a second copy: clicking the Dock icon of a running app "reopens" it instead.
            if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
                activatable.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) TrayIconService.ShowMain(); };
            if (settings.RunAtStartup) AutoStart.Apply(true); // keep the entry pointing at this copy of Medialux

            // Opened with files ("Open with Medialux", default app): show them once the main window exists.
            var files = MediaFileArgs(desktop.Args ?? []);
            if (files.Length > 0) _ = ProcessCliCommandAsync(["open", .. files]);

            // Started at sign-in with "Minimize to tray on startup": no splash, no window, only the tray icon.
            // Do NOT assign desktop.MainWindow here: Avalonia automatically calls MainWindow.Show() when
            // OnFrameworkInitializationCompleted returns if desktop.MainWindow is non-null.
            if (files.Length == 0 && settings.RunAtStartup && settings.StartMinimizedToTray &&
                desktop.Args?.Any(a => a.Equals(AutoStart.Flag, StringComparison.OrdinalIgnoreCase)) == true)
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _ = CreateMainWindow(attachAsMainWindow: false).StartBackgroundWorkAsync();
                base.OnFrameworkInitializationCompleted();
                return;
            }
            // Horizone Engine style splash while VLC and the database start (Settings -> Startup turns it off).
            if (Services.GetRequiredService<AppSettings>().ShowSplash)
                desktop.MainWindow = new SplashWindow();
            else
                CreateMainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Builds the main window, makes it the app's main window and connects the system media controls.</summary>
    public static MainWindow CreateMainWindow(bool attachAsMainWindow = true)
    {
        StartupLog.Mark("building main window");
        var main = new MainWindow();
        StartupLog.Mark("main window built");
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (attachAsMainWindow)
                desktop.MainWindow = main;
            // Media flyout / MPRIS / Now Playing, so media keys work while Medialux is in the background.
            var mediaSession = Services.GetRequiredService<Core.MediaSession.MediaSessionService>();
            desktop.Exit += (_, _) =>
            {
                Services.GetRequiredService<PlayerViewModel>().SaveSession(); // the exact spot at close
                mediaSession.Dispose();
            };
        }
        return main;
    }

    /// <summary>Existing files among the launch arguments; file:// URIs (from %U launchers) become paths.</summary>
    public static string[] MediaFileArgs(IEnumerable<string> args) => args
        .Select(a => a.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(a, UriKind.Absolute, out var u) ? u.LocalPath : a)
        .Where(File.Exists).ToArray();

    public static async Task<Core.SingleInstance.CommandResponse> ProcessCliCommandAsync(string[] args)
    {
        await ServicesReady.Task;
        if (args.Length > 0 && args[0] == "__show")
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Core.TrayIconService.ShowMain);
            return new Core.SingleInstance.CommandResponse(true, "Medialux opened.");
        }
        if (args.Length > 1 && args[0] == "open")
        {
            // The splash comes first; wait (up to 20 s) for the real main window.
            for (var waited = 0; waited < 200 && !await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                     (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is MainWindow); waited++)
                await Task.Delay(100);
            return await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if ((Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow main)
                    return new Core.SingleInstance.CommandResponse(false, "Medialux is still starting.");
                var (list, item) = MediaGalleryService.ForFile(args[1]);
                if (item is null) return new Core.SingleInstance.CommandResponse(false, "Not a photo or video Medialux can open: " + args[1]);
                Core.TrayIconService.ShowMain();
                Services.GetRequiredService<MediaGalleryService>().ApplyFavorites(list);
                main.OpenMediaViewer(list, item);
                return new Core.SingleInstance.CommandResponse(true, "Opened " + item.FileName);
            });
        }
        var completion = new TaskCompletionSource<Core.SingleInstance.CommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var command = Services.GetRequiredService<CliCommandService>();
                completion.TrySetResult(await command.ExecuteAsync(args));
            }
            catch (Exception ex)
            {
                completion.TrySetResult(new Core.SingleInstance.CommandResponse(false, ex.Message));
            }
        });
        return await completion.Task;
    }
}
