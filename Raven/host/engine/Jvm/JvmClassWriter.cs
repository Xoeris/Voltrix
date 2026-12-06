using System.Buffers.Binary;
using System.Text;

namespace Xoeris.Raven.Engine.Jvm;

public readonly record struct JvmExceptionEntry(ushort StartPc, ushort EndPc, ushort HandlerPc, ushort CatchType);

/// <summary>
/// Minimal, spec-compliant JVM classfile writer (classfile version 49.0 = Java 5, verified via type inference on OpenJDK 21).
/// </summary>
public sealed class JvmClassWriter
{
    private const ushort MajorVersion = 49; // Java 5: no StackMapTable required by JVM verifier
    private const ushort InterfaceCodeMajorVersion = 52; // Java 8: required for non-abstract interface methods (default/static/private)
    private bool _needsJava8;

    private readonly List<byte[]> _cpEntries = [];
    private readonly Dictionary<string, ushort> _utf8Map = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ushort> _classMap = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ushort> _stringMap = new(StringComparer.Ordinal);
    private readonly Dictionary<(ushort, ushort), ushort> _natMap = new();
    private readonly Dictionary<(byte, ushort, ushort), ushort> _refMap = new();
    private readonly Dictionary<int, ushort> _intMap = new();
    private readonly Dictionary<uint, ushort> _floatMap = new();
    private readonly Dictionary<long, ushort> _longMap = new();
    private readonly Dictionary<ulong, ushort> _doubleMap = new();

    private readonly List<byte[]> _fields = [];
    private readonly List<byte[]> _methods = [];

    private ushort _accessFlags;
    private ushort _thisClass;
    private ushort _superClass;
    private readonly List<ushort> _interfaces = [];
    private string? _sourceFile;

    public void SetHeader(ushort accessFlags, string internalName, string? superInternalName, IReadOnlyList<string> interfaces, string? sourceFile)
    {
        // Strip DEX-only flags; add ACC_SUPER (0x0020) for non-interface classes
        ushort jvmFlags = (ushort)(accessFlags & 0x7631);
        if ((jvmFlags & 0x0200) == 0) // not ACC_INTERFACE
            jvmFlags |= 0x0020; // ACC_SUPER
        _accessFlags = jvmFlags;
        _thisClass = AddClass(internalName);
        _superClass = superInternalName != null ? AddClass(superInternalName) : (ushort)0;
        foreach (string iface in interfaces)
            _interfaces.Add(AddClass(iface));
        _sourceFile = sourceFile;
    }

