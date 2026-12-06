using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xoeris.Raven.Pkg.Binary;
using Xoeris.Raven.Pkg.Dex;
using Xoeris.Raven.Pkg.Resources;

namespace Xoeris.Raven.Pkg.Tests;

/// <summary>
/// Constructs spec-compliant binary AXML, resources.arsc, DEX, APK v2 signing blocks, and full .apk archives for testing.
/// </summary>
internal static class SyntheticApkBuilder
{
    public static byte[] BuildStringPool(IReadOnlyList<string> strings, bool utf8)
    {
        var strData = new MemoryStream();
        var offsets = new uint[strings.Count];
        for (int i = 0; i < strings.Count; i++)
        {
            offsets[i] = (uint)strData.Position;
            string s = strings[i];
            if (utf8)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(s);
                WriteUtf8Len(strData, s.Length);
                WriteUtf8Len(strData, bytes.Length);
                strData.Write(bytes);
                strData.WriteByte(0);
            }
            else
            {
                byte[] bytes = Encoding.Unicode.GetBytes(s);
                WriteUtf16Len(strData, s.Length);
                strData.Write(bytes);
                strData.WriteByte(0);
                strData.WriteByte(0);
            }
        }

        // Pad string data to 4-byte boundary
        while ((strData.Position & 3) != 0)
            strData.WriteByte(0);

        uint headerSize = 28;
        uint stringsStart = headerSize + (uint)(strings.Count * 4);
        uint chunkSize = stringsStart + (uint)strData.Length;

