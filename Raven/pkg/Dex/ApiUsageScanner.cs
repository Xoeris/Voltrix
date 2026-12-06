namespace Xoeris.Raven.Pkg.Dex;

public sealed class ApiUsageSummary
{
    public IReadOnlyDictionary<string, int> AndroidPackageCounts { get; init; } = new Dictionary<string, int>();
    public IReadOnlyList<string> ReferencedAndroidApis { get; init; } = Array.Empty<string>();
    public bool UsesGooglePlayServices { get; init; }
    public bool UsesFirebase { get; init; }
    public bool UsesJetpackCompose { get; init; }
    public bool UsesWebView { get; init; }
    public bool UsesOpenGlEs { get; init; }
    public bool UsesCamera { get; init; }
    public bool UsesBluetooth { get; init; }
    public bool UsesLocation { get; init; }
    public bool UsesMedia { get; init; }
    public bool UsesSqlite { get; init; }
    public bool UsesKotlinStdlib { get; init; }
}

/// <summary>
/// Scans parsed DEX files to determine which Android framework APIs and high-risk subsystems an APK calls.
/// </summary>
public static class ApiUsageScanner
{
    public static ApiUsageSummary Scan(IEnumerable<DexFile> dexFiles)
    {
        var definedClasses = new HashSet<string>(StringComparer.Ordinal);
        var allDex = dexFiles.ToList();
        foreach (var dex in allDex)
            foreach (var cls in dex.DefinedClasses)
                definedClasses.Add(cls.ClassName);

        var pkgCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var uniqueAndroidMethods = new HashSet<string>(StringComparer.Ordinal);

        bool usesGms = false;
        bool usesFirebase = false;
        bool usesCompose = false;
        bool usesWebView = false;
        bool usesGl = false;
        bool usesCamera = false;
        bool usesBluetooth = false;
        bool usesLocation = false;
        bool usesMedia = false;
        bool usesSqlite = false;
        bool usesKotlin = false;

        foreach (var dex in allDex)
        {
            foreach (var m in dex.MethodRefs)
            {
                string cls = m.ClassName;
                if (string.IsNullOrEmpty(cls))
                    continue;

                if (cls.StartsWith("com.google.android.gms.", StringComparison.Ordinal))
                    usesGms = true;
                else if (cls.StartsWith("com.google.firebase.", StringComparison.Ordinal))
                    usesFirebase = true;
                else if (cls.StartsWith("androidx.compose.", StringComparison.Ordinal))
                    usesCompose = true;
                else if (cls.StartsWith("kotlin.", StringComparison.Ordinal))
                    usesKotlin = true;

                // Only count external Android / Dalvik framework calls (not classes bundled inside the APK itself)
                if (definedClasses.Contains(cls))
                    continue;

                if (cls.StartsWith("android.", StringComparison.Ordinal) ||
                    cls.StartsWith("dalvik.", StringComparison.Ordinal))
                {
                    string sig = $"{cls}#{m.Name}";
                    if (uniqueAndroidMethods.Add(sig))
                    {
                        string pkg = GetPackagePrefix(cls);
                        pkgCounts[pkg] = pkgCounts.TryGetValue(pkg, out int c) ? c + 1 : 1;
                    }

                    if (cls.StartsWith("android.webkit.", StringComparison.Ordinal))
                        usesWebView = true;
                    else if (cls.StartsWith("android.opengl.", StringComparison.Ordinal) ||
                             cls.StartsWith("javax.microedition.khronos.", StringComparison.Ordinal))
                        usesGl = true;
                    else if (cls.StartsWith("android.hardware.camera2.", StringComparison.Ordinal) ||
                             cls.Equals("android.hardware.Camera", StringComparison.Ordinal))
                        usesCamera = true;
                    else if (cls.StartsWith("android.bluetooth.", StringComparison.Ordinal))
                        usesBluetooth = true;
                    else if (cls.StartsWith("android.location.", StringComparison.Ordinal))
                        usesLocation = true;
                    else if (cls.StartsWith("android.media.", StringComparison.Ordinal))
                        usesMedia = true;
                    else if (cls.StartsWith("android.database.sqlite.", StringComparison.Ordinal))
                        usesSqlite = true;
                }
            }
        }

        var sortedApis = uniqueAndroidMethods.OrderBy(s => s, StringComparer.Ordinal).ToList();

        return new ApiUsageSummary
        {
            AndroidPackageCounts = pkgCounts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            ReferencedAndroidApis = sortedApis,
            UsesGooglePlayServices = usesGms,
            UsesFirebase = usesFirebase,
            UsesJetpackCompose = usesCompose,
            UsesWebView = usesWebView,
            UsesOpenGlEs = usesGl,
            UsesCamera = usesCamera,
            UsesBluetooth = usesBluetooth,
            UsesLocation = usesLocation,
            UsesMedia = usesMedia,
            UsesSqlite = usesSqlite,
            UsesKotlinStdlib = usesKotlin,
        };
    }

    private static string GetPackagePrefix(string className)
    {
        int lastDot = className.LastIndexOf('.');
        return lastDot > 0 ? className[..lastDot] : className;
    }
}
