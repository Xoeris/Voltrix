using System.Text;
using Xoeris.Raven.Pkg.Binary;

namespace Xoeris.Raven.Engine.Dex;

public sealed record DexProtoDescriptor(string ReturnDescriptor, string[] ParamDescriptors)
{
    public string JvmDescriptor => $"({string.Concat(ParamDescriptors)}){ReturnDescriptor}";
}

public sealed record DexFieldInfo(string OwnerInternal, string Name, string Descriptor);
public sealed record DexMethodInfo(string OwnerInternal, string Name, DexProtoDescriptor Proto);

public sealed record DexEncodedField(int FieldIdx, uint AccessFlags, object? StaticValue = null);

public sealed record DexCatchHandler(string? ExceptionInternalName, int HandlerPc);
public sealed record DexTryBlock(int StartPc, int EndPc, IReadOnlyList<DexCatchHandler> Handlers);

public sealed record DexCodeItem(
    ushort RegistersSize,
    ushort InsSize,
    ushort OutsSize,
    ushort[] Insns,
    IReadOnlyList<DexTryBlock> TryBlocks);

public sealed record DexEncodedMethod(int MethodIdx, uint AccessFlags, DexCodeItem? Code);

public sealed class DexClassFull
{
    public required string InternalName { get; init; }
    public string? SuperInternalName { get; init; }
    public uint AccessFlags { get; init; }
    public string? SourceFile { get; init; }
    public IReadOnlyList<string> InterfaceInternalNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<DexEncodedField> StaticFields { get; init; } = Array.Empty<DexEncodedField>();
    public IReadOnlyList<DexEncodedField> InstanceFields { get; init; } = Array.Empty<DexEncodedField>();
    public IReadOnlyList<DexEncodedMethod> DirectMethods { get; init; } = Array.Empty<DexEncodedMethod>();
    public IReadOnlyList<DexEncodedMethod> VirtualMethods { get; init; } = Array.Empty<DexEncodedMethod>();
}

public sealed class DexImage
{
    public required string[] Strings { get; init; }
    public required string[] TypeDescriptors { get; init; }
    public required DexProtoDescriptor[] Protos { get; init; }
    public required DexFieldInfo[] Fields { get; init; }
    public required DexMethodInfo[] Methods { get; init; }
    public required IReadOnlyList<DexClassFull> Classes { get; init; }

    public static string DescriptorToInternalName(string descriptor)
    {
        if (descriptor.Length >= 2 && descriptor[0] == 'L' && descriptor[^1] == ';')
            return descriptor.Substring(1, descriptor.Length - 2);
        return descriptor;
    }
}

/// <summary>
/// Full DEX reader extracting class_data_item, code_item, try/catch blocks, and JVM-ready descriptors for translation.
/// </summary>
public static class DexCodeReader
{
    private const uint NoIndex = 0xFFFFFFFFu;