        using var ms = new MemoryStream((int)chunkSize);
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write(ResChunkHeader.ResStringPoolType);
        bw.Write((ushort)headerSize);
        bw.Write(chunkSize);
        bw.Write((uint)strings.Count);
        bw.Write(0u); // styleCount
        bw.Write(utf8 ? StringPool.FlagUtf8 : 0u);
        bw.Write(stringsStart);
        bw.Write(0u); // stylesStart
        foreach (uint off in offsets)
            bw.Write(off);
        bw.Write(strData.ToArray());
        return ms.ToArray();
    }

    private static void WriteUtf8Len(Stream s, int len)
    {
        if (len >= 0x80)
        {
            s.WriteByte((byte)(0x80 | ((len >> 8) & 0x7F)));
            s.WriteByte((byte)(len & 0xFF));
        }
        else
        {
            s.WriteByte((byte)len);
        }
    }

    private static void WriteUtf16Len(Stream s, int len)
    {
        if (len >= 0x8000)
        {
            ushort hi = (ushort)(0x8000 | ((len >> 16) & 0x7FFF));
            ushort lo = (ushort)(len & 0xFFFF);
            s.WriteByte((byte)(hi & 0xFF));
            s.WriteByte((byte)(hi >> 8));
            s.WriteByte((byte)(lo & 0xFF));
            s.WriteByte((byte)(lo >> 8));
        }
        else
        {
            s.WriteByte((byte)(len & 0xFF));
            s.WriteByte((byte)(len >> 8));
        }
    }

    public static byte[] BuildArsc(string packageName, string appLabel, uint primaryColor = 0xFF6200EEu)
    {
        // Global string pool: [0] = appLabel
        byte[] globalPool = BuildStringPool([appLabel], utf8: true);

        // Type strings: [0]="string" (typeId=1), [1]="color" (typeId=2), [2]="dimen" (typeId=3), [3]="style" (typeId=4)
        byte[] typePool = BuildStringPool(["string", "color", "dimen", "style"], utf8: true);
        // Key strings: [0]="app_name", [1]="primary", [2]="padding_md", [3]="AppTheme"
        byte[] keyPool = BuildStringPool(["app_name", "primary", "padding_md", "AppTheme"], utf8: true);

        // Type 1 (string): 0x7F010000 -> string/app_name = global[0]
        byte[] type1 = BuildSimpleTypeChunk(typeId: 1, keyIdx: 0, new ResValue(ResValueType.String, 0));
        // Type 2 (color): 0x7F020000 -> color/primary = #FF6200EE
        byte[] type2 = BuildSimpleTypeChunk(typeId: 2, keyIdx: 1, new ResValue(ResValueType.IntColorArgb8, primaryColor));
        // Type 3 (dimen): 0x7F030000 -> dimen/padding_md = 16dp (mantissa=16 << 8, radix=0, unit=1 dp)
        uint dimen16dp = (16u << 8) | 1u;
        byte[] type3 = BuildSimpleTypeChunk(typeId: 3, keyIdx: 2, new ResValue(ResValueType.Dimension, dimen16dp));
        // Type 4 (style): 0x7F040000 -> style/AppTheme (complex bag with 1 item)
        byte[] type4 = BuildComplexTypeChunk(typeId: 4, keyIdx: 3, parentResId: 0x01030224u, mapName: 0x01010433u, new ResValue(ResValueType.Reference, 0x7F020000u));

        // Package chunk header is 288 bytes (standard AOSP ResTable_package)
        ushort pkgHeaderSize = 288;
        uint typeStringsOff = pkgHeaderSize;
        uint keyStringsOff = typeStringsOff + (uint)typePool.Length;
        uint pkgChunkSize = keyStringsOff + (uint)keyPool.Length + (uint)type1.Length + (uint)type2.Length + (uint)type3.Length + (uint)type4.Length;

        using var pkgMs = new MemoryStream((int)pkgChunkSize);
        using (var bw = new BinaryWriter(pkgMs, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write(ResChunkHeader.ResTablePackageType);
            bw.Write(pkgHeaderSize);
            bw.Write(pkgChunkSize);
            bw.Write(0x7Fu); // package id
            byte[] nameBuf = new byte[256];
            Encoding.Unicode.GetBytes(packageName, 0, Math.Min(packageName.Length, 127), nameBuf, 0);
            bw.Write(nameBuf);
            bw.Write(typeStringsOff);
            bw.Write(4u); // lastPublicType
            bw.Write(keyStringsOff);
            bw.Write(4u); // lastPublicKey
            bw.Write(0u); // typeIdOffset (brings header to 288)
            bw.Write(typePool);
            bw.Write(keyPool);
            bw.Write(type1);
            bw.Write(type2);
            bw.Write(type3);
            bw.Write(type4);
        }

        byte[] pkgBytes = pkgMs.ToArray();
        uint tableHeaderSize = 12;
        uint tableChunkSize = tableHeaderSize + (uint)globalPool.Length + (uint)pkgBytes.Length;

        using var ms = new MemoryStream((int)tableChunkSize);
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write(ResChunkHeader.ResTableType);
            bw.Write((ushort)tableHeaderSize);
            bw.Write(tableChunkSize);
            bw.Write(1u); // packageCount
            bw.Write(globalPool);
            bw.Write(pkgBytes);
        }
        return ms.ToArray();
    }

    private static byte[] BuildSimpleTypeChunk(byte typeId, uint keyIdx, ResValue value)
    {
        // Header: 8 (chunk) + 12 (typeId, flags, res, entryCount, entriesStart) + 32 (config) = 52
        ushort headerSize = 52;
        uint entriesStart = (uint)headerSize + 4; // 1 entry offset (uint32)
        uint entryBytesLen = 16; // ResTable_entry (8) + Res_value (8)
        uint chunkSize = entriesStart + entryBytesLen;

        using var ms = new MemoryStream((int)chunkSize);
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write(ResChunkHeader.ResTableTypeType);
        bw.Write(headerSize);
        bw.Write(chunkSize);
        bw.Write(typeId);
        bw.Write((byte)0); // flags
        bw.Write((ushort)0); // reserved
        bw.Write(1u); // entryCount
        bw.Write(entriesStart);
        // 32-byte default ResTable_config
        bw.Write(32u);
        bw.Write(new byte[28]);
        // Entry offset 0
        bw.Write(0u);
        // ResTable_entry
        bw.Write((ushort)8); // size
        bw.Write((ushort)0); // flags (simple)
        bw.Write(keyIdx);
        // Res_value
        bw.Write((ushort)8);
        bw.Write((byte)0);
        bw.Write((byte)value.DataType);
        bw.Write(value.Data);
        return ms.ToArray();
    }

    private static byte[] BuildComplexTypeChunk(byte typeId, uint keyIdx, uint parentResId, uint mapName, ResValue mapValue)
    {
        ushort headerSize = 52;
        uint entriesStart = (uint)headerSize + 4;
        uint entryBytesLen = 16 + 12; // ResTable_map_entry (16) + 1 ResTable_map (12)
        uint chunkSize = entriesStart + entryBytesLen;

        using var ms = new MemoryStream((int)chunkSize);
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write(ResChunkHeader.ResTableTypeType);
        bw.Write(headerSize);
        bw.Write(chunkSize);
        bw.Write(typeId);
        bw.Write((byte)0);
        bw.Write((ushort)0);
        bw.Write(1u);
        bw.Write(entriesStart);
        bw.Write(32u);
        bw.Write(new byte[28]);
        bw.Write(0u);
        // ResTable_map_entry
        bw.Write((ushort)16);
        bw.Write((ushort)1); // FLAG_COMPLEX
        bw.Write(keyIdx);
        bw.Write(parentResId);
        bw.Write(1u); // count
        // ResTable_map
        bw.Write(mapName);
        bw.Write((ushort)8);
        bw.Write((byte)0);
        bw.Write((byte)mapValue.DataType);
        bw.Write(mapValue.Data);
        return ms.ToArray();
    }

    public static byte[] BuildManifestAxml(
        string packageName,
        int versionCode = 1,
        string versionName = "1.0.0",
        int minSdk = 21,
        int targetSdk = 34,
        uint labelResId = 0x7F010000u,
        string[]? permissions = null,
        string? requiredFeature = null,
        bool utf8Strings = false)
    {
        var strings = new List<string>();
        int Idx(string s)
        {
            int existing = strings.IndexOf(s);
            if (existing >= 0) return existing;
            strings.Add(s);
            return strings.Count - 1;
        }

        const string androidNs = "http://schemas.android.com/apk/res/android";
        // Pre-register strings
        int sAndroid = Idx("android");
        int sAndroidNs = Idx(androidNs);
        int sManifest = Idx("manifest");
        int sPackage = Idx("package");
        int sPkgVal = Idx(packageName);
        int sVersionCode = Idx("versionCode");
        int sVersionName = Idx("versionName");
        int sVerNameVal = Idx(versionName);
        int sUsesSdk = Idx("uses-sdk");
        int sMinSdk = Idx("minSdkVersion");
        int sTargetSdk = Idx("targetSdkVersion");
        int sUsesPerm = Idx("uses-permission");
        int sUsesFeat = Idx("uses-feature");
        int sRequired = Idx("required");
        int sName = Idx("name");
        int sApplication = Idx("application");
        int sLabel = Idx("label");
        int sActivity = Idx("activity");
        int sMainActivity = Idx(".MainActivity");
        int sExported = Idx("exported");
        int sIntentFilter = Idx("intent-filter");
        int sAction = Idx("action");
        int sActionMain = Idx("android.intent.action.MAIN");
        int sCategory = Idx("category");
        int sCatLauncher = Idx("android.intent.category.LAUNCHER");

        var permIdxs = (permissions ?? ["android.permission.INTERNET"]).Select(Idx).ToList();
        int? featIdx = requiredFeature != null ? Idx(requiredFeature) : null;

        using var body = new MemoryStream();
        WriteNamespace(body, ResChunkHeader.ResXmlStartNamespaceType, (uint)sAndroid, (uint)sAndroidNs);

        WriteStartElement(body, null, (uint)sManifest, [
            (null, (uint)sPackage, (uint)sPkgVal, new ResValue(ResValueType.String, (uint)sPkgVal)),
            ((uint)sAndroidNs, (uint)sVersionCode, null, new ResValue(ResValueType.IntDec, (uint)versionCode)),
            ((uint)sAndroidNs, (uint)sVersionName, (uint)sVerNameVal, new ResValue(ResValueType.String, (uint)sVerNameVal)),
        ]);

        WriteStartElement(body, null, (uint)sUsesSdk, [
            ((uint)sAndroidNs, (uint)sMinSdk, null, new ResValue(ResValueType.IntDec, (uint)minSdk)),
            ((uint)sAndroidNs, (uint)sTargetSdk, null, new ResValue(ResValueType.IntDec, (uint)targetSdk)),
        ]);
        WriteEndElement(body, null, (uint)sUsesSdk);

        foreach (int pIdx in permIdxs)
        {
            WriteStartElement(body, null, (uint)sUsesPerm, [
                ((uint)sAndroidNs, (uint)sName, (uint)pIdx, new ResValue(ResValueType.String, (uint)pIdx)),
            ]);
            WriteEndElement(body, null, (uint)sUsesPerm);
        }

        if (featIdx.HasValue)
        {
            WriteStartElement(body, null, (uint)sUsesFeat, [
                ((uint)sAndroidNs, (uint)sName, (uint)featIdx.Value, new ResValue(ResValueType.String, (uint)featIdx.Value)),
                ((uint)sAndroidNs, (uint)sRequired, null, new ResValue(ResValueType.IntBoolean, 1u)),
            ]);
            WriteEndElement(body, null, (uint)sUsesFeat);
        }

        WriteStartElement(body, null, (uint)sApplication, [
            ((uint)sAndroidNs, (uint)sLabel, null, new ResValue(ResValueType.Reference, labelResId)),
        ]);

        WriteStartElement(body, null, (uint)sActivity, [
            ((uint)sAndroidNs, (uint)sName, (uint)sMainActivity, new ResValue(ResValueType.String, (uint)sMainActivity)),
            ((uint)sAndroidNs, (uint)sExported, null, new ResValue(ResValueType.IntBoolean, 1u)),
        ]);

        WriteStartElement(body, null, (uint)sIntentFilter, []);
        WriteStartElement(body, null, (uint)sAction, [
            ((uint)sAndroidNs, (uint)sName, (uint)sActionMain, new ResValue(ResValueType.String, (uint)sActionMain)),
        ]);
        WriteEndElement(body, null, (uint)sAction);
        WriteStartElement(body, null, (uint)sCategory, [
            ((uint)sAndroidNs, (uint)sName, (uint)sCatLauncher, new ResValue(ResValueType.String, (uint)sCatLauncher)),
        ]);
        WriteEndElement(body, null, (uint)sCategory);
        WriteEndElement(body, null, (uint)sIntentFilter);

        WriteEndElement(body, null, (uint)sActivity);
        WriteEndElement(body, null, (uint)sApplication);
        WriteEndElement(body, null, (uint)sManifest);
        WriteNamespace(body, ResChunkHeader.ResXmlEndNamespaceType, (uint)sAndroid, (uint)sAndroidNs);

        byte[] poolBytes = BuildStringPool(strings, utf8: utf8Strings);
        byte[] bodyBytes = body.ToArray();
        uint totalSize = 8u + (uint)poolBytes.Length + (uint)bodyBytes.Length;

        using var ms = new MemoryStream((int)totalSize);
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write(ResChunkHeader.ResXmlType);
        bw.Write((ushort)8);
        bw.Write(totalSize);
        bw.Write(poolBytes);
        bw.Write(bodyBytes);
        return ms.ToArray();
    }

    private static void WriteNamespace(Stream s, ushort type, uint prefixIdx, uint uriIdx)
    {
        using var bw = new BinaryWriter(s, Encoding.UTF8, leaveOpen: true);
        bw.Write(type);
        bw.Write((ushort)16);
        bw.Write(24u);
        bw.Write(1u); // lineNumber
        bw.Write(0xFFFFFFFFu); // comment
        bw.Write(prefixIdx);
        bw.Write(uriIdx);
    }

    private static void WriteStartElement(
        Stream s,
        uint? nsIdx,
        uint nameIdx,
        IReadOnlyList<(uint? Ns, uint Name, uint? Raw, ResValue Val)> attrs)
    {
        uint chunkSize = 16u + 20u + (uint)(attrs.Count * 20);
        using var bw = new BinaryWriter(s, Encoding.UTF8, leaveOpen: true);
        bw.Write(ResChunkHeader.ResXmlStartElementType);
        bw.Write((ushort)16);
        bw.Write(chunkSize);
        bw.Write(1u); // line
        bw.Write(0xFFFFFFFFu); // comment
        bw.Write(nsIdx ?? 0xFFFFFFFFu);
        bw.Write(nameIdx);
        bw.Write((ushort)20); // attrStart
        bw.Write((ushort)20); // attrSize
        bw.Write((ushort)attrs.Count);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        foreach (var a in attrs)
        {
            bw.Write(a.Ns ?? 0xFFFFFFFFu);
            bw.Write(a.Name);
            bw.Write(a.Raw ?? 0xFFFFFFFFu);
            bw.Write((ushort)8);
            bw.Write((byte)0);
            bw.Write((byte)a.Val.DataType);
            bw.Write(a.Val.Data);
        }
    }

    private static void WriteEndElement(Stream s, uint? nsIdx, uint nameIdx)
    {
        using var bw = new BinaryWriter(s, Encoding.UTF8, leaveOpen: true);
        bw.Write(ResChunkHeader.ResXmlEndElementType);
        bw.Write((ushort)16);
        bw.Write(24u);
        bw.Write(1u);
        bw.Write(0xFFFFFFFFu);
        bw.Write(nsIdx ?? 0xFFFFFFFFu);
        bw.Write(nameIdx);
    }

    /// <summary>
    /// Builds a valid minimal DEX v035 file with real Adler32 and SHA-1 hashes.
    /// </summary>
    public static byte[] BuildDex(
        string definedClassDescriptor,
        string superClassDescriptor,
        IReadOnlyList<(string ClassDescriptor, string MethodName)> referencedMethods)
    {
        var strings = new List<string>();
        uint AddStr(string s)
        {
            int idx = strings.IndexOf(s);
            if (idx >= 0) return (uint)idx;
            strings.Add(s);
            return (uint)(strings.Count - 1);
        }

        var types = new List<uint>();
        uint AddType(string desc)
        {
            uint strIdx = AddStr(desc);
            int idx = types.IndexOf(strIdx);
            if (idx >= 0) return (uint)idx;
            types.Add(strIdx);
            return (uint)(types.Count - 1);
        }

        uint voidTypeIdx = AddType("V");
        uint shortyVIdx = AddStr("V");
        uint defClassTypeIdx = AddType(definedClassDescriptor);
        uint superTypeIdx = AddType(superClassDescriptor);
        uint srcFileIdx = AddStr("MainActivity.java");

        var methodIds = new List<(ushort ClassIdx, ushort ProtoIdx, uint NameIdx)>();
        foreach (var (clsDesc, mName) in referencedMethods)
        {
            ushort clsIdx = (ushort)AddType(clsDesc);
            uint nameIdx = AddStr(mName);
            methodIds.Add((clsIdx, 0, nameIdx));
        }

        // Layout:
        // 0x00..0x70: header (112 bytes)
        // string_ids (4 * N)
        // type_ids (4 * T)
        // proto_ids (12 * 1)
        // method_ids (8 * M)
        // class_defs (32 * 1)
        // string_data items
        uint stringIdsOff = 112;
        uint typeIdsOff = stringIdsOff + (uint)(strings.Count * 4);
        uint protoIdsOff = typeIdsOff + (uint)(types.Count * 4);
        uint methodIdsOff = protoIdsOff + 12;
        uint classDefsOff = methodIdsOff + (uint)(methodIds.Count * 8);
        uint dataOff = classDefsOff + 32;

        using var strDataMs = new MemoryStream();
        var strOffsets = new uint[strings.Count];
        for (int i = 0; i < strings.Count; i++)
        {
            strOffsets[i] = dataOff + (uint)strDataMs.Position;
            byte[] utf8 = Encoding.UTF8.GetBytes(strings[i]);
            WriteUleb128(strDataMs, (uint)strings[i].Length);
            strDataMs.Write(utf8);
            strDataMs.WriteByte(0);
        }
        while ((strDataMs.Position & 3) != 0)
            strDataMs.WriteByte(0);

        byte[] strData = strDataMs.ToArray();
        uint fileSize = dataOff + (uint)strData.Length;
        byte[] dex = new byte[fileSize];

        using (var ms = new MemoryStream(dex))
        using (var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write(Encoding.ASCII.GetBytes("dex\n035\0"));
            bw.Write(0u); // checksum placeholder
            bw.Write(new byte[20]); // sha1 placeholder
            bw.Write(fileSize);
            bw.Write(0x70u); // header_size
            bw.Write(0x12345678u); // endian_tag
            bw.Write(0u); // link_size
            bw.Write(0u); // link_off
            bw.Write(0u); // map_off
            bw.Write((uint)strings.Count);
            bw.Write(stringIdsOff);
            bw.Write((uint)types.Count);
            bw.Write(typeIdsOff);
            bw.Write(1u); // proto_ids_size
            bw.Write(protoIdsOff);
            bw.Write(0u); // field_ids_size
            bw.Write(0u); // field_ids_off
            bw.Write((uint)methodIds.Count);
            bw.Write(methodIdsOff);
            bw.Write(1u); // class_defs_size
            bw.Write(classDefsOff);
            bw.Write((uint)strData.Length);
            bw.Write(dataOff);

            foreach (uint off in strOffsets) bw.Write(off);
            foreach (uint descIdx in types) bw.Write(descIdx);
            // 1 proto: ()V
            bw.Write(shortyVIdx);
            bw.Write(voidTypeIdx);
            bw.Write(0u);
            foreach (var (cIdx, pIdx, nIdx) in methodIds)
            {
                bw.Write(cIdx);
                bw.Write(pIdx);
                bw.Write(nIdx);
            }
            // 1 class_def
            bw.Write(defClassTypeIdx);
            bw.Write(0x0001u); // ACC_PUBLIC
            bw.Write(superTypeIdx);
            bw.Write(0u); // interfaces_off
            bw.Write(srcFileIdx);
            bw.Write(0u); // annotations_off
            bw.Write(0u); // class_data_off
            bw.Write(0u); // static_values_off

            bw.Write(strData);
        }

        // Compute real SHA-1 (bytes 32..end) and Adler32 (bytes 12..end)
        byte[] sha1 = SHA1.HashData(dex.AsSpan(32));
        sha1.CopyTo(dex, 12);
        uint adler = DexParser.ComputeAdler32(dex.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(dex.AsSpan(8, 4), adler);
        return dex;
    }

    private static void WriteUleb128(Stream s, uint value)
    {
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0) b |= 0x80;
            s.WriteByte(b);
        } while (value != 0);
    }

    public static byte[] BuildApk(
        byte[] manifestAxml,
        byte[]? resourcesArsc,
        byte[]? classesDex,
        IReadOnlyDictionary<string, byte[]>? extraEntries = null,
        bool injectV2SigningBlock = true)
    {
        using var zipMs = new MemoryStream();
        using (var archive = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(archive, "AndroidManifest.xml", manifestAxml);
            if (resourcesArsc != null) AddEntry(archive, "resources.arsc", resourcesArsc);
            if (classesDex != null) AddEntry(archive, "classes.dex", classesDex);
            if (extraEntries != null)
            {
                foreach (var kv in extraEntries)
                    AddEntry(archive, kv.Key, kv.Value);
            }
        }

        byte[] rawZip = zipMs.ToArray();
        return injectV2SigningBlock ? InjectApkV2SigningBlock(rawZip) : rawZip;
    }

    private static void AddEntry(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        using var s = entry.Open();
        s.Write(content);
    }

    /// <summary>
    /// Inserts a valid APK Signing Block (v2 ID 0x7109871a) immediately before the ZIP Central Directory and updates EOCD.cdOffset.
    /// </summary>
    private static byte[] InjectApkV2SigningBlock(byte[] zipBytes)
    {
        int eocdPos = -1;
        for (int i = zipBytes.Length - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(zipBytes.AsSpan(i, 4)) == 0x06054b50u)
            {
                eocdPos = i;
                break;
            }
        }
        if (eocdPos < 0)
            throw new InvalidOperationException("EOCD not found in synthetic ZIP.");

        int cdOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(zipBytes.AsSpan(eocdPos + 16, 4));

        // Pair: [u64 len=12][u32 id=0x7109871a][8 bytes dummy signer payload] = 20 bytes
        byte[] dummyPayload = [1, 2, 3, 4, 5, 6, 7, 8];
        ulong pairLen = 4UL + (ulong)dummyPayload.Length;
        ulong blockSize = (8UL + pairLen) + 8UL + 16UL; // pairs + trailing size + magic

        using var blockMs = new MemoryStream();
        using (var bw = new BinaryWriter(blockMs, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write(blockSize);
            bw.Write(pairLen);
            bw.Write(0x7109871au); // APK Sig Scheme v2
            bw.Write(dummyPayload);
            bw.Write(blockSize);
            bw.Write(Encoding.ASCII.GetBytes("APK Sig Block 42"));
        }

        byte[] sigBlock = blockMs.ToArray();
        byte[] result = new byte[zipBytes.Length + sigBlock.Length];
        Buffer.BlockCopy(zipBytes, 0, result, 0, cdOffset);
        Buffer.BlockCopy(sigBlock, 0, result, cdOffset, sigBlock.Length);
        Buffer.BlockCopy(zipBytes, cdOffset, result, cdOffset + sigBlock.Length, zipBytes.Length - cdOffset);

        int newEocdPos = eocdPos + sigBlock.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(newEocdPos + 16, 4), (uint)(cdOffset + sigBlock.Length));
        return result;
    }
}