    public ushort AddUtf8(string value)
    {
        if (_utf8Map.TryGetValue(value, out ushort idx))
            return idx;
        byte[] utf8 = EncodeModifiedUtf8(value);
        var entry = new byte[3 + utf8.Length];
        entry[0] = 1; // CONSTANT_Utf8
        BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(1, 2), (ushort)utf8.Length);
        utf8.CopyTo(entry, 3);
        idx = AddCpEntry(entry);
        _utf8Map[value] = idx;
        return idx;
    }

    public ushort AddClass(string internalName)
    {
        if (_classMap.TryGetValue(internalName, out ushort idx))
            return idx;
        ushort nameIdx = AddUtf8(internalName);
        var entry = new byte[3];
        entry[0] = 7; // CONSTANT_Class
        BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(1, 2), nameIdx);
        idx = AddCpEntry(entry);
        _classMap[internalName] = idx;
        return idx;
    }

    public ushort AddString(string value)
    {
        if (_stringMap.TryGetValue(value, out ushort idx))
            return idx;
        ushort utfIdx = AddUtf8(value);
        var entry = new byte[3];
        entry[0] = 8; // CONSTANT_String
        BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(1, 2), utfIdx);
        idx = AddCpEntry(entry);
        _stringMap[value] = idx;
        return idx;
    }

    public ushort AddInteger(int value)
    {
        if (_intMap.TryGetValue(value, out ushort idx))
            return idx;
        var entry = new byte[5];
        entry[0] = 3; // CONSTANT_Integer
        BinaryPrimitives.WriteInt32BigEndian(entry.AsSpan(1, 4), value);
        idx = AddCpEntry(entry);
        _intMap[value] = idx;
        return idx;
    }

    public ushort AddFloat(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        if (_floatMap.TryGetValue(bits, out ushort idx))
            return idx;
        var entry = new byte[5];
        entry[0] = 4; // CONSTANT_Float
        BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(1, 4), bits);
        idx = AddCpEntry(entry);
        _floatMap[bits] = idx;
        return idx;
    }

    public ushort AddLong(long value)
    {
        if (_longMap.TryGetValue(value, out ushort idx))
            return idx;
        var entry = new byte[9];
        entry[0] = 5; // CONSTANT_Long (takes 2 CP slots)
        BinaryPrimitives.WriteInt64BigEndian(entry.AsSpan(1, 8), value);
        idx = AddCpEntry(entry);
        _cpEntries.Add(Array.Empty<byte>()); // phantom slot
        _longMap[value] = idx;
        return idx;
    }

    public ushort AddDouble(double value)
    {
        ulong bits = BitConverter.DoubleToUInt64Bits(value);
        if (_doubleMap.TryGetValue(bits, out ushort idx))
            return idx;
        var entry = new byte[9];
        entry[0] = 6; // CONSTANT_Double (takes 2 CP slots)
        BinaryPrimitives.WriteUInt64BigEndian(entry.AsSpan(1, 8), bits);
        idx = AddCpEntry(entry);
        _cpEntries.Add(Array.Empty<byte>()); // phantom slot
        _doubleMap[bits] = idx;
        return idx;
    }

    public ushort AddNameAndType(string name, string descriptor)
    {
        ushort n = AddUtf8(name);
        ushort d = AddUtf8(descriptor);
        if (_natMap.TryGetValue((n, d), out ushort idx))
            return idx;
        var entry = new byte[5];
        entry[0] = 12; // CONSTANT_NameAndType
        BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(1, 2), n);
        BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(3, 2), d);
        idx = AddCpEntry(entry);
        _natMap[(n, d)] = idx;
        return idx;
    }

    public ushort AddFieldref(string ownerInternal, string name, string descriptor) =>
        AddMemberRef(9, ownerInternal, name, descriptor);

    public ushort AddMethodref(string ownerInternal, string name, string descriptor) =>
        AddMemberRef(10, ownerInternal, name, descriptor);

    public ushort AddInterfaceMethodref(string ownerInternal, string name, string descriptor) =>
        AddMemberRef(11, ownerInternal, name, descriptor);

    private ushort AddMemberRef(byte tag, string ownerInternal, string name, string descriptor)
    {
        ushort cls = AddClass(ownerInternal);
        ushort nat = AddNameAndType(name, descriptor);
        if (_refMap.TryGetValue((tag, cls, nat), out ushort idx))
            return idx;
        var entry = new byte[5];
        entry[0] = tag;
        BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(1, 2), cls);
        BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(3, 2), nat);
        idx = AddCpEntry(entry);
        _refMap[(tag, cls, nat)] = idx;
        return idx;
    }

    private ushort AddCpEntry(byte[] entry)
    {
        _cpEntries.Add(entry);
        return (ushort)_cpEntries.Count; // 1-based
    }

    public void AddField(ushort accessFlags, string name, string descriptor, object? constant = null)
    {
        ushort jvmFlags = (ushort)(accessFlags & 0x50DF);
        ushort nameIdx = AddUtf8(name);
        ushort descIdx = AddUtf8(descriptor);
        // ConstantValue initialises a static field when its class is prepared (HotSpot does so for non-final fields too).
        ushort constIdx = 0;
        if ((accessFlags & 0x0008) != 0 && constant != null)
        {
            switch (descriptor)
            {
                case "Z" or "B" or "C" or "S" or "I" when constant is int iv: constIdx = AddInteger(iv); break;
                case "J" when constant is long lv: constIdx = AddLong(lv); break;
                case "J" when constant is int li: constIdx = AddLong(li); break;
                case "F" when constant is float fv: constIdx = AddFloat(fv); break;
                case "D" when constant is double dv: constIdx = AddDouble(dv); break;
                case "Ljava/lang/String;" when constant is string sv: constIdx = AddString(sv); break;
            }
        }
        ushort attrNameIdx = constIdx != 0 ? AddUtf8("ConstantValue") : (ushort)0;
        var buf = new byte[constIdx != 0 ? 16 : 8];
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(0, 2), jvmFlags);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), nameIdx);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(4, 2), descIdx);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(6, 2), (ushort)(constIdx != 0 ? 1 : 0)); // attributes_count
        if (constIdx != 0)
        {
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(8, 2), attrNameIdx);
            BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(10, 4), 2);
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(14, 2), constIdx);
        }
        _fields.Add(buf);
    }

    public void AddMethod(
        ushort accessFlags,
        string name,
        string descriptor,
        byte[]? codeBytes,
        ushort maxStack,
        ushort maxLocals,
        IReadOnlyList<JvmExceptionEntry>? exceptions = null)
    {
        if ((_accessFlags & 0x0200) != 0 && codeBytes != null && name != "<clinit>") _needsJava8 = true; // interface method with a body
        // Strip DEX-only ACC_CONSTRUCTOR (0x10000) / ACC_DECLARED_SYNCHRONIZED (0x20000)
        ushort jvmFlags = (ushort)(accessFlags & 0x1DFF);
        ushort nameIdx = AddUtf8(name);
        ushort descIdx = AddUtf8(descriptor);

        using var ms = new MemoryStream();
        WriteU2(ms, jvmFlags);
        WriteU2(ms, nameIdx);
        WriteU2(ms, descIdx);

        if (codeBytes == null)
        {
            WriteU2(ms, 0); // abstract / native: no Code attribute
        }
        else
        {
            ushort codeAttrName = AddUtf8("Code");
            int exCount = exceptions?.Count ?? 0;
            uint attrLen = (uint)(2 + 2 + 4 + codeBytes.Length + 2 + exCount * 8 + 2);
            WriteU2(ms, 1); // 1 attribute: Code
            WriteU2(ms, codeAttrName);
            WriteU4(ms, attrLen);
            WriteU2(ms, maxStack);
            WriteU2(ms, maxLocals);
            WriteU4(ms, (uint)codeBytes.Length);
            ms.Write(codeBytes);
            WriteU2(ms, (ushort)exCount);
            if (exceptions != null)
            {
                foreach (var ex in exceptions)
                {
                    WriteU2(ms, ex.StartPc);
                    WriteU2(ms, ex.EndPc);
                    WriteU2(ms, ex.HandlerPc);
                    WriteU2(ms, ex.CatchType);
                }
            }
            WriteU2(ms, 0); // Code sub-attributes count
        }

        _methods.Add(ms.ToArray());
    }

    public byte[] ToByteArray()
    {
        ushort sourceFileAttrIdx = 0;
        ushort sourceFileValIdx = 0;
        if (!string.IsNullOrEmpty(_sourceFile))
        {
            sourceFileAttrIdx = AddUtf8("SourceFile");
            sourceFileValIdx = AddUtf8(_sourceFile);
        }

        using var ms = new MemoryStream();
        WriteU4(ms, 0xCAFEBABEu);
        WriteU2(ms, 0); // minor
        WriteU2(ms, _needsJava8 ? InterfaceCodeMajorVersion : MajorVersion);
        WriteU2(ms, (ushort)(_cpEntries.Count + 1));
        foreach (var entry in _cpEntries)
        {
            if (entry.Length > 0)
                ms.Write(entry);
        }
        WriteU2(ms, _accessFlags);
        WriteU2(ms, _thisClass);
        WriteU2(ms, _superClass);
        WriteU2(ms, (ushort)_interfaces.Count);
        foreach (ushort iface in _interfaces)
            WriteU2(ms, iface);
        WriteU2(ms, (ushort)_fields.Count);
        foreach (var f in _fields)
            ms.Write(f);
        WriteU2(ms, (ushort)_methods.Count);
        foreach (var m in _methods)
            ms.Write(m);

        if (sourceFileAttrIdx != 0)
        {
            WriteU2(ms, 1);
            WriteU2(ms, sourceFileAttrIdx);
            WriteU4(ms, 2);
            WriteU2(ms, sourceFileValIdx);
        }
        else
        {
            WriteU2(ms, 0);
        }
        return ms.ToArray();
    }

    private static void WriteU2(Stream s, ushort v)
    {
        s.WriteByte((byte)(v >> 8));
        s.WriteByte((byte)(v & 0xFF));
    }

    private static void WriteU4(Stream s, uint v)
    {
        s.WriteByte((byte)(v >> 24));
        s.WriteByte((byte)(v >> 16));
        s.WriteByte((byte)(v >> 8));
        s.WriteByte((byte)(v & 0xFF));
    }

    private static byte[] EncodeModifiedUtf8(string s)
    {
        // Fast path for ASCII without NUL
        bool fast = true;
        foreach (char c in s)
        {
            if (c == 0 || c >= 0x80) { fast = false; break; }
        }
        if (fast) return Encoding.ASCII.GetBytes(s);

        using var ms = new MemoryStream(s.Length * 2);
        foreach (char c in s)
        {
            if (c >= 0x0001 && c <= 0x007F)
            {
                ms.WriteByte((byte)c);
            }
            else if (c == 0x0000 || c <= 0x07FF)
            {
                ms.WriteByte((byte)(0xC0 | ((c >> 6) & 0x1F)));
                ms.WriteByte((byte)(0x80 | (c & 0x3F)));
            }
            else
            {
                ms.WriteByte((byte)(0xE0 | ((c >> 12) & 0x0F)));
                ms.WriteByte((byte)(0x80 | ((c >> 6) & 0x3F)));
                ms.WriteByte((byte)(0x80 | (c & 0x3F)));
            }
        }
        return ms.ToArray();
    }
}
