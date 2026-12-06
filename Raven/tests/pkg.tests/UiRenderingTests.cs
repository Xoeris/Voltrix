using Xoeris.Raven.Engine;
using Xoeris.Raven.Engine.Jvm;
using Xunit;

namespace Xoeris.Raven.Pkg.Tests;

public sealed class UiRenderingTests
{
    [Fact]
    public async Task JvmExecutionEngine_InflatesRendersClicksAndResizesHelloUiApk()
    {
        string ravenRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string apkPath = Path.Combine(ravenRoot, "tests", "apks", "hello-ui", "build", "hello-ui.apk");
        string shimsJar = Path.Combine(ravenRoot, "runtime-shims", "build", "raven-shims.jar");

        Assert.True(File.Exists(apkPath), $"Expected test APK at {apkPath}; run Raven/tests/apks/hello-ui/build.sh");
        Assert.True(File.Exists(shimsJar), $"Expected shims JAR at {shimsJar}; run Raven/runtime-shims/build.sh");

        string tempRoot = Path.Combine(Path.GetTempPath(), "raven-ui-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            IExecutionEngine engine = new JvmExecutionEngine();
            var result = await engine.RunHeadlessAsync(new ExecutionRequest
            {
                ApkPath = apkPath,
                DataDirectory = Path.Combine(tempRoot, "data"),
                CacheDirectory = Path.Combine(tempRoot, "cache"),
                ShimsJarPath = shimsJar,
                Mode = "ui-smoke",
                TimeoutMs = 5_000,
                StreamOutput = false,
            });

            Assert.True(result.Succeeded, $"UI smoke failed (exit {result.ExitCode}): {result.StandardError}");
            Assert.Contains("Inflated layout: initial status='Hello Android on RAVEN' button='Click Me'", result.StandardOutput);
            Assert.Contains("UI_SMOKE frame1=412x720", result.StandardOutput);
            Assert.Contains("Button clicked -> Clicks: 1", result.StandardOutput);
            Assert.Contains("UI_SMOKE afterClick text='Clicks: 1' pixelsChanged=true", result.StandardOutput);
            Assert.Contains("UI_SMOKE resized=800x600", result.StandardOutput);
            Assert.Contains("Activity lifecycle completed cleanly", result.StandardOutput);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
