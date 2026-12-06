using Xoeris.Raven.Pkg.Binary;

namespace Xoeris.Raven.Pkg.Resources;

/// <summary>
/// Parses AOSP resources.arsc (RES_TABLE_TYPE = 0x0002).
/// </summary>
public static class ArscParser
{
    private const uint NoEntry = 0xFFFFFFFFu;
    private const ushort EntryFlagComplex = 0x0001;
    private const ushort EntryFlagCompact = 0x0008;
    private const byte TypeFlagSparse = 0x01;
    private const byte TypeFlagOffset16 = 0x02;

    public static ArscTable Parse(ReadOnlySpan<byte> data)
    {
        var cursor = new BinaryCursor(data);
        var header = ResChunkHeader.Read(ref cursor);
        if (header.Type != ResChunkHeader.ResTableType)
            throw new InvalidDataException($"Expected RES_TABLE_TYPE (0x0002), got 0x{header.Type:X4}.");
        if (header.HeaderSize < 12)
            throw new InvalidDataException($"RES_TABLE_TYPE header too small: {header.HeaderSize}.");

        uint packageCount = cursor.ReadUInt32();
        _ = packageCount;

        int end = (int)Math.Min(header.ChunkSize, (uint)data.Length);
        int pos = header.HeaderSize;

        StringPool? globalStrings = null;
        var packages = new List<ArscPackage>();

        while (pos + 8 <= end)
        {
            var chunkCursor = new BinaryCursor(data, pos);
            var chunkHeader = ResChunkHeader.Read(ref chunkCursor);
            int chunkEnd = (int)Math.Min((long)pos + chunkHeader.ChunkSize, end);
            if (chunkEnd <= pos)
                break;

            var chunkSlice = data.Slice(pos, chunkEnd - pos);
            switch (chunkHeader.Type)
            {
                case ResChunkHeader.ResStringPoolType:
                    globalStrings ??= StringPool.Parse(chunkSlice);
                    break;
                case ResChunkHeader.ResTablePackageType:
                    packages.Add(ParsePackage(chunkSlice));
                    break;
            }

            pos = chunkEnd;
        }

        var table = new ArscTable
        {
            GlobalStrings = globalStrings ?? new StringPool(Array.Empty<string>(), false, false),
            Packages = packages,
        };
        table.BuildIndex();
        return table;
    }

    private static ArscPackage ParsePackage(ReadOnlySpan<byte> chunk)
    {
        var cursor = new BinaryCursor(chunk);
        var header = ResChunkHeader.Read(ref cursor);
        if (header.HeaderSize < 284)
            throw new InvalidDataException($"RES_TABLE_PACKAGE_TYPE header too small: {header.HeaderSize}.");

        uint pkgId = cursor.ReadUInt32();
        string pkgName = cursor.ReadFixedUtf16String(128);
        uint typeStringsOffset = cursor.ReadUInt32();
        _ = cursor.ReadUInt32(); // lastPublicType
        uint keyStringsOffset = cursor.ReadUInt32();
        _ = cursor.ReadUInt32(); // lastPublicKey

        StringPool typeStrings = typeStringsOffset > 0 && typeStringsOffset < chunk.Length
            ? ParseSubStringPool(chunk, (int)typeStringsOffset)
            : new StringPool(Array.Empty<string>(), false, false);

        StringPool keyStrings = keyStringsOffset > 0 && keyStringsOffset < chunk.Length
            ? ParseSubStringPool(chunk, (int)keyStringsOffset)
            : new StringPool(Array.Empty<string>(), false, false);

        var entries = new List<ArscEntry>();
        var typeIdsSeen = new Dictionary<string, HashSet<uint>>(StringComparer.Ordinal);

        int pos = header.HeaderSize;
        while (pos + 8 <= chunk.Length)
        {
            var subCursor = new BinaryCursor(chunk, pos);
            var subHeader = ResChunkHeader.Read(ref subCursor);
            int subEnd = (int)Math.Min((long)pos + subHeader.ChunkSize, chunk.Length);
            if (subEnd <= pos)
                break;

            if (subHeader.Type == ResChunkHeader.ResTableTypeType)
            {
                var typeSlice = chunk.Slice(pos, subEnd - pos);
                ParseTypeChunk(typeSlice, pkgId, typeStrings, keyStrings, entries, typeIdsSeen);
            }

            pos = subEnd;
        }

        var typeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var kv in typeIdsSeen)
            typeCounts[kv.Key] = kv.Value.Count;

