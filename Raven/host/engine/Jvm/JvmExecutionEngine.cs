using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Xoeris.Raven.Pkg.Apk;

namespace Xoeris.Raven.Engine.Jvm;

/// <summary>
/// Provisional Option B execution engine (ADR-001): translates DEX bytecode to a cached JVM JAR
/// and runs it on OpenJDK with RAVEN's minimal Android runtime shims.
/// </summary>
public sealed class JvmExecutionEngine : IExecutionEngine
{
    public string Name => "RAVEN DEX-to-JVM (OpenJDK)";

    public async Task<ExecutionResult> RunHeadlessAsync(ExecutionRequest request, CancellationToken ct = default)
    {
        if (!File.Exists(request.ApkPath))
            throw new FileNotFoundException($"APK not found: {request.ApkPath}", request.ApkPath);

        var pkg = ApkReader.ReadFile(request.ApkPath);
        string packageName = !string.IsNullOrWhiteSpace(pkg.Manifest.PackageName)
            ? pkg.Manifest.PackageName
            : "com.xoeris.raven.anonymous";

        string entryClass = request.EntryClass
            ?? pkg.Manifest.LauncherActivities.FirstOrDefault()?.Name
            ?? pkg.Manifest.Activities.FirstOrDefault()?.Name
            ?? throw new InvalidOperationException("Could not determine entry Activity or class from AndroidManifest.xml; pass --class.");

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dataDir = request.DataDirectory
            ?? Path.Combine(home, ".local", "share", "voltrix", "raven", "apps", packageName);
        string cacheDir = request.CacheDirectory
            ?? Path.Combine(home, ".cache", "voltrix", "raven", "dex-cache");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(cacheDir);

        string shimsJar = ResolveShimsJar(request.ShimsJarPath);
        string? nativeLib = ResolveNativeLib(request.NativeLibPath);
        string translatedJar = Path.Combine(cacheDir, $"{pkg.FileSha256}-t2.jar");

        var transSw = Stopwatch.StartNew();
        if (!File.Exists(translatedJar))
        {
            DexToJvmTranslator.TranslateApkToJar(request.ApkPath, translatedJar);
        }
        transSw.Stop();

        // Unimplemented framework classes fall back to android-lenient.jar: the local SDK stubs rewritten at build time so
        // every method returns a default value instead of throwing "Stub!". Generated locally, never bundled.
        string lenientJar = Path.Combine(Path.GetDirectoryName(shimsJar)!, "android-lenient.jar");
        string classpath = $"{shimsJar}:{translatedJar}" + (File.Exists(lenientJar) ? $":{lenientJar}" : "");
        var psi = new ProcessStartInfo("java")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (!string.IsNullOrEmpty(nativeLib))
        {
            psi.ArgumentList.Add($"-Draven.native.lib={nativeLib}");
        }
        if (!string.Equals(request.Mode, "window", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("-Djava.awt.headless=true");
        }
        // Translated classes are version 49 (no StackMapTable); interfaces with default/static methods must be version 52,
        // which would need stack-map frames. Until the translator emits them, bytecode verification is off for app classes.
        psi.ArgumentList.Add("-XX:+UnlockDiagnosticVMOptions");
        psi.ArgumentList.Add("-XX:-BytecodeVerificationRemote");
        // The APK's own x86_64 libraries load with the host's dynamic loader; native-compat stands in for the Android system
        // libraries they link against (libc.so, liblog.so, libmediandk.so, ...).
        string? appLibs = ExtractNativeLibs(request.ApkPath, Path.Combine(cacheDir, "..", "native-libs", pkg.FileSha256));
        string? compat = ResolveNativeCompatDir(Path.GetDirectoryName(shimsJar)!);
        // The shims' own bridges (SQLite) load from here, whether or not the APK has native code.
        if (compat != null) psi.ArgumentList.Add($"-Draven.native.compat={compat}");
        if (appLibs != null && compat != null)
        {
            string? inherited = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
            psi.Environment["LD_LIBRARY_PATH"] = $"{appLibs}:{compat}" + (string.IsNullOrEmpty(inherited) ? "" : $":{inherited}");
            psi.ArgumentList.Add($"-Djava.library.path={appLibs}");
        }
        psi.ArgumentList.Add("-cp");
        psi.ArgumentList.Add(classpath);
        psi.ArgumentList.Add("com.xoeris.raven.runtime.RavenBootstrap");
        psi.ArgumentList.Add(packageName);
        psi.ArgumentList.Add(entryClass);
        psi.ArgumentList.Add(dataDir);
        psi.ArgumentList.Add(request.TimeoutMs.ToString());
        psi.ArgumentList.Add(Path.GetFullPath(request.ApkPath));
        psi.ArgumentList.Add(request.Mode);
        psi.ArgumentList.Add(pkg.Manifest.Application.Name ?? "");

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        var execSw = Stopwatch.StartNew();
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start 'java' process. Ensure OpenJDK is installed.");

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            stdout.AppendLine(e.Data);
            if (request.StreamOutput) Console.WriteLine(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            stderr.AppendLine(e.Data);
            if (request.StreamOutput) Console.Error.WriteLine(e.Data);
        };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        await proc.WaitForExitAsync(ct);
        execSw.Stop();

        return new ExecutionResult
        {
            ExitCode = proc.ExitCode,
            PackageName = packageName,
            EntryClass = entryClass,
            DataDirectory = dataDir,
            TranslatedJarPath = translatedJar,
            StandardOutput = stdout.ToString(),
            StandardError = stderr.ToString(),
            TranslationTime = transSw.Elapsed,
            ExecutionTime = execSw.Elapsed,
        };
    }

    private static string ResolveShimsJar(string? explicitPath)
    {
        if (!string.IsNullOrEmpty(explicitPath) && File.Exists(explicitPath))
            return Path.GetFullPath(explicitPath);

        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "raven-shims.jar"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "runtime-shims", "build", "raven-shims.jar")),
            "/usr/lib/voltrix/raven/raven-shims.jar",
        ];

        foreach (string c in candidates)
        {
            if (File.Exists(c))
                return c;
        }

        throw new FileNotFoundException(
            "Could not locate raven-shims.jar. Build Raven/runtime-shims/build.sh or pass --shims-jar <path>.");
    }

    /// <summary>Unpacks lib/x86_64/*.so into <paramref name="dir"/> (once per APK). Null when the APK has no x86_64 code.</summary>
    private static string? ExtractNativeLibs(string apkPath, string dir)
    {
        dir = Path.GetFullPath(dir);
        using var zip = ZipFile.OpenRead(apkPath);
        var libs = zip.Entries
            .Where(e => e.FullName.StartsWith("lib/x86_64/", StringComparison.Ordinal) && e.Name.EndsWith(".so", StringComparison.Ordinal))
            .ToList();
        if (libs.Count == 0) return null;
        Directory.CreateDirectory(dir);
        foreach (var entry in libs)
        {
            string target = Path.Combine(dir, entry.Name);   // Name has no directory part, so it cannot leave dir
            if (File.Exists(target) && new FileInfo(target).Length == entry.Length) continue;
            string temp = target + ".part";
            entry.ExtractToFile(temp, overwrite: true);
            File.Move(temp, target, overwrite: true);
        }
        return dir;
    }

    private static string? ResolveNativeCompatDir(string shimsDir)
    {
        string[] candidates =
        [
            Path.Combine(shimsDir, "native-compat"),
            Path.GetFullPath(Path.Combine(shimsDir, "..", "..", "native-compat", "build")),
            "/usr/lib/voltrix/raven/native-compat",
        ];
        return candidates.FirstOrDefault(c => File.Exists(Path.Combine(c, "libc.so")));
    }

    private static string? ResolveNativeLib(string? explicitPath)
    {
        if (!string.IsNullOrEmpty(explicitPath) && File.Exists(explicitPath))
            return Path.GetFullPath(explicitPath);

        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "libraven_native.so"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "host", "native", "target", "release", "libraven_native.so")),
            "/usr/lib/voltrix/raven/libraven_native.so",
        ];

        foreach (string c in candidates)
        {
            if (File.Exists(c))
                return c;
        }
        return null;
    }
}
