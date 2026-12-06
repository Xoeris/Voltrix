using Xoeris.Raven.Pkg.Apk;
using Xoeris.Raven.Pkg.Axml;
using Xoeris.Raven.Pkg.Compatibility;
using Xoeris.Raven.Pkg.Dex;
using Xoeris.Raven.Pkg.Resources;
using Xunit;

namespace Xoeris.Raven.Pkg.Tests;

public sealed class ApkParserTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StringPool_ParsesUtf8AndUtf16(bool utf8)
    {
        string[] expected = ["Hello", "RAVEN", "Android 14", ""];
        byte[] chunk = SyntheticApkBuilder.BuildStringPool(expected, utf8);

        var pool = StringPool.Parse(chunk);
        Assert.Equal(utf8, pool.IsUtf8);
        Assert.Equal(expected.Length, pool.Count);
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], pool[i]);
    }

    [Fact]
    public void ArscParser_ParsesStringsColorsDimensAndComplexStyles()
    {
        byte[] arscBytes = SyntheticApkBuilder.BuildArsc("com.xoeris.raven.test.hello", "Hello RAVEN", 0xFF336699u);
        var table = ArscParser.Parse(arscBytes);

        Assert.Single(table.Packages);
        Assert.Equal("com.xoeris.raven.test.hello", table.Packages[0].Name);
        Assert.Equal(4, table.TotalEntryCount);

        Assert.True(table.TryResolveDisplayValue(0x7F010000u, out string appName));
        Assert.Equal("Hello RAVEN", appName);

        Assert.True(table.TryResolveDisplayValue(0x7F020000u, out string color));
        Assert.Equal("#FF336699", color);

        Assert.True(table.TryResolveDisplayValue(0x7F030000u, out string dimen));
        Assert.Equal("16dp", dimen);

        var styleEntry = table.GetBestEntry(0x7F040000u);
        Assert.NotNull(styleEntry);
        Assert.True(styleEntry!.IsComplex);
        Assert.Equal("AppTheme", styleEntry.Name);
        Assert.Single(styleEntry.BagItems);
    }

    [Fact]
    public void ApkReader_ParsesPureDexCompatibleApkWithV2Signature()
    {
        byte[] arsc = SyntheticApkBuilder.BuildArsc("com.xoeris.raven.test.hello", "Hello RAVEN");
        byte[] axml = SyntheticApkBuilder.BuildManifestAxml(
            "com.xoeris.raven.test.hello",
            versionCode: 42,
            versionName: "2.1.0",
            minSdk: 21,
            targetSdk: 34,
            permissions: ["android.permission.INTERNET"]);
        byte[] dex = SyntheticApkBuilder.BuildDex(
            "Lcom/xoeris/raven/test/hello/MainActivity;",
            "Landroid/app/Activity;",
            [
                ("Landroid/app/Activity;", "onCreate"),
                ("Landroid/widget/TextView;", "setText"),
                ("Landroid/util/Log;", "i"),
            ]);
        byte[] apk = SyntheticApkBuilder.BuildApk(axml, arsc, dex, injectV2SigningBlock: true);

        using var ms = new MemoryStream(apk);
        var pkg = ApkReader.ReadStream(ms, "hello.apk");

        Assert.True(pkg.Signatures.HasV2Signature);
        Assert.True(pkg.Signatures.IsSigned);
        Assert.Equal("com.xoeris.raven.test.hello", pkg.Manifest.PackageName);
        Assert.Equal(42, pkg.Manifest.VersionCode);
        Assert.Equal("2.1.0", pkg.Manifest.VersionName);
        Assert.Equal(21, pkg.Manifest.MinSdkVersion);
        Assert.Equal(34, pkg.Manifest.TargetSdkVersion);
        Assert.Equal("Hello RAVEN", pkg.Manifest.Application.Label);
        Assert.Single(pkg.Manifest.UsesPermissions, "android.permission.INTERNET");

        var launcher = Assert.Single(pkg.Manifest.LauncherActivities);
        Assert.Equal("com.xoeris.raven.test.hello.MainActivity", launcher.Name);

        var dexFile = Assert.Single(pkg.DexFiles);
        Assert.True(dexFile.ChecksumValid);
        Assert.True(dexFile.Sha1Valid);
        Assert.Equal(3, pkg.ApiUsage.ReferencedAndroidApis.Count);

        Assert.Equal(CompatibilityVerdict.Compatible, pkg.Compatibility.Verdict);
        Assert.Contains("Phase 2", pkg.Compatibility.TargetPhase);
    }

    [Fact]
    public void CompatibilityAnalyzer_FlagsArmOnlyNativeAsUnsupported()
    {
        byte[] axml = SyntheticApkBuilder.BuildManifestAxml("com.xoeris.raven.test.armonly");
        byte[] dex = SyntheticApkBuilder.BuildDex(
            "Lcom/xoeris/raven/test/armonly/MainActivity;",
            "Landroid/app/Activity;",
            [("Landroid/app/Activity;", "onCreate")]);
        byte[] apk = SyntheticApkBuilder.BuildApk(
            axml,
            resourcesArsc: null,
            classesDex: dex,
            extraEntries: new Dictionary<string, byte[]>
            {
                ["lib/arm64-v8a/libnative.so"] = [0x7F, (byte)'E', (byte)'L', (byte)'F'],
            });

        using var ms = new MemoryStream(apk);
        var pkg = ApkReader.ReadStream(ms, "armonly.apk");

        Assert.Equal(CompatibilityVerdict.Unsupported, pkg.Compatibility.Verdict);
        Assert.Contains(pkg.Compatibility.Findings, f => f.Code == "ARM_ONLY_NATIVE");
    }

    [Fact]
    public void CompatibilityAnalyzer_FlagsGmsAndComposeAndX86NativeAsPartial()
    {
        byte[] axml = SyntheticApkBuilder.BuildManifestAxml("com.xoeris.raven.test.complex");
        byte[] dex = SyntheticApkBuilder.BuildDex(
            "Lcom/xoeris/raven/test/complex/MainActivity;",
            "Landroid/app/Activity;",
            [
                ("Lcom/google/android/gms/common/GoogleApiAvailability;", "getInstance"),
                ("Landroidx/compose/runtime/Composer;", "startRestartGroup"),
                ("Landroid/webkit/WebView;", "loadUrl"),
            ]);
        byte[] apk = SyntheticApkBuilder.BuildApk(
            axml,
            resourcesArsc: null,
            classesDex: dex,
            extraEntries: new Dictionary<string, byte[]>
            {
                ["lib/x86_64/libengine.so"] = [0x7F, (byte)'E', (byte)'L', (byte)'F'],
                ["lib/arm64-v8a/libengine.so"] = [0x7F, (byte)'E', (byte)'L', (byte)'F'],
            });

        using var ms = new MemoryStream(apk);
        var pkg = ApkReader.ReadStream(ms, "complex.apk");

        Assert.Equal(CompatibilityVerdict.Partial, pkg.Compatibility.Verdict);
        Assert.True(pkg.ApiUsage.UsesGooglePlayServices);
        Assert.True(pkg.ApiUsage.UsesJetpackCompose);
        Assert.True(pkg.ApiUsage.UsesWebView);
        Assert.Contains(pkg.Compatibility.Findings, f => f.Code == "NATIVE_X86_64");
        Assert.Contains(pkg.Compatibility.Findings, f => f.Code == "GOOGLE_PLAY_SERVICES");
        Assert.Contains(pkg.Compatibility.Findings, f => f.Code == "JETPACK_COMPOSE");
        Assert.Contains(pkg.Compatibility.Findings, f => f.Code == "WEBVIEW");
    }

    [Fact]
    public void AxmlDocument_RendersReadableXml()
    {
        byte[] arsc = SyntheticApkBuilder.BuildArsc("com.xoeris.raven.test.xml", "XML Demo");
        byte[] axml = SyntheticApkBuilder.BuildManifestAxml("com.xoeris.raven.test.xml", utf8Strings: true);
        var doc = AxmlParser.Parse(axml);
        string xml = doc.ToXmlString(ArscParser.Parse(arsc));

        Assert.Contains("<manifest", xml);
        Assert.Contains("package=\"com.xoeris.raven.test.xml\"", xml);
        Assert.Contains("android:label=\"XML Demo\"", xml);
        Assert.Contains("android.intent.action.MAIN", xml);
    }
}
