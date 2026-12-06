using Xoeris.Raven.Engine;
using Xoeris.Raven.Engine.Jvm;
using Xunit;

namespace Xoeris.Raven.Pkg.Tests;

public sealed class HeadlessExecutionTests
{
    [Fact]
    public async Task JvmExecutionEngine_RunsRealHelloHeadlessApkWithPersistenceAndTimers()
    {
        string ravenRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string apkPath = Path.Combine(ravenRoot, "tests", "apks", "hello-headless", "build", "hello-headless.apk");
        string shimsJar = Path.Combine(ravenRoot, "runtime-shims", "build", "raven-shims.jar");

        Assert.True(File.Exists(apkPath), $"Expected test APK at {apkPath}; run Raven/tests/apks/hello-headless/build.sh");
        Assert.True(File.Exists(shimsJar), $"Expected shims JAR at {shimsJar}; run Raven/runtime-shims/build.sh");

        string tempRoot = Path.Combine(Path.GetTempPath(), "raven-test-" + Guid.NewGuid().ToString("N"));
        string dataDir = Path.Combine(tempRoot, "data");
        string cacheDir = Path.Combine(tempRoot, "cache");

        try
        {
            IExecutionEngine engine = new JvmExecutionEngine();

            // Run 1: launch_count should be 1
            var run1 = await engine.RunHeadlessAsync(new ExecutionRequest
            {
                ApkPath = apkPath,
                DataDirectory = dataDir,
                CacheDirectory = cacheDir,
                ShimsJarPath = shimsJar,
                TimeoutMs = 5_000,
                StreamOutput = false,
            });

            Assert.True(run1.Succeeded, $"Run 1 failed (exit {run1.ExitCode}): {run1.StandardError}");
            Assert.Equal("com.xoeris.raven.hello", run1.PackageName);
            Assert.Contains("SharedPreferences launch_count=1 greeting=Hello from RAVEN", run1.StandardOutput);
            Assert.Contains("FileIO readback=RAVEN file I/O ok (run #1)", run1.StandardOutput);
            Assert.Contains("Handler delayed timer fired!", run1.StandardOutput);
            Assert.Contains("onDestroy called cleanly", run1.StandardOutput);

            // Run 2: launch_count should persist and increment to 2
            var run2 = await engine.RunHeadlessAsync(new ExecutionRequest
            {
                ApkPath = apkPath,
                DataDirectory = dataDir,
                CacheDirectory = cacheDir,
                ShimsJarPath = shimsJar,
                TimeoutMs = 5_000,
                StreamOutput = false,
            });

            Assert.True(run2.Succeeded, $"Run 2 failed (exit {run2.ExitCode}): {run2.StandardError}");
            Assert.Contains("SharedPreferences launch_count=2 greeting=Hello from RAVEN", run2.StandardOutput);
            Assert.Contains("FileIO readback=RAVEN file I/O ok (run #2)", run2.StandardOutput);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
