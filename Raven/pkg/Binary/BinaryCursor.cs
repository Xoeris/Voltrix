using System.Buffers.Binary;
using System.Text;

namespace Xoeris.Raven.Pkg.Binary;

/// <summary>
/// Bounds-checked little-endian binary reader for untrusted APK structures (AXML, ARSC, DEX).
/// </summary>
public ref struct BinaryCursor
{
    private readonly ReadOnlySpan<byte> _data;
    private int _offset;

    public BinaryCursor(ReadOnlySpan<byte> data, int offset = 0)
    {
        if ((uint)offset > (uint)data.Length)
            throw new InvalidDataException($"Initial cursor offset {offset} out of range (length {data.Length}).");
        _data = data;
        _offset = offset;
    }

    public int Offset
    {
        readonly get => _offset;
        set
        {
            if ((uint)value > (uint)_data.Length)
                throw new InvalidDataException($"Cursor offset {value} out of range (length {_data.Length}).");
            _offset = value;
        }
    }

    public readonly int Length => _data.Length;
    public readonly int Remaining => _data.Length - _offset;
    public readonly bool IsAtEnd => _offset >= _data.Length;

    public readonly void EnsureAvailable(int count)
    {
        if (count < 0 || count > Remaining)
            throw new InvalidDataException($"Unexpected end of binary data at offset {_offset}: needed {count} bytes, remaining {Remaining}.");
    }

    public void Skip(int count)
    {
        EnsureAvailable(count);
        _offset += count;
    }

    public byte ReadByte()
    {
        EnsureAvailable(1);
        return _data[_offset++];
    }

    public sbyte ReadSByte() => unchecked((sbyte)ReadByte());

    public ushort ReadUInt16()
    {
        EnsureAvailable(2);
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(_offset, 2));
        _offset += 2;
        return value;
    }

    public short ReadInt16() => unchecked((short)ReadUInt16());

    public uint ReadUInt32()
    {
        EnsureAvailable(4);
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(_data.Slice(_offset, 4));
        _offset += 4;
        return value;
    }

    public int ReadInt32() => unchecked((int)ReadUInt32());

    public ulong ReadUInt64()
    {
        EnsureAvailable(8);
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(_data.Slice(_offset, 8));
        _offset += 8;
        return value;
    }

    public ReadOnlySpan<byte> ReadBytes(int count)
    {
        EnsureAvailable(count);
        var slice = _data.Slice(_offset, count);
        _offset += count;
        return slice;
    }

    /// <summary>
    /// Reads a DEX ULEB128 unsigned integer (at most 5 bytes).
    /// </summary>
    public uint ReadUleb128()
    {
        uint result = 0;
        int shift = 0;
        for (int i = 0; i < 5; i++)
        {
            byte b = ReadByte();
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return result;
            shift += 7;
        }
        throw new InvalidDataException($"Invalid ULEB128 sequence at offset {_offset}.");
    }

    /// <summary>
    /// Reads a fixed-size UTF-16LE NUL-terminated string field (e.g. ResTable_package.name[128]).
    /// </summary>
    public string ReadFixedUtf16String(int charCount)
    {
        var bytes = ReadBytes(charCount * 2);
        int end = bytes.Length;
        for (int i = 0; i < bytes.Length; i += 2)
        {
            if (bytes[i] == 0 && bytes[i + 1] == 0)
            {
                end = i;
                break;
            }
        }
        return Encoding.Unicode.GetString(bytes.Slice(0, end));
    }

    /// <summary>
    /// Decodes a NUL-terminated MUTF-8 / UTF-8 string starting at the current offset.
    /// </summary>
    public string ReadMutf8String()
    {
        int start = _offset;
        while (_offset < _data.Length && _data[_offset] != 0)
            _offset++;
        var span = _data.Slice(start, _offset - start);
        if (_offset < _data.Length)
            _offset++; // consume NUL terminator
        return DecodeMutf8(span);
    }

    /// <summary>
    /// Decodes Modified UTF-8 (used by DEX and Android UTF-8 string pools) into a .NET string.
    /// </summary>
    public static string DecodeMutf8(ReadOnlySpan<byte> bytes)
    {
        // Fast path: pure ASCII
        bool asciiOnly = true;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] >= 0x80 || bytes[i] == 0)
            {
                asciiOnly = false;
                break;
            }
        }
        if (asciiOnly)
            return Encoding.ASCII.GetString(bytes);

        var sb = new StringBuilder(bytes.Length);
        int pos = 0;
        while (pos < bytes.Length)
        {
            byte a = bytes[pos++];
            if (a < 0x80)
            {
                sb.Append((char)a);
            }
            else if ((a & 0xE0) == 0xC0)
            {
                if (pos >= bytes.Length)
                {
                    sb.Append('\uFFFD');
                    break;
                }
                byte b = bytes[pos++];
                char ch = (char)(((a & 0x1F) << 6) | (b & 0x3F));
                sb.Append(ch);
            }
            else if ((a & 0xF0) == 0xE0)
            {
                if (pos + 1 >= bytes.Length)
                {
                    sb.Append('\uFFFD');
                    break;
                }
                byte b = bytes[pos++];
                byte c = bytes[pos++];
                char ch = (char)(((a & 0x0F) << 12) | ((b & 0x3F) << 6) | (c & 0x3F));
                sb.Append(ch);
            }
            else if ((a & 0xF8) == 0xF0 && pos + 2 < bytes.Length)
            {
                // Standard 4-byte UTF-8 fallback (some modern tools emit real UTF-8 in string pools)
                byte b = bytes[pos++];
                byte c = bytes[pos++];
                byte d = bytes[pos++];
                int codePoint = ((a & 0x07) << 18) | ((b & 0x3F) << 12) | ((c & 0x3F) << 6) | (d & 0x3F);
                if (codePoint is >= 0x10000 and <= 0x10FFFF)
                    sb.Append(char.ConvertFromUtf32(codePoint));
                else
                    sb.Append('\uFFFD');
            }
            else
            {
                sb.Append('\uFFFD');
            }
        }
        return sb.ToString();
    }
}

