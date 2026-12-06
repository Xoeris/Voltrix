using Xoeris.Raven.Pkg.Apk;
using Xoeris.Raven.Pkg.Dex;
using Xoeris.Raven.Pkg.Manifest;

namespace Xoeris.Raven.Pkg.Compatibility;

public enum CompatibilityVerdict
{
    Compatible,
    Partial,
    Unsupported,
}

public sealed record CompatibilityFinding(string Severity, string Code, string Message);

public sealed class CompatibilityReport
{
    public const int TargetPlatformApiLevel = 34; // Android 14 (ADR-002)

    public CompatibilityVerdict Verdict { get; init; }
    public required string TargetPhase { get; init; }
    public IReadOnlyList<CompatibilityFinding> Findings { get; init; } = Array.Empty<CompatibilityFinding>();
}

/// <summary>
/// Evaluates an inspected APK against RAVEN's v1/phased compatibility criteria.
/// </summary>
public static class CompatibilityAnalyzer
{
    private static readonly HashSet<string> UnsupportedRequiredFeatures = new(StringComparer.Ordinal)
    {
        "android.hardware.telephony",
        "android.hardware.telephony.gsm",
        "android.hardware.telephony.cdma",
        "android.hardware.nfc",
        "android.hardware.nfc.hce",
        "android.hardware.sensor.barometer",
        "android.hardware.biometrics",
        "android.hardware.fingerprint",
    };

    public static CompatibilityReport Analyze(
        AndroidManifest manifest,
        ApkSignatureInfo signatures,
        IReadOnlyList<DexFile> dexFiles,
        ApiUsageSummary apiUsage,
        IReadOnlyList<string> nativeAbis)
    {
        var findings = new List<CompatibilityFinding>();
        bool hasBlocker = false;
        bool hasWarning = false;
        int minPhase = 2;

        // 1. Package & DEX sanity
        if (string.IsNullOrWhiteSpace(manifest.PackageName))
        {
            hasBlocker = true;
            findings.Add(new("blocker", "NO_PACKAGE", "AndroidManifest.xml is missing a package name."));
        }

        if (dexFiles.Count == 0)
        {
            hasBlocker = true;
            findings.Add(new("blocker", "NO_DEX", "APK contains no classes*.dex bytecode."));
        }

        foreach (var dex in dexFiles)
        {
            if (!dex.ChecksumValid || !dex.Sha1Valid)
            {
                hasWarning = true;
                findings.Add(new("warning", "DEX_HASH_MISMATCH", $"{dex.EntryName} failed Adler32/SHA-1 integrity check."));
            }
        }

        // 2. Signature check
        if (!signatures.IsSigned)
        {
            hasWarning = true;
            findings.Add(new("warning", "UNSIGNED_APK", "APK has no v1/v2/v3 signature; RAVEN installer will reject unsigned APKs unless sideload-override is enabled."));
        }

        // 3. SDK level check
        if (manifest.MinSdkVersion is int minSdk && minSdk > CompatibilityReport.TargetPlatformApiLevel)
        {
            hasBlocker = true;
            findings.Add(new("blocker", "MIN_SDK_TOO_HIGH", $"minSdkVersion={minSdk} exceeds RAVEN's Android 14 (API {CompatibilityReport.TargetPlatformApiLevel}) baseline."));
        }

        // 4. Native ABI coverage
        if (nativeAbis.Count > 0)
        {
            bool hasX86_64 = nativeAbis.Contains("x86_64", StringComparer.Ordinal);
            if (!hasX86_64)
            {
                hasBlocker = true;
                minPhase = Math.Max(minPhase, 7);
                findings.Add(new("blocker", "ARM_ONLY_NATIVE", $"Native libraries only target [{string.Join(", ", nativeAbis)}] (no x86_64 .so); ARM binary translation is out of v1 scope."));
            }
            else
            {
                hasWarning = true;
                minPhase = Math.Max(minPhase, 6);
                findings.Add(new("warning", "NATIVE_X86_64", "APK ships x86_64 native .so libraries; requires Phase 6 bionic-compat loader."));
            }
        }
        else
        {
            findings.Add(new("info", "PURE_DEX", "Pure Java/Kotlin bytecode (no native .so libraries) — ideal v1 candidate."));
        }

        // 5. Required hardware/software features
        foreach (var feat in manifest.UsesFeatures)
        {
            if (feat.Required && !string.IsNullOrEmpty(feat.Name) && UnsupportedRequiredFeatures.Contains(feat.Name))
            {
                hasBlocker = true;
                findings.Add(new("blocker", "UNSUPPORTED_FEATURE", $"Requires unsupported hardware feature: {feat.Name}."));
            }
            if (feat.Required && feat.GlEsVersion is uint gl && gl >= 0x00020000u)
            {
                hasWarning = true;
                minPhase = Math.Max(minPhase, 5);
                findings.Add(new("warning", "REQUIRES_GLES", $"Requires OpenGL ES {gl >> 16}.{gl & 0xFFFF} (Phase 5 Mesa GLES path)."));
            }
        }

        // 6. High-risk API dependencies
        if (apiUsage.UsesGooglePlayServices)
        {
            hasWarning = true;
            findings.Add(new("warning", "GOOGLE_PLAY_SERVICES", "References com.google.android.gms.*; Play Services is a non-goal (app may degrade or fail unless optional)."));
        }
        if (apiUsage.UsesFirebase)
        {
            hasWarning = true;
            findings.Add(new("warning", "FIREBASE", "References com.google.firebase.*; push/analytics features will be unavailable."));
        }
        if (apiUsage.UsesJetpackCompose)
        {
            hasWarning = true;
            minPhase = Math.Max(minPhase, 7);
            findings.Add(new("warning", "JETPACK_COMPOSE", "Uses Jetpack Compose (androidx.compose.*); Compose Skia parity is deferred to Phase 7."));
        }
        if (apiUsage.UsesWebView)
        {
            hasWarning = true;
            minPhase = Math.Max(minPhase, 7);
            findings.Add(new("warning", "WEBVIEW", "Uses android.webkit.* (WebView); WebView backend is deferred to Phase 7."));
        }
        if (apiUsage.UsesOpenGlEs)
        {
            minPhase = Math.Max(minPhase, 5);
            findings.Add(new("info", "OPENGL_ES", "References OpenGL ES APIs (Phase 5)."));
        }
        if (apiUsage.UsesMedia)
        {
            minPhase = Math.Max(minPhase, 4);
            findings.Add(new("info", "MEDIA_APIS", "References android.media.* (Phase 4/5 PipeWire/ffmpeg)."));
        }
        if (apiUsage.UsesSqlite)
        {
            minPhase = Math.Max(minPhase, 3);
            findings.Add(new("info", "SQLITE", "Uses SQLite databases (Phase 3)."));
        }

        var verdict = hasBlocker
            ? CompatibilityVerdict.Unsupported
            : hasWarning
                ? CompatibilityVerdict.Partial
                : CompatibilityVerdict.Compatible;

        string targetPhase = minPhase switch
        {
            <= 2 => "Phase 2 (First pixels)",
            3 => "Phase 3 (Real app shape)",
            4 => "Phase 4 (Desktop integration & audio)",
            5 => "Phase 5 (Graphics acceleration & media)",
            6 => "Phase 6 (x86_64 native code)",
            _ => "Phase 7 (Long tail / Compose / WebView / ARM)",
        };

        return new CompatibilityReport
        {
            Verdict = verdict,
            TargetPhase = targetPhase,
            Findings = findings,
        };
    }
}