        return new ArscPackage
        {
            Id = pkgId,
            Name = pkgName,
            TypeStrings = typeStrings,
            KeyStrings = keyStrings,
            Entries = entries,
            TypeEntryCounts = typeCounts,
        };
    }

    private static StringPool ParseSubStringPool(ReadOnlySpan<byte> parentChunk, int offset)
    {
        var c = new BinaryCursor(parentChunk, offset);
        var h = ResChunkHeader.Read(ref c);
        int len = (int)Math.Min((long)h.ChunkSize, parentChunk.Length - offset);
        return StringPool.Parse(parentChunk.Slice(offset, len));
    }

    private static void ParseTypeChunk(
        ReadOnlySpan<byte> chunk,
        uint pkgId,
        StringPool typeStrings,
        StringPool keyStrings,
        List<ArscEntry> output,
        Dictionary<string, HashSet<uint>> typeIdsSeen)
    {
        var cursor = new BinaryCursor(chunk);
        var header = ResChunkHeader.Read(ref cursor);
        if (header.HeaderSize < 28)
            return;

        byte typeId = cursor.ReadByte();
        byte flags = cursor.ReadByte();
        _ = cursor.ReadUInt16(); // reserved
        uint entryCount = cursor.ReadUInt32();
        uint entriesStart = cursor.ReadUInt32();

        var config = ParseConfig(ref cursor, header.HeaderSize - cursor.Offset);

        string typeName = typeId > 0
            ? (typeStrings.GetOrNull(typeId - 1) ?? $"type_{typeId:X2}")
            : $"type_{typeId:X2}";

        if (!typeIdsSeen.TryGetValue(typeName, out var seenSet))
        {
            seenSet = new HashSet<uint>();
            typeIdsSeen[typeName] = seenSet;
        }

        if (entryCount > 2_000_000)
            return;

        cursor.Offset = header.HeaderSize;
        bool isSparse = (flags & TypeFlagSparse) != 0;
        bool isOffset16 = (flags & TypeFlagOffset16) != 0;

        for (uint i = 0; i < entryCount; i++)
        {
            uint entryIndex;
            uint entryOffset;

            if (isSparse)
            {
                if (cursor.Remaining < 4) break;
                entryIndex = cursor.ReadUInt16();
                ushort offsetDiv4 = cursor.ReadUInt16();
                entryOffset = (uint)offsetDiv4 * 4u;
            }
            else if (isOffset16)
            {
                if (cursor.Remaining < 2) break;
                entryIndex = i;
                ushort offsetDiv4 = cursor.ReadUInt16();
                if (offsetDiv4 == 0xFFFF) continue;
                entryOffset = (uint)offsetDiv4 * 4u;
            }
            else
            {
                if (cursor.Remaining < 4) break;
                entryIndex = i;
                entryOffset = cursor.ReadUInt32();
                if (entryOffset == NoEntry) continue;
            }

            long absEntryPos = (long)entriesStart + entryOffset;
            if (absEntryPos < 0 || absEntryPos + 8 > chunk.Length)
                continue;

            var entryCursor = new BinaryCursor(chunk, (int)absEntryPos);
            uint resId = ((pkgId & 0xFFu) << 24) | ((uint)typeId << 16) | (entryIndex & 0xFFFFu);

            ushort entrySizeOrKey = entryCursor.ReadUInt16();
            ushort entryFlags = entryCursor.ReadUInt16();

            if ((entryFlags & EntryFlagCompact) != 0)
            {
                // Android 12+ compact ResTable_entry (8 bytes total: key u16, flags u16, data u32; type in high byte of flags)
                uint compactData = entryCursor.ReadUInt32();
                byte compactType = (byte)(entryFlags >> 8);
                string keyName = keyStrings.GetOrNull(entrySizeOrKey) ?? $"res_{entryIndex:X4}";
                seenSet.Add(resId);
                output.Add(new ArscEntry
                {
                    ResourceId = resId,
                    TypeName = typeName,
                    Name = keyName,
                    Config = config,
                    IsComplex = false,
                    Value = new ResValue((ResValueType)compactType, compactData),
                });
                continue;
            }

            uint keyIndex = entryCursor.ReadUInt32();
            string name = keyStrings.GetOrNull(keyIndex) ?? $"res_{entryIndex:X4}";
            seenSet.Add(resId);

            if ((entryFlags & EntryFlagComplex) != 0)
            {
                if (entryCursor.Remaining < 8)
                    continue;
                uint parent = entryCursor.ReadUInt32();
                uint count = entryCursor.ReadUInt32();
                // Skip any extra ResTable_map_entry header bytes beyond 16
                if (entrySizeOrKey > 16 && entryCursor.Remaining >= entrySizeOrKey - 16)
                    entryCursor.Skip(entrySizeOrKey - 16);

                var bag = new List<ArscMapItem>((int)Math.Min(count, 4096));
                for (uint m = 0; m < count && entryCursor.Remaining >= 12; m++)
                {
                    uint mapName = entryCursor.ReadUInt32();
                    var mapVal = ResValue.Read(ref entryCursor);
                    bag.Add(new ArscMapItem(mapName, mapVal));
                }

                output.Add(new ArscEntry
                {
                    ResourceId = resId,
                    TypeName = typeName,
                    Name = name,
                    Config = config,
                    IsComplex = true,
                    ParentResourceId = parent,
                    BagItems = bag,
                });
            }
            else
            {
                if (entrySizeOrKey > 8 && entryCursor.Remaining >= entrySizeOrKey - 8)
                    entryCursor.Skip(entrySizeOrKey - 8);
                if (entryCursor.Remaining < 8)
                    continue;
                var val = ResValue.Read(ref entryCursor);
                output.Add(new ArscEntry
                {
                    ResourceId = resId,
                    TypeName = typeName,
                    Name = name,
                    Config = config,
                    IsComplex = false,
                    Value = val,
                });
            }
        }
    }

    private static ArscConfig ParseConfig(ref BinaryCursor cursor, int maxBytes)
    {
        if (maxBytes < 4 || cursor.Remaining < 4)
            return new ArscConfig();

        int start = cursor.Offset;
        uint configSize = cursor.ReadUInt32();
        int available = (int)Math.Min(configSize, (uint)Math.Min(maxBytes, cursor.Remaining + 4));

        ushort mcc = 0, mnc = 0, density = 0, sdkVersion = 0;
        string? lang = null, country = null;
        byte orientation = 0, uiMode = 0;

        if (available >= 8)
        {
            mcc = cursor.ReadUInt16();
            mnc = cursor.ReadUInt16();
        }
        if (available >= 12)
        {
            byte l0 = cursor.ReadByte();
            byte l1 = cursor.ReadByte();
            byte c0 = cursor.ReadByte();
            byte c1 = cursor.ReadByte();
            lang = DecodeLocalePair(l0, l1, 'a');
            country = DecodeLocalePair(c0, c1, '0');
        }
        if (available >= 16)
        {
            orientation = cursor.ReadByte();
            _ = cursor.ReadByte(); // touchscreen
            density = cursor.ReadUInt16();
        }
        if (available >= 28)
        {
            cursor.Skip(8); // input (4) + screenSize (4)
            sdkVersion = cursor.ReadUInt16();
            _ = cursor.ReadUInt16(); // minorVersion
        }
        if (available >= 32)
        {
            _ = cursor.ReadByte(); // screenLayout
            uiMode = cursor.ReadByte();
        }

        cursor.Offset = start + available;

        return new ArscConfig
        {
            Mcc = mcc,
            Mnc = mnc,
            Language = lang,
            Country = country,
            Orientation = orientation,
            Density = density,
            SdkVersion = sdkVersion,
            UiMode = uiMode,
        };
    }

    private static string? DecodeLocalePair(byte b0, byte b1, char baseChar)
    {
        if (b0 == 0 && b1 == 0)
            return null;
        if ((b0 & 0x80) != 0)
        {
            // Packed 3-letter ISO 639-2 / UN M.49 code
            int first = b1 & 0x1F;
            int second = ((b1 & 0xE0) >> 5) | ((b0 & 0x03) << 3);
            int third = (b0 & 0x7C) >> 2;
            return new string([(char)(baseChar + first), (char)(baseChar + second), (char)(baseChar + third)]);
        }
        if (b0 >= 0x20 && b1 >= 0x20)
            return new string([(char)b0, (char)b1]);
        return null;
    }
}