    public static DexImage Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 112)
            throw new InvalidDataException($"DEX too small ({data.Length} bytes).");

        var cursor = new BinaryCursor(data);
        var magic = cursor.ReadBytes(8);
        if (magic[0] != (byte)'d' || magic[1] != (byte)'e' || magic[2] != (byte)'x' || magic[3] != (byte)'\n')
            throw new InvalidDataException("Invalid DEX magic.");

        cursor.Skip(24); // checksum + signature
        _ = cursor.ReadUInt32(); // fileSize
        _ = cursor.ReadUInt32(); // headerSize
        uint endianTag = cursor.ReadUInt32();
        if (endianTag != 0x12345678u)
            throw new InvalidDataException($"Unsupported DEX endian tag 0x{endianTag:X8}.");

        cursor.Skip(12); // link_size, link_off, map_off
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

        string[] strings = ReadStrings(data, stringIdsSize, stringIdsOff);
        string[] types = ReadTypes(data, typeIdsSize, typeIdsOff, strings);
        DexProtoDescriptor[] protos = ReadProtos(data, protoIdsSize, protoIdsOff, types);
        DexFieldInfo[] fields = ReadFields(data, fieldIdsSize, fieldIdsOff, strings, types);
        DexMethodInfo[] methods = ReadMethods(data, methodIdsSize, methodIdsOff, strings, types, protos);
        var classes = ReadClasses(data, classDefsSize, classDefsOff, strings, types);

        return new DexImage
        {
            Strings = strings,
            TypeDescriptors = types,
            Protos = protos,
            Fields = fields,
            Methods = methods,
            Classes = classes,
        };
    }

    private static string[] ReadStrings(ReadOnlySpan<byte> data, uint count, uint offset)
    {
        if (count == 0 || offset == 0) return Array.Empty<string>();
        var res = new string[count];
        var c = new BinaryCursor(data, (int)offset);
        for (int i = 0; i < count; i++)
        {
            uint strOff = c.ReadUInt32();
            var sc = new BinaryCursor(data, (int)strOff);
            _ = sc.ReadUleb128();
            res[i] = sc.ReadMutf8String();
        }
        return res;
    }

    private static string[] ReadTypes(ReadOnlySpan<byte> data, uint count, uint offset, string[] strings)
    {
        if (count == 0 || offset == 0) return Array.Empty<string>();
        var res = new string[count];
        var c = new BinaryCursor(data, (int)offset);
        for (int i = 0; i < count; i++)
            res[i] = strings[c.ReadUInt32()];
        return res;
    }

    private static DexProtoDescriptor[] ReadProtos(ReadOnlySpan<byte> data, uint count, uint offset, string[] types)
    {
        if (count == 0 || offset == 0) return Array.Empty<DexProtoDescriptor>();
        var res = new DexProtoDescriptor[count];
        var c = new BinaryCursor(data, (int)offset);
        for (int i = 0; i < count; i++)
        {
            _ = c.ReadUInt32(); // shorty_idx
            uint retIdx = c.ReadUInt32();
            uint paramsOff = c.ReadUInt32();
            string[] paramDescs = Array.Empty<string>();
            if (paramsOff != 0)
            {
                var pc = new BinaryCursor(data, (int)paramsOff);
                uint pCount = pc.ReadUInt32();
                paramDescs = new string[pCount];
                for (int p = 0; p < pCount; p++)
                    paramDescs[p] = types[pc.ReadUInt16()];
            }
            res[i] = new DexProtoDescriptor(types[retIdx], paramDescs);
        }
        return res;
    }

    private static DexFieldInfo[] ReadFields(ReadOnlySpan<byte> data, uint count, uint offset, string[] strings, string[] types)
    {
        if (count == 0 || offset == 0) return Array.Empty<DexFieldInfo>();
        var res = new DexFieldInfo[count];
        var c = new BinaryCursor(data, (int)offset);
        for (int i = 0; i < count; i++)
        {
            ushort clsIdx = c.ReadUInt16();
            ushort typIdx = c.ReadUInt16();
            uint nameIdx = c.ReadUInt32();
            res[i] = new DexFieldInfo(
                DexImage.DescriptorToInternalName(types[clsIdx]),
                strings[nameIdx],
                types[typIdx]);
        }
        return res;
    }

    private static DexMethodInfo[] ReadMethods(
        ReadOnlySpan<byte> data, uint count, uint offset, string[] strings, string[] types, DexProtoDescriptor[] protos)
    {
        if (count == 0 || offset == 0) return Array.Empty<DexMethodInfo>();
        var res = new DexMethodInfo[count];
        var c = new BinaryCursor(data, (int)offset);
        for (int i = 0; i < count; i++)
        {
            ushort clsIdx = c.ReadUInt16();
            ushort protoIdx = c.ReadUInt16();
            uint nameIdx = c.ReadUInt32();
            res[i] = new DexMethodInfo(
                DexImage.DescriptorToInternalName(types[clsIdx]),
                strings[nameIdx],
                protos[protoIdx]);
        }
        return res;
    }

    private static List<DexClassFull> ReadClasses(ReadOnlySpan<byte> data, uint count, uint offset, string[] strings, string[] types)
    {
        var list = new List<DexClassFull>((int)count);
        if (count == 0 || offset == 0) return list;

        var c = new BinaryCursor(data, (int)offset);
        for (int i = 0; i < count; i++)
        {
            uint classIdx = c.ReadUInt32();
            uint accessFlags = c.ReadUInt32();
            uint superIdx = c.ReadUInt32();
            uint interfacesOff = c.ReadUInt32();
            uint sourceFileIdx = c.ReadUInt32();
            _ = c.ReadUInt32(); // annotations_off
            uint classDataOff = c.ReadUInt32();
            uint staticValuesOff = c.ReadUInt32();

            var interfaces = new List<string>();
            if (interfacesOff != 0)
            {
                var ic = new BinaryCursor(data, (int)interfacesOff);
                uint iCount = ic.ReadUInt32();
                for (int k = 0; k < iCount; k++)
                    interfaces.Add(DexImage.DescriptorToInternalName(types[ic.ReadUInt16()]));
            }

            var staticFields = new List<DexEncodedField>();
            var instanceFields = new List<DexEncodedField>();
            var directMethods = new List<DexEncodedMethod>();
            var virtualMethods = new List<DexEncodedMethod>();

            if (classDataOff != 0)
            {
                var cd = new BinaryCursor(data, (int)classDataOff);
                uint sfSize = cd.ReadUleb128();
                uint ifSize = cd.ReadUleb128();
                uint dmSize = cd.ReadUleb128();
                uint vmSize = cd.ReadUleb128();

                ReadEncodedFields(ref cd, sfSize, staticFields);
                ApplyStaticValues(data, staticValuesOff, strings, staticFields);
                ReadEncodedFields(ref cd, ifSize, instanceFields);
                ReadEncodedMethods(data, ref cd, dmSize, types, directMethods);
                ReadEncodedMethods(data, ref cd, vmSize, types, virtualMethods);
            }

            list.Add(new DexClassFull
            {
                InternalName = DexImage.DescriptorToInternalName(types[classIdx]),
                SuperInternalName = superIdx == NoIndex ? null : DexImage.DescriptorToInternalName(types[superIdx]),
                AccessFlags = accessFlags,
                SourceFile = sourceFileIdx == NoIndex ? null : strings[sourceFileIdx],
                InterfaceInternalNames = interfaces,
                StaticFields = staticFields,
                InstanceFields = instanceFields,
                DirectMethods = directMethods,
                VirtualMethods = virtualMethods,
            });
        }
        return list;
    }

    /// <summary>
    /// Initial values of static fields (encoded_array at static_values_off), in field order. Java's static-field
    /// initialisation is lost otherwise: dex keeps constants here instead of in &lt;clinit&gt;. Values are int, long, float,
    /// double or string; null/unsupported entries stop the scan.
    /// </summary>
    private static void ApplyStaticValues(ReadOnlySpan<byte> data, uint off, string[] strings, List<DexEncodedField> fields)
    {
        if (off == 0 || fields.Count == 0) return;
        int p = (int)off;
        uint n = 0; int shift = 0;
        while (true) { byte b = data[p++]; n |= (uint)(b & 0x7F) << shift; if ((b & 0x80) == 0) break; shift += 7; }
        for (int i = 0; i < n && i < fields.Count; i++)
        {
            byte head = data[p++];
            int type = head & 0x1F, arg = head >> 5, size = arg + 1;
            object? v = null;
            switch (type)
            {
                case 0x1E: v = null; break;                                    // null
                case 0x1F: v = arg != 0 ? 1 : 0; break;                        // boolean: the value is in the argument
                default:
                {
                    ulong raw = 0;
                    for (int k = 0; k < size; k++) raw |= (ulong)data[p + k] << (8 * k);
                    p += size;
                    switch (type)
                    {
                        case 0x00: v = (int)(sbyte)raw; break;
                        case 0x02: v = (int)SignExtend(raw, size); break;
                        case 0x03: v = (int)raw; break;                        // char
                        case 0x04: v = (int)SignExtend(raw, size); break;
                        case 0x06: v = SignExtend(raw, size); break;
                        case 0x10: v = BitConverter.UInt32BitsToSingle((uint)(raw << (8 * (4 - size)))); break;
                        case 0x11: v = BitConverter.UInt64BitsToDouble(raw << (8 * (8 - size))); break;
                        case 0x17: v = raw < (ulong)strings.Length ? strings[raw] : null; break;
                        default: return;                                       // types, methods, arrays: not supported yet
                    }
                    break;
                }
            }
            if (v != null) fields[i] = fields[i] with { StaticValue = v };
        }
    }

    private static long SignExtend(ulong raw, int size)
    {
        int bits = size * 8;
        return bits >= 64 ? (long)raw : ((long)(raw << (64 - bits))) >> (64 - bits);
    }

    private static void ReadEncodedFields(ref BinaryCursor cd, uint count, List<DexEncodedField> target)
    {
        int idx = 0;
        for (uint i = 0; i < count; i++)
        {
            idx += (int)cd.ReadUleb128();
            uint flags = cd.ReadUleb128();
            target.Add(new DexEncodedField(idx, flags));
        }
    }

    private static void ReadEncodedMethods(
        ReadOnlySpan<byte> data, ref BinaryCursor cd, uint count, string[] types, List<DexEncodedMethod> target)
    {
        int idx = 0;
        for (uint i = 0; i < count; i++)
        {
            idx += (int)cd.ReadUleb128();
            uint flags = cd.ReadUleb128();
            uint codeOff = cd.ReadUleb128();
            DexCodeItem? code = codeOff != 0 ? ReadCodeItem(data, (int)codeOff, types) : null;
            target.Add(new DexEncodedMethod(idx, flags, code));
        }
    }

    private static DexCodeItem ReadCodeItem(ReadOnlySpan<byte> data, int offset, string[] types)
    {
        var c = new BinaryCursor(data, offset);
        ushort registersSize = c.ReadUInt16();
        ushort insSize = c.ReadUInt16();
        ushort outsSize = c.ReadUInt16();
        ushort triesSize = c.ReadUInt16();
        _ = c.ReadUInt32(); // debug_info_off
        uint insnsSize = c.ReadUInt32();

        var insns = new ushort[insnsSize];
        for (int i = 0; i < insnsSize; i++)
            insns[i] = c.ReadUInt16();

        var tryBlocks = new List<DexTryBlock>(triesSize);
        if (triesSize > 0)
        {
            if ((insnsSize & 1) != 0)
                c.Skip(2); // padding

            var rawTries = new (uint StartAddr, ushort InsnCount, ushort HandlerOff)[triesSize];
            for (int i = 0; i < triesSize; i++)
                rawTries[i] = (c.ReadUInt32(), c.ReadUInt16(), c.ReadUInt16());

            int handlersBase = c.Offset;
            foreach (var t in rawTries)
            {
                var hc = new BinaryCursor(data, handlersBase + t.HandlerOff);
                int signedSize = ReadSleb128(ref hc);
                int absSize = Math.Abs(signedSize);
                var handlers = new List<DexCatchHandler>(absSize + 1);
                for (int h = 0; h < absSize; h++)
                {
                    uint typeIdx = hc.ReadUleb128();
                    uint addr = hc.ReadUleb128();
                    handlers.Add(new DexCatchHandler(DexImage.DescriptorToInternalName(types[typeIdx]), (int)addr));
                }
                if (signedSize <= 0)
                {
                    uint catchAllAddr = hc.ReadUleb128();
                    handlers.Add(new DexCatchHandler(null, (int)catchAllAddr));
                }
                tryBlocks.Add(new DexTryBlock((int)t.StartAddr, (int)(t.StartAddr + t.InsnCount), handlers));
            }
        }

        return new DexCodeItem(registersSize, insSize, outsSize, insns, tryBlocks);
    }

    private static int ReadSleb128(ref BinaryCursor cursor)
    {
        int result = 0;
        int shift = 0;
        byte b;
        do
        {
            b = cursor.ReadByte();
            result |= (b & 0x7F) << shift;
            shift += 7;
        } while ((b & 0x80) != 0 && shift < 35);

        if (shift < 32 && (b & 0x40) != 0)
            result |= -(1 << shift);
        return result;
    }
}
