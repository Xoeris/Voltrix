using System.Text.Json;
using System.Text.Json.Serialization;
using Xoeris.Raven.Pkg.Apk;
using Xoeris.Raven.Pkg.Compatibility;
using Xoeris.Raven.Pkg.Resources;

namespace Xoeris.Raven.Tools.Inspect;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            PrintUsage();
            return args.Length == 0 ? 2 : 0;
        }

        string? apkPath = null;
        bool json = false;
        bool showManifest = false;
        bool showResources = false;
        bool showDex = false;
        bool showApis = false;

        foreach (string arg in args)
        {
            switch (arg)
            {
                case "--json": json = true; break;
                case "--manifest": showManifest = true; break;
                case "--resources": showResources = true; break;
                case "--dex": showDex = true; break;
                case "--apis": showApis = true; break;
                case "--all":
                    showManifest = showResources = showDex = showApis = true;
                    break;
                default:
                    if (arg.StartsWith('-'))
                    {
                        Console.Error.WriteLine($"Unknown option: {arg}");
                        PrintUsage();
                        return 2;
                    }
                    apkPath = arg;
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
            var pkg = ApkReader.ReadFile(apkPath);
            if (json)
                PrintJson(pkg, showApis);
            else
                PrintHuman(pkg, showManifest, showResources, showDex, showApis);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error inspecting '{apkPath}': {ex.Message}");
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage: raven-inspect <apk-path> [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --json        Emit machine-readable JSON summary");
        Console.WriteLine("  --manifest    Print decoded AndroidManifest.xml");
        Console.WriteLine("  --resources   Print resources.arsc strings, colors, and dimensions");
        Console.WriteLine("  --dex         Print DEX file stats and defined classes");
        Console.WriteLine("  --apis        Print referenced Android framework APIs");
        Console.WriteLine("  --all         Enable all detail sections");
        Console.WriteLine("  -h, --help    Show this help message");
    }

    private static void PrintHuman(ApkPackage pkg, bool showManifest, bool showResources, bool showDex, bool showApis)
    {
        var m = pkg.Manifest;
        Console.WriteLine($"=== RAVEN APK Inspection: {Path.GetFileName(pkg.FilePath)} ===");
        Console.WriteLine($"File:         {pkg.FilePath} ({FormatBytes(pkg.FileSize)}, {pkg.ZipEntryCount} ZIP entries)");
        Console.WriteLine($"SHA-256:      {pkg.FileSha256}");
        Console.WriteLine($"Signatures:   {pkg.Signatures.Summary}");
        Console.WriteLine();

        Console.WriteLine("[Manifest]");
        Console.WriteLine($"  Package:    {m.PackageName}");
        Console.WriteLine($"  Label:      {m.Application.Label ?? "(unset)"}");
        Console.WriteLine($"  Version:    {m.VersionName ?? "?"} (code {m.VersionCode?.ToString() ?? "?"})");
        Console.WriteLine($"  SDK:        min={m.MinSdkVersion?.ToString() ?? "?"}  target={m.TargetSdkVersion?.ToString() ?? "?"}  compile={m.CompileSdkVersion?.ToString() ?? "?"}");
        Console.WriteLine($"  App class:  {m.Application.Name ?? "(default)"}  theme={m.Application.Theme ?? "(default)"}  debuggable={m.Application.Debuggable}");

        var launchers = m.LauncherActivities.ToList();
        if (launchers.Count > 0)
            Console.WriteLine($"  Launcher:   {string.Join(", ", launchers.Select(a => a.Name))}");
        Console.WriteLine($"  Components: {m.Activities.Count} activities, {m.Services.Count} services, {m.Receivers.Count} receivers, {m.Providers.Count} providers");

        if (m.UsesPermissions.Count > 0)
        {
            Console.WriteLine($"  Permissions ({m.UsesPermissions.Count}):");
            foreach (var p in m.UsesPermissions)
                Console.WriteLine($"    - {p}");
        }

        if (m.UsesFeatures.Count > 0)
        {
            Console.WriteLine($"  Features ({m.UsesFeatures.Count}):");
            foreach (var f in m.UsesFeatures)
            {
                string label = f.Name ?? (f.GlEsVersion.HasValue ? $"glEsVersion=0x{f.GlEsVersion.Value:X8}" : "(unnamed)");
                Console.WriteLine($"    - {label} (required={f.Required})");
            }
        }

        Console.WriteLine();
        Console.WriteLine("[Resources]");
        if (pkg.Resources is null)
        {
            Console.WriteLine("  (no resources.arsc)");
        }
        else
        {
            Console.WriteLine($"  Global strings: {pkg.Resources.GlobalStrings.Count}, Packages: {pkg.Resources.Packages.Count}, Unique IDs: {pkg.Resources.TotalEntryCount}");
            foreach (var rp in pkg.Resources.Packages)
            {
                string typeSummary = string.Join(", ", rp.TypeEntryCounts.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));
                Console.WriteLine($"  Package 0x{rp.Id:X2} ({rp.Name}): {typeSummary}");
            }
        }

        Console.WriteLine();
        Console.WriteLine("[DEX & API Usage]");
        int totalClasses = pkg.DexFiles.Sum(d => d.ClassDefCount);
        int totalMethods = pkg.DexFiles.Sum(d => d.MethodCount);
        int totalFields = pkg.DexFiles.Sum(d => d.FieldCount);
        Console.WriteLine($"  DEX files:  {pkg.DexFiles.Count} ({totalClasses} classes, {totalMethods} method refs, {totalFields} field refs)");
        Console.WriteLine($"  Framework:  {pkg.ApiUsage.ReferencedAndroidApis.Count} unique external android.*/dalvik.* method refs across {pkg.ApiUsage.AndroidPackageCounts.Count} packages");
        if (pkg.ApiUsage.AndroidPackageCounts.Count > 0)
        {
            var top = pkg.ApiUsage.AndroidPackageCounts.Take(8).Select(kv => $"{kv.Key} ({kv.Value})");
            Console.WriteLine($"  Top pkgs:   {string.Join(", ", top)}");
        }

        Console.WriteLine();
        Console.WriteLine("[Native Libraries & Assets]");
        if (pkg.NativeLibraries.Count == 0)
        {
            Console.WriteLine("  Native:     None (pure DEX)");
        }
        else
        {
            Console.WriteLine($"  ABIs:       {string.Join(", ", pkg.NativeAbis)} ({pkg.NativeLibraries.Count} .so files)");
            foreach (var grp in pkg.NativeLibraries.GroupBy(l => l.Abi))
                Console.WriteLine($"    {grp.Key}: {string.Join(", ", grp.Select(l => l.FileName))}");
        }
        Console.WriteLine($"  Assets:     {pkg.AssetPaths.Count} files");

        Console.WriteLine();
        Console.WriteLine("[Compatibility Verdict]");
        Console.WriteLine($"  Verdict:      {pkg.Compatibility.Verdict}");
        Console.WriteLine($"  Target Phase: {pkg.Compatibility.TargetPhase}");
        foreach (var f in pkg.Compatibility.Findings)
            Console.WriteLine($"  [{f.Severity.ToUpperInvariant()}] {f.Code}: {f.Message}");

        if (showManifest)
        {
            Console.WriteLine();
            Console.WriteLine("[Decoded AndroidManifest.xml]");
            Console.Write(pkg.RawManifest.ToXmlString(pkg.Resources));
        }

        if (showResources && pkg.Resources != null)
        {
            Console.WriteLine();
            Console.WriteLine("[Resource Dump (strings / colors / dimens)]");
            DumpResourceType(pkg.Resources, "string", 50);
            DumpResourceType(pkg.Resources, "color", 50);
            DumpResourceType(pkg.Resources, "dimen", 50);
        }

        if (showDex)
        {
            Console.WriteLine();
            Console.WriteLine("[DEX Details]");
            foreach (var dex in pkg.DexFiles)
            {
                Console.WriteLine($"  {dex.EntryName}: v{dex.Version}, {FormatBytes(dex.FileSize)}, adler32={(dex.ChecksumValid ? "ok" : "BAD")}, sha1={(dex.Sha1Valid ? "ok" : "BAD")}, classes={dex.ClassDefCount}, methods={dex.MethodCount}");
                foreach (var cls in dex.DefinedClasses.Take(50))
                    Console.WriteLine($"    class {cls.ClassName}" + (cls.SuperClassName != null ? $" : {cls.SuperClassName}" : ""));
                if (dex.DefinedClasses.Count > 50)
                    Console.WriteLine($"    ... (+{dex.DefinedClasses.Count - 50} more classes)");
            }
        }

        if (showApis)
        {
            Console.WriteLine();
            Console.WriteLine("[Referenced Android Framework APIs]");
            foreach (var api in pkg.ApiUsage.ReferencedAndroidApis)
                Console.WriteLine($"  {api}");
        }
    }

    private static void DumpResourceType(ArscTable arsc, string typeName, int limit)
    {
        var items = arsc.GetUniqueEntriesByType(typeName).Take(limit).ToList();
        if (items.Count == 0) return;
        Console.WriteLine($"  -- {typeName} ({items.Count} shown) --");
        foreach (var e in items)
        {
            string val = e.IsComplex
                ? $"<bag: {e.BagItems.Count} items>"
                : e.Value?.Format(arsc.GlobalStrings, arsc) ?? "(null)";
            Console.WriteLine($"    0x{e.ResourceId:X8} {e.TypeName}/{e.Name} [{e.Config.QualifierString}] = {val}");
        }
    }

    private static void PrintJson(ApkPackage pkg, bool includeApis)
    {
        var payload = new
        {
            filePath = pkg.FilePath,
            fileSize = pkg.FileSize,
            sha256 = pkg.FileSha256,
            signatures = pkg.Signatures,
            manifest = new
            {
                pkg.Manifest.PackageName,
                pkg.Manifest.VersionCode,
                pkg.Manifest.VersionName,
                pkg.Manifest.MinSdkVersion,
                pkg.Manifest.TargetSdkVersion,
                pkg.Manifest.CompileSdkVersion,
                application = pkg.Manifest.Application,
                permissions = pkg.Manifest.UsesPermissions,
                features = pkg.Manifest.UsesFeatures,
                launcherActivities = pkg.Manifest.LauncherActivities.Select(a => a.Name),
                activitiesCount = pkg.Manifest.Activities.Count,
                servicesCount = pkg.Manifest.Services.Count,
                receiversCount = pkg.Manifest.Receivers.Count,
                providersCount = pkg.Manifest.Providers.Count,
            },
            resources = pkg.Resources == null
                ? null
                : new
                {
                    globalStrings = pkg.Resources.GlobalStrings.Count,
                    uniqueEntries = pkg.Resources.TotalEntryCount,
                    packages = pkg.Resources.Packages.Select(p => new { p.Id, p.Name, types = p.TypeEntryCounts }),
                },
            dex = pkg.DexFiles.Select(d => new
            {
                d.EntryName,
                d.Version,
                d.FileSize,
                d.ChecksumValid,
                d.Sha1Valid,
                d.ClassDefCount,
                d.MethodCount,
                d.FieldCount,
            }),
            nativeAbis = pkg.NativeAbis,
            nativeLibraries = pkg.NativeLibraries,
            assetsCount = pkg.AssetPaths.Count,
            apiUsage = new
            {
                uniqueAndroidApiCount = pkg.ApiUsage.ReferencedAndroidApis.Count,
                pkg.ApiUsage.AndroidPackageCounts,
                pkg.ApiUsage.UsesGooglePlayServices,
                pkg.ApiUsage.UsesFirebase,
                pkg.ApiUsage.UsesJetpackCompose,
                pkg.ApiUsage.UsesWebView,
                pkg.ApiUsage.UsesOpenGlEs,
                pkg.ApiUsage.UsesMedia,
                pkg.ApiUsage.UsesSqlite,
                apis = includeApis ? pkg.ApiUsage.ReferencedAndroidApis : null,
            },
            compatibility = pkg.Compatibility,
        };

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() },
        };
        Console.WriteLine(JsonSerializer.Serialize(payload, options));
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KiB";
        return $"{bytes / (1024.0 * 1024.0):0.00} MiB";
    }
}
