using System.Text;
using Xoeris.Raven.Pkg.Binary;

namespace Xoeris.Raven.Pkg.Resources;

/// <summary>
/// Parses AOSP RES_STRING_POOL_TYPE (0x0001) chunks used in both AXML and resources.arsc.
/// </summary>
public sealed class StringPool
{
    public const uint FlagSorted = 1u << 0;
    public const uint FlagUtf8 = 1u << 8;

    private readonly string[] _strings;

    public StringPool(string[] strings, bool isUtf8, bool isSorted)
    {
        _strings = strings;
        IsUtf8 = isUtf8;
        IsSorted = isSorted;
    }

    public int Count => _strings.Length;
    public bool IsUtf8 { get; }
    public bool IsSorted { get; }
    public IReadOnlyList<string> Strings => _strings;

    public string? GetOrNull(int index) =>
        (uint)index < (uint)_strings.Length ? _strings[index] : null;

    public string? GetOrNull(uint index) =>
        index < (uint)_strings.Length ? _strings[(int)index] : null;

    public string this[int index] => _strings[index];

    public static StringPool Parse(ReadOnlySpan<byte> chunk)
    {
        var cursor = new BinaryCursor(chunk);
        var header = ResChunkHeader.Read(ref cursor);
        if (header.Type != ResChunkHeader.ResStringPoolType)
            throw new InvalidDataException($"Expected RES_STRING_POOL_TYPE (0x0001), got 0x{header.Type:X4}.");
        if (header.HeaderSize < 28)
            throw new InvalidDataException($"StringPool header too small: {header.HeaderSize}.");

        uint stringCount = cursor.ReadUInt32();
        uint styleCount = cursor.ReadUInt32();
        uint flags = cursor.ReadUInt32();
        uint stringsStart = cursor.ReadUInt32();
        uint stylesStart = cursor.ReadUInt32();
        _ = styleCount;
        _ = stylesStart;

        bool isUtf8 = (flags & FlagUtf8) != 0;
        bool isSorted = (flags & FlagSorted) != 0;

        if (stringCount > 10_000_000)
            throw new InvalidDataException($"Unreasonable stringCount in StringPool: {stringCount}.");

        cursor.Offset = header.HeaderSize;
        var offsets = new uint[stringCount];
        for (uint i = 0; i < stringCount; i++)
            offsets[i] = cursor.ReadUInt32();

        var strings = new string[stringCount];
        for (uint i = 0; i < stringCount; i++)
        {
            long absOffset = (long)stringsStart + offsets[i];
            if (absOffset < 0 || absOffset >= chunk.Length)
            {
                strings[i] = string.Empty;
                continue;
            }

            var strCursor = new BinaryCursor(chunk, (int)absOffset);
            strings[i] = isUtf8
                ? ReadUtf8PoolString(ref strCursor)
                : ReadUtf16PoolString(ref strCursor);
        }

        return new StringPool(strings, isUtf8, isSorted);
    }

    private static string ReadUtf8PoolString(ref BinaryCursor cursor)
    {
        // First: UTF-16 code unit length (unused when we have UTF-8 byte length)
        _ = ReadUtf8Length(ref cursor);
        int byteLen = ReadUtf8Length(ref cursor);
        if (byteLen == 0)
            return string.Empty;
        var bytes = cursor.ReadBytes(byteLen);
        return BinaryCursor.DecodeMutf8(bytes);
    }

    private static int ReadUtf8Length(ref BinaryCursor cursor)
    {
        byte b0 = cursor.ReadByte();
        if ((b0 & 0x80) != 0)
        {
            byte b1 = cursor.ReadByte();
            return ((b0 & 0x7F) << 8) | b1;
        }
        return b0;
    }

    private static string ReadUtf16PoolString(ref BinaryCursor cursor)
    {
        ushort u0 = cursor.ReadUInt16();
        int charLen = (u0 & 0x8000) != 0
            ? ((u0 & 0x7FFF) << 16) | cursor.ReadUInt16()
            : u0;
        if (charLen == 0)
            return string.Empty;
        var bytes = cursor.ReadBytes(charLen * 2);
        return Encoding.Unicode.GetString(bytes);
    }
}
