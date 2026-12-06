using System.Security.Cryptography;
using System.Text;
using Xoeris.Raven.Pkg.Binary;

namespace Xoeris.Raven.Pkg.Dex;

/// <summary>
/// Parses Dalvik Executable (DEX) headers, string/type/proto/field/method tables, and class definitions.
/// </summary>
public static class DexParser
{
    private const uint EndianConstant = 0x12345678u;
    private const uint NoIndex = 0xFFFFFFFFu;

    public static DexFile Parse(ReadOnlySpan<byte> data, string entryName = "classes.dex", bool verifyHashes = true)
    {
        if (data.Length < 112)
            throw new InvalidDataException($"DEX '{entryName}' too small ({data.Length} bytes, minimum 112).");

        var cursor = new BinaryCursor(data);
        var magic = cursor.ReadBytes(8);
        if (magic[0] != (byte)'d' || magic[1] != (byte)'e' || magic[2] != (byte)'x' || magic[3] != (byte)'\n' || magic[7] != 0)
            throw new InvalidDataException($"Invalid DEX magic in '{entryName}'.");

        string version = Encoding.ASCII.GetString(magic.Slice(4, 3));
        uint checksum = cursor.ReadUInt32();
        var signature = cursor.ReadBytes(20);
        uint fileSize = cursor.ReadUInt32();
        uint headerSize = cursor.ReadUInt32();
        uint endianTag = cursor.ReadUInt32();

        if (endianTag != EndianConstant)
            throw new InvalidDataException($"Unsupported DEX endian tag 0x{endianTag:X8} in '{entryName}'.");
        if (headerSize < 0x70)
            throw new InvalidDataException($"Invalid DEX header size {headerSize} in '{entryName}'.");

        _ = cursor.ReadUInt32(); // link_size
        _ = cursor.ReadUInt32(); // link_off
        _ = cursor.ReadUInt32(); // map_off
        uint stringIdsSize = cursor.ReadUInt32();
        uint stringIdsOff = cursor.ReadUInt32();
        uint typeIdsSize = cursor.ReadUInt32();
        uint typeIdsOff = cursor.ReadUInt32();
        uint protoIdsSize = cursor.ReadUInt32();
        uint protoIdsOff = cursor.ReadUInt32();
        uint fieldIdsSize = cursor.ReadUInt32();
        uint fieldIdsOff = cursor.ReadUInt32();
        uint methodIdsSize = cursor.ReadUInt32();
        uint methodIdsOff = cursor.ReadUInt32();
        uint classDefsSize = cursor.ReadUInt32();
        uint classDefsOff = cursor.ReadUInt32();

        bool checksumValid = true;
        bool sha1Valid = true;
        if (verifyHashes && data.Length >= 32)
        {
            uint computedAdler = ComputeAdler32(data.Slice(12));
            checksumValid = computedAdler == checksum;
            Span<byte> computedSha1 = stackalloc byte[20];
            SHA1.HashData(data.Slice(32), computedSha1);
            sha1Valid = computedSha1.SequenceEqual(signature);
        }

        string[] strings = ReadStrings(data, stringIdsSize, stringIdsOff);
        string[] types = ReadTypes(data, typeIdsSize, typeIdsOff, strings);
        (string Shorty, string ReturnType)[] protos = ReadProtos(data, protoIdsSize, protoIdsOff, strings, types);
        var fields = ReadFields(data, fieldIdsSize, fieldIdsOff, strings, types);
        var methods = ReadMethods(data, methodIdsSize, methodIdsOff, strings, types, protos);
        var classDefs = ReadClassDefs(data, classDefsSize, classDefsOff, strings, types);

        return new DexFile
        {
            EntryName = entryName,
            Version = version,
            FileSize = fileSize,
            Checksum = checksum,
            ChecksumValid = checksumValid,
            Sha1Hex = Convert.ToHexString(signature).ToLowerInvariant(),
            Sha1Valid = sha1Valid,
            StringCount = (int)stringIdsSize,
            TypeCount = (int)typeIdsSize,
            ProtoCount = (int)protoIdsSize,
            FieldCount = (int)fieldIdsSize,
            MethodCount = (int)methodIdsSize,
            ClassDefCount = (int)classDefsSize,
            DefinedClasses = classDefs,
            MethodRefs = methods,
            FieldRefs = fields,
        };
    }

    private static string[] ReadStrings(ReadOnlySpan<byte> data, uint count, uint offset)
    {
        if (count == 0 || offset == 0 || offset >= data.Length)
            return Array.Empty<string>();
        int n = (int)Math.Min(count, (uint)((data.Length - (int)offset) / 4));
        var result = new string[n];
        var idCursor = new BinaryCursor(data, (int)offset);

        for (int i = 0; i < n; i++)
        {
            uint strDataOff = idCursor.ReadUInt32();
            if (strDataOff >= (uint)data.Length)
            {
                result[i] = string.Empty;
                continue;
            }
            var strCursor = new BinaryCursor(data, (int)strDataOff);
            _ = strCursor.ReadUleb128(); // utf16_size
            result[i] = strCursor.ReadMutf8String();
        }
        return result;
    }

    private static string[] ReadTypes(ReadOnlySpan<byte> data, uint count, uint offset, string[] strings)
    {
        if (count == 0 || offset == 0 || offset >= data.Length)
            return Array.Empty<string>();
        int n = (int)Math.Min(count, (uint)((data.Length - (int)offset) / 4));
        var result = new string[n];
        var cursor = new BinaryCursor(data, (int)offset);

        for (int i = 0; i < n; i++)
        {
            uint descIdx = cursor.ReadUInt32();
            string raw = descIdx < (uint)strings.Length ? strings[descIdx] : string.Empty;
            result[i] = FormatDescriptor(raw);
        }
        return result;
    }

