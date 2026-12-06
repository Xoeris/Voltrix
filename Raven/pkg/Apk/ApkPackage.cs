using Xoeris.Raven.Pkg.Axml;
using Xoeris.Raven.Pkg.Compatibility;
using Xoeris.Raven.Pkg.Dex;
using Xoeris.Raven.Pkg.Manifest;
using Xoeris.Raven.Pkg.Resources;

namespace Xoeris.Raven.Pkg.Apk;

public sealed record NativeLibEntry(string Abi, string FileName, string ZipPath, long UncompressedSize);

public sealed class ApkPackage
{
    public required string FilePath { get; init; }
    public long FileSize { get; init; }
    public required string FileSha256 { get; init; }
    public int ZipEntryCount { get; init; }

    public required ApkSignatureInfo Signatures { get; init; }
    public required AxmlDocument RawManifest { get; init; }
    public required AndroidManifest Manifest { get; init; }
    public ArscTable? Resources { get; init; }
    public IReadOnlyList<DexFile> DexFiles { get; init; } = Array.Empty<DexFile>();
    public required ApiUsageSummary ApiUsage { get; init; }
    public IReadOnlyList<NativeLibEntry> NativeLibraries { get; init; } = Array.Empty<NativeLibEntry>();
    public IReadOnlyList<string> NativeAbis { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> AssetPaths { get; init; } = Array.Empty<string>();
    public required CompatibilityReport Compatibility { get; init; }
}
