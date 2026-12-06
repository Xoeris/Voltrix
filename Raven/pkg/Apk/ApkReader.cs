using System.IO.Compression;
using System.Security.Cryptography;
using Xoeris.Raven.Pkg.Axml;
using Xoeris.Raven.Pkg.Compatibility;
using Xoeris.Raven.Pkg.Dex;
using Xoeris.Raven.Pkg.Manifest;
using Xoeris.Raven.Pkg.Resources;

namespace Xoeris.Raven.Pkg.Apk;

/// <summary>
/// Reads and analyzes an Android .apk package (ZIP, signature block, resources.arsc, AndroidManifest.xml, classes*.dex, lib/, assets/).
/// </summary>
public static class ApkReader
{
    public static ApkPackage ReadFile(string path, bool verifyDexHashes = true)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"APK file not found: {path}", path);

        using var fs = File.OpenRead(path);
        return ReadStream(fs, Path.GetFullPath(path), verifyDexHashes);
    }

    public static ApkPackage ReadStream(Stream stream, string displayPath = "<stream>", bool verifyDexHashes = true)
    {
        long fileSize = stream.CanSeek ? stream.Length : 0;

        string fileSha256 = string.Empty;
        if (stream.CanSeek)
        {
            stream.Position = 0;
            fileSha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            stream.Position = 0;
        }

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

        var signatures = ApkSignatureInspector.Inspect(stream, archive);

        // 1. Parse resources.arsc first so ManifestParser can resolve @string/@drawable refs
        ArscTable? arsc = null;
        var arscEntry = archive.GetEntry("resources.arsc");
        if (arscEntry != null)
        {
            byte[] arscBytes = ReadEntryBytes(arscEntry);
            arsc = ArscParser.Parse(arscBytes);
        }

        // 2. Parse AndroidManifest.xml
        var manifestEntry = archive.GetEntry("AndroidManifest.xml")
            ?? throw new InvalidDataException($"APK '{displayPath}' is missing AndroidManifest.xml.");
        byte[] manifestBytes = ReadEntryBytes(manifestEntry);
        var rawManifest = AxmlParser.Parse(manifestBytes);
        var manifest = ManifestParser.Parse(rawManifest, arsc);

        // 3. Parse all classes*.dex files in deterministic order
        var dexEntries = archive.Entries
            .Where(e => IsRootDexEntry(e.FullName))
            .OrderBy(e => e.FullName, StringComparer.Ordinal)
            .ToList();

        var dexFiles = new List<DexFile>(dexEntries.Count);
        foreach (var dexEntry in dexEntries)
        {
            byte[] dexBytes = ReadEntryBytes(dexEntry);
            dexFiles.Add(DexParser.Parse(dexBytes, dexEntry.FullName, verifyDexHashes));
        }

        // 4. Scan API usage
        var apiUsage = ApiUsageScanner.Scan(dexFiles);

        // 5. Inventory native libraries and assets
        var nativeLibs = new List<NativeLibEntry>();
        var abis = new SortedSet<string>(StringComparer.Ordinal);
        var assets = new List<string>();

        foreach (var entry in archive.Entries)
        {
            string name = entry.FullName;
            if (name.StartsWith("lib/", StringComparison.Ordinal) &&
                name.EndsWith(".so", StringComparison.Ordinal))
            {
                string[] parts = name.Split('/');
                if (parts.Length >= 3)
                {
                    string abi = parts[1];
                    string libFile = parts[^1];
                    abis.Add(abi);
                    nativeLibs.Add(new NativeLibEntry(abi, libFile, name, entry.Length));
                }
            }
            else if (name.StartsWith("assets/", StringComparison.Ordinal) && !name.EndsWith('/'))
            {
                assets.Add(name["assets/".Length..]);
            }
        }

        var compat = CompatibilityAnalyzer.Analyze(manifest, signatures, dexFiles, apiUsage, abis.ToList());

        return new ApkPackage
        {
            FilePath = displayPath,
            FileSize = fileSize,
            FileSha256 = fileSha256,
            ZipEntryCount = archive.Entries.Count,
            Signatures = signatures,
            RawManifest = rawManifest,
            Manifest = manifest,
            Resources = arsc,
            DexFiles = dexFiles,
            ApiUsage = apiUsage,
            NativeLibraries = nativeLibs,
            NativeAbis = abis.ToList(),
            AssetPaths = assets,
            Compatibility = compat,
        };
    }

    private static bool IsRootDexEntry(string fullName)
    {
        if (fullName.Contains('/'))
            return false;
        return fullName.StartsWith("classes", StringComparison.Ordinal) &&
               fullName.EndsWith(".dex", StringComparison.Ordinal);
    }

    private static byte[] ReadEntryBytes(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        using var ms = new MemoryStream(entry.Length > 0 && entry.Length < int.MaxValue ? (int)entry.Length : 4096);
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
