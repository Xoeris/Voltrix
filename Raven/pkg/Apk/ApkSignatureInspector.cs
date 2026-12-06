using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Xoeris.Raven.Pkg.Apk;

public sealed class ApkSignatureInfo
{
    public bool HasV1JarSignature { get; init; }
    public bool HasV2Signature { get; init; }
    public bool HasV3Signature { get; init; }
    public bool HasV31Signature { get; init; }
    public IReadOnlyList<string> JarSignatureEntries { get; init; } = Array.Empty<string>();
    public string? SigningBlockSha256 { get; init; }

    public bool IsSigned => HasV1JarSignature || HasV2Signature || HasV3Signature || HasV31Signature;

    public string Summary
    {
        get
        {
            var schemes = new List<string>();
            if (HasV1JarSignature) schemes.Add("v1 (JAR)");
            if (HasV2Signature) schemes.Add("v2");
            if (HasV3Signature) schemes.Add("v3");
            if (HasV31Signature) schemes.Add("v3.1");
            return schemes.Count == 0 ? "Unsigned" : string.Join(", ", schemes);
        }
    }
}

/// <summary>
/// Inspects APK v1 (JAR META-INF) and APK Signature Scheme v2/v3/v3.1 signing blocks.
/// </summary>
public static class ApkSignatureInspector
{
    private const uint EocdSignature = 0x06054b50u;
    private const uint ApkSigV2BlockId = 0x7109871au;
    private const uint ApkSigV3BlockId = 0xf05368c0u;
    private const uint ApkSigV31BlockId = 0x1b93ad61u;
    private static readonly byte[] ApkSigBlockMagic = Encoding.ASCII.GetBytes("APK Sig Block 42");

    public static ApkSignatureInfo Inspect(Stream apkStream, ZipArchive archive)
    {
        var jarEntries = new List<string>();
        bool hasSf = false;
        bool hasSigBlock = false;
        foreach (var entry in archive.Entries)
        {
            string name = entry.FullName;
            if (!name.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.EndsWith(".SF", StringComparison.OrdinalIgnoreCase))
            {
                hasSf = true;
                jarEntries.Add(name);
            }
            else if (name.EndsWith(".RSA", StringComparison.OrdinalIgnoreCase) ||
                     name.EndsWith(".DSA", StringComparison.OrdinalIgnoreCase) ||
                     name.EndsWith(".EC", StringComparison.OrdinalIgnoreCase))
            {
                hasSigBlock = true;
                jarEntries.Add(name);
            }
        }

        bool hasV2 = false;
        bool hasV3 = false;
        bool hasV31 = false;
        string? sigBlockSha256 = null;

        if (apkStream.CanSeek && apkStream.Length >= 22)
        {
            TryInspectSigningBlock(apkStream, out hasV2, out hasV3, out hasV31, out sigBlockSha256);
        }

        return new ApkSignatureInfo
        {
            HasV1JarSignature = hasSf && hasSigBlock,
            HasV2Signature = hasV2,
            HasV3Signature = hasV3,
            HasV31Signature = hasV31,
            JarSignatureEntries = jarEntries,
            SigningBlockSha256 = sigBlockSha256,
        };
    }

    private static void TryInspectSigningBlock(
        Stream stream,
        out bool hasV2,
        out bool hasV3,
        out bool hasV31,
        out string? sha256)
    {
        hasV2 = false;
        hasV3 = false;
        hasV31 = false;
        sha256 = null;

        long savedPos = stream.Position;
        try
        {
            long fileLen = stream.Length;
            int searchLen = (int)Math.Min(fileLen, 65535 + 22);
            byte[] tail = new byte[searchLen];
            stream.Position = fileLen - searchLen;
            stream.ReadExactly(tail);

            int eocdOffsetInTail = -1;
            for (int i = searchLen - 22; i >= 0; i--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) == EocdSignature)
                {
                    ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
                    if (i + 22 + commentLen == searchLen)
                    {
                        eocdOffsetInTail = i;
                        break;
                    }
                }
            }
            if (eocdOffsetInTail < 0)
                return;

            uint cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdOffsetInTail + 16, 4));
            if (cdOffset < 32 || cdOffset > fileLen)
                return;

            // Read 24-byte footer immediately before Central Directory: [uint64 size][16-byte magic]
            Span<byte> footer = stackalloc byte[24];
            stream.Position = cdOffset - 24;
            stream.ReadExactly(footer);

            if (!footer.Slice(8, 16).SequenceEqual(ApkSigBlockMagic))
                return;

            ulong blockSize = BinaryPrimitives.ReadUInt64LittleEndian(footer.Slice(0, 8));
            if (blockSize < 24 || blockSize > (ulong)cdOffset - 8 || blockSize > 32 * 1024 * 1024)
                return;

            long blockStart = (long)cdOffset - (long)blockSize - 8;
            if (blockStart < 0)
                return;

            Span<byte> leadingSizeBytes = stackalloc byte[8];
            stream.Position = blockStart;
            stream.ReadExactly(leadingSizeBytes);
            ulong leadingSize = BinaryPrimitives.ReadUInt64LittleEndian(leadingSizeBytes);
            if (leadingSize != blockSize)
                return;

            int pairsLen = (int)(blockSize - 24);
            byte[] pairsBuf = new byte[pairsLen];
            stream.ReadExactly(pairsBuf);

            sha256 = Convert.ToHexString(SHA256.HashData(pairsBuf)).ToLowerInvariant();

            int pos = 0;
            while (pos + 12 <= pairsLen)
            {
                ulong pairLen = BinaryPrimitives.ReadUInt64LittleEndian(pairsBuf.AsSpan(pos, 8));
                pos += 8;
                if (pairLen < 4 || pairLen > (ulong)(pairsLen - pos))
                    break;
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(pairsBuf.AsSpan(pos, 4));
                switch (id)
                {
                    case ApkSigV2BlockId: hasV2 = true; break;
                    case ApkSigV3BlockId: hasV3 = true; break;
                    case ApkSigV31BlockId: hasV31 = true; break;
                }
                pos += (int)pairLen;
            }
        }
        catch
        {
            // Malformed signing block is treated as absent/unsigned.
        }
        finally
        {
            stream.Position = savedPos;
        }
    }
}