    private static (string Shorty, string ReturnType)[] ReadProtos(
        ReadOnlySpan<byte> data, uint count, uint offset, string[] strings, string[] types)
    {
        if (count == 0 || offset == 0 || offset >= data.Length)
            return Array.Empty<(string, string)>();
        int n = (int)Math.Min(count, (uint)((data.Length - (int)offset) / 12));
        var result = new (string, string)[n];
        var cursor = new BinaryCursor(data, (int)offset);

        for (int i = 0; i < n; i++)
        {
            uint shortyIdx = cursor.ReadUInt32();
            uint returnIdx = cursor.ReadUInt32();
            _ = cursor.ReadUInt32(); // parameters_off
            string shorty = shortyIdx < (uint)strings.Length ? strings[shortyIdx] : string.Empty;
            string ret = returnIdx < (uint)types.Length ? types[returnIdx] : string.Empty;
            result[i] = (shorty, ret);
        }
        return result;
    }

    private static List<DexFieldRef> ReadFields(
        ReadOnlySpan<byte> data, uint count, uint offset, string[] strings, string[] types)
    {
        if (count == 0 || offset == 0 || offset >= data.Length)
            return [];
        int n = (int)Math.Min(count, (uint)((data.Length - (int)offset) / 8));
        var result = new List<DexFieldRef>(n);
        var cursor = new BinaryCursor(data, (int)offset);

        for (int i = 0; i < n; i++)
        {
            ushort classIdx = cursor.ReadUInt16();
            ushort typeIdx = cursor.ReadUInt16();
            uint nameIdx = cursor.ReadUInt32();
            string cls = classIdx < types.Length ? types[classIdx] : string.Empty;
            string typ = typeIdx < types.Length ? types[typeIdx] : string.Empty;
            string name = nameIdx < (uint)strings.Length ? strings[nameIdx] : string.Empty;
            result.Add(new DexFieldRef(cls, name, typ));
        }
        return result;
    }

    private static List<DexMethodRef> ReadMethods(
        ReadOnlySpan<byte> data,
        uint count,
        uint offset,
        string[] strings,
        string[] types,
        (string Shorty, string ReturnType)[] protos)
    {
        if (count == 0 || offset == 0 || offset >= data.Length)
            return [];
        int n = (int)Math.Min(count, (uint)((data.Length - (int)offset) / 8));
        var result = new List<DexMethodRef>(n);
        var cursor = new BinaryCursor(data, (int)offset);

        for (int i = 0; i < n; i++)
        {
            ushort classIdx = cursor.ReadUInt16();
            ushort protoIdx = cursor.ReadUInt16();
            uint nameIdx = cursor.ReadUInt32();
            string cls = classIdx < types.Length ? types[classIdx] : string.Empty;
            var (shorty, ret) = protoIdx < protos.Length ? protos[protoIdx] : (string.Empty, string.Empty);
            string name = nameIdx < (uint)strings.Length ? strings[nameIdx] : string.Empty;
            result.Add(new DexMethodRef(cls, name, shorty, ret));
        }
        return result;
    }

    private static List<DexClassDef> ReadClassDefs(
        ReadOnlySpan<byte> data, uint count, uint offset, string[] strings, string[] types)
    {
        if (count == 0 || offset == 0 || offset >= data.Length)
            return [];
        int n = (int)Math.Min(count, (uint)((data.Length - (int)offset) / 32));
        var result = new List<DexClassDef>(n);
        var cursor = new BinaryCursor(data, (int)offset);

        for (int i = 0; i < n; i++)
        {
            uint classIdx = cursor.ReadUInt32();
            uint accessFlags = cursor.ReadUInt32();
            uint superIdx = cursor.ReadUInt32();
            _ = cursor.ReadUInt32(); // interfaces_off
            uint sourceFileIdx = cursor.ReadUInt32();
            _ = cursor.ReadUInt32(); // annotations_off
            _ = cursor.ReadUInt32(); // class_data_off
            _ = cursor.ReadUInt32(); // static_values_off

            string cls = classIdx < (uint)types.Length ? types[classIdx] : string.Empty;
            string? superCls = superIdx != NoIndex && superIdx < (uint)types.Length ? types[superIdx] : null;
            string? sourceFile = sourceFileIdx != NoIndex && sourceFileIdx < (uint)strings.Length ? strings[sourceFileIdx] : null;
            result.Add(new DexClassDef(cls, superCls, accessFlags, sourceFile));
        }
        return result;
    }

    public static string FormatDescriptor(string descriptor)
    {
        if (string.IsNullOrEmpty(descriptor))
            return string.Empty;

        int arrayDims = 0;
        while (arrayDims < descriptor.Length && descriptor[arrayDims] == '[')
            arrayDims++;

        string core = descriptor.Substring(arrayDims);
        string baseName = core switch
        {
            "V" => "void",
            "Z" => "boolean",
            "B" => "byte",
            "S" => "short",
            "C" => "char",
            "I" => "int",
            "J" => "long",
            "F" => "float",
            "D" => "double",
            _ when core.Length >= 2 && core[0] == 'L' && core[^1] == ';' =>
                core.Substring(1, core.Length - 2).Replace('/', '.'),
            _ => core,
        };

        if (arrayDims == 0)
            return baseName;
        return baseName + string.Concat(Enumerable.Repeat("[]", arrayDims));
    }

    public static uint ComputeAdler32(ReadOnlySpan<byte> data)
    {
        const uint ModAdler = 65521;
        uint a = 1, b = 0;
        for (int i = 0; i < data.Length; i++)
        {
            a = (a + data[i]) % ModAdler;
            b = (b + a) % ModAdler;
        }
        return (b << 16) | a;
    }
}
