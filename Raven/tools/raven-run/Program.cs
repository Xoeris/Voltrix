using Xoeris.Raven.Engine;
using Xoeris.Raven.Engine.Jvm;

namespace Xoeris.Raven.Tools.Run;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            PrintUsage();
            return args.Length == 0 ? 2 : 0;
        }

        string? apkPath = null;
        string? entryClass = null;
        string? dataDir = null;
        string? shimsJar = null;
        string mode = "headless";
        int timeoutMs = 10_000;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--class" when i + 1 < args.Length:
                    entryClass = args[++i];
                    break;
                case "--data-dir" when i + 1 < args.Length:
                    dataDir = args[++i];
                    break;
                case "--shims-jar" when i + 1 < args.Length:
                    shimsJar = args[++i];
                    break;
                case "--mode" when i + 1 < args.Length:
                    mode = args[++i];
                    break;
                case "--window":
                    mode = "window";
                    break;
                case "--ui-smoke":
                    mode = "ui-smoke";
                    break;
                case "--timeout" when i + 1 < args.Length:
                    if (!int.TryParse(args[++i], out timeoutMs) || timeoutMs <= 0)
                    {
                        Console.Error.WriteLine("Invalid --timeout value (must be positive milliseconds).");
                        return 2;
                    }
                    break;
                default:
                    if (args[i].StartsWith('-'))
                    {
                        Console.Error.WriteLine($"Unknown option: {args[i]}");
                        PrintUsage();
                        return 2;
                    }
                    apkPath = args[i];
                    break;
            }
        }

        if (string.IsNullOrEmpty(apkPath))
        {
            Console.Error.WriteLine("Missing <apk-path> argument.");
            PrintUsage();
            return 2;
        }

        try
        {
            IExecutionEngine engine = new JvmExecutionEngine();
            var result = await engine.RunHeadlessAsync(new ExecutionRequest
            {
                ApkPath = apkPath,
                EntryClass = entryClass,
                DataDirectory = dataDir,
                ShimsJarPath = shimsJar,
                Mode = mode,
                TimeoutMs = timeoutMs,
                StreamOutput = true,
            });
            return result.ExitCode;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"RAVEN headless execution failed: {ex.Message}");
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage: raven-run <apk-path> [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --class <name>      Override entry Activity or main class");
        Console.WriteLine("  --data-dir <path>   Override per-app private data directory");
        Console.WriteLine("  --shims-jar <path>  Explicit path to raven-shims.jar");
        Console.WriteLine("  --timeout <ms>      Safety timeout for main Looper (default: 10000)");
        Console.WriteLine("  -h, --help          Show this help message");
    }
}