/// <summary>
/// Common 8-byte AOSP ResChunk_header shared by AXML and resources.arsc.
/// </summary>
public readonly record struct ResChunkHeader(ushort Type, ushort HeaderSize, uint ChunkSize)
{
    public const ushort ResNullType = 0x0000;
    public const ushort ResStringPoolType = 0x0001;
    public const ushort ResTableType = 0x0002;
    public const ushort ResXmlType = 0x0003;

    public const ushort ResXmlStartNamespaceType = 0x0100;
    public const ushort ResXmlEndNamespaceType = 0x0101;
    public const ushort ResXmlStartElementType = 0x0102;
    public const ushort ResXmlEndElementType = 0x0103;
    public const ushort ResXmlCdataType = 0x0104;
    public const ushort ResXmlResourceMapType = 0x0180;

    public const ushort ResTablePackageType = 0x0200;
    public const ushort ResTableTypeType = 0x0201;
    public const ushort ResTableTypeSpecType = 0x0202;
    public const ushort ResTableLibraryType = 0x0203;
    public const ushort ResTableOverlayableType = 0x0204;
    public const ushort ResTableStagedAliasType = 0x0206;

    public static ResChunkHeader Read(ref BinaryCursor cursor)
    {
        ushort type = cursor.ReadUInt16();
        ushort headerSize = cursor.ReadUInt16();
        uint chunkSize = cursor.ReadUInt32();
        if (headerSize < 8 || chunkSize < headerSize)
            throw new InvalidDataException($"Invalid ResChunkHeader: type=0x{type:X4}, headerSize={headerSize}, chunkSize={chunkSize}.");
        return new ResChunkHeader(type, headerSize, chunkSize);
    }
}
