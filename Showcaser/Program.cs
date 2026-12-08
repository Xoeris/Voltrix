using Avalonia;
using Avalonia.Skia;

namespace Voltrix.Showcaser;

internal static class Program
{
    public static bool StartFullscreen { get; private set; }
    public static bool LoopPlayback { get; private set; } = true;
    public static string? DumpDir { get; private set; }
    public static (string Dir, float[] Times)? Frames { get; private set; }
    public static string RepoRoot { get; private set; } = "";
    public static RenderJob? Render { get; private set; }
    /// <summary>--v2: play the second cut (FilmV2.cs).</summary>
    public static bool V2 { get; private set; }
    /// <summary>Scenes meet on hard cuts, ready for transitions added in an editor; --transitions restores them.</summary>
    public static bool Cuts { get; private set; }
    /// <summary>--v3: the thirty numbered variants (VariantsV3.cs).</summary>
    public static bool V3 { get; private set; }
    /// <summary>--pick-2,5,9: play only these V3 variants, in this order.</summary>
    public static int[] Pick { get; private set; } = Array.Empty<int>();
    public static bool NoLabel { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        StartFullscreen = args.Contains("--fullscreen") || args.Contains("-f");
        if (args.Contains("--once")) LoopPlayback = false;
        V2 = args.Contains("--v2");
        V3 = args.Contains("--v3");
        Cuts = V3 || !args.Contains("--transitions");
        NoLabel = args.Contains("--no-label");
        if (args.FirstOrDefault(a => a.StartsWith("--pick-", StringComparison.Ordinal)) is { } pick)
            Pick = pick["--pick-".Length..].Split(',').Select(v => int.TryParse(v, out var n) ? n : 0).ToArray();
        var dump = Array.IndexOf(args, "--dump-textures");
        if (dump >= 0 && dump + 1 < args.Length) DumpDir = args[dump + 1];
        var stills = Array.IndexOf(args, "--frames");
        if (stills >= 0 && stills + 2 < args.Length)
            Frames = (args[stills + 1], args[stills + 2].Split(',')
                .Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        RepoRoot = Environment.GetEnvironmentVariable("VOLTRIX_REPO_ROOT") ?? ResolveRepoRoot();

        try { Render = RenderJob.Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            Console.WriteLine($"error: {ex.Message}\n{RenderJob.Usage}");
            Environment.Exit(2);
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Build.sh")) && Directory.Exists(Path.Combine(dir.FullName, "Compositor")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // The default GPU cache is far too small for full-screen textures: they were being
            // thrown out and uploaded again at every scene change.
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = 768L * 1024 * 1024 })
            .WithInterFont()
            .LogToTrace();
}
