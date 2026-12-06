using Xoeris.Raven.Pkg.Binary;
using Xoeris.Raven.Pkg.Resources;

namespace Xoeris.Raven.Pkg.Axml;

/// <summary>
/// Parses Android binary XML (AXML, RES_XML_TYPE = 0x0003).
/// </summary>
public static class AxmlParser
{
    private const uint NullIndex = 0xFFFFFFFFu;

    public static AxmlDocument Parse(ReadOnlySpan<byte> data)
    {
        var cursor = new BinaryCursor(data);
        var header = ResChunkHeader.Read(ref cursor);
        if (header.Type != ResChunkHeader.ResXmlType)
            throw new InvalidDataException($"Expected RES_XML_TYPE (0x0003), got 0x{header.Type:X4}.");

        int end = (int)Math.Min(header.ChunkSize, (uint)data.Length);
        int pos = header.HeaderSize;

        StringPool stringPool = new(Array.Empty<string>(), false, false);
        uint[] resourceMap = Array.Empty<uint>();
        var nsUriToPrefix = new Dictionary<string, string>(StringComparer.Ordinal);
        var stack = new Stack<AxmlElement>();
        AxmlElement? root = null;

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
                    stringPool = StringPool.Parse(chunkSlice);
                    break;

                case ResChunkHeader.ResXmlResourceMapType:
                    resourceMap = ParseResourceMap(chunkSlice, chunkHeader.HeaderSize);
                    break;

                case ResChunkHeader.ResXmlStartNamespaceType:
                {
                    if (chunkSlice.Length >= chunkHeader.HeaderSize + 8)
                    {
                        var nsCursor = new BinaryCursor(chunkSlice, chunkHeader.HeaderSize);
                        uint prefixIdx = nsCursor.ReadUInt32();
                        uint uriIdx = nsCursor.ReadUInt32();
                        string? prefix = prefixIdx == NullIndex ? null : stringPool.GetOrNull(prefixIdx);
                        string? uri = uriIdx == NullIndex ? null : stringPool.GetOrNull(uriIdx);
                        if (!string.IsNullOrEmpty(uri) && !string.IsNullOrEmpty(prefix))
                            nsUriToPrefix[uri] = prefix;
                    }
                    break;
                }

                case ResChunkHeader.ResXmlStartElementType:
                {
                    var el = ParseStartElement(chunkSlice, chunkHeader.HeaderSize, stringPool, resourceMap, nsUriToPrefix);
                    if (stack.Count > 0)
                        stack.Peek().Children.Add(el);
                    else
                        root ??= el;
                    stack.Push(el);
                    break;
                }

                case ResChunkHeader.ResXmlEndElementType:
                    if (stack.Count > 0)
                        stack.Pop();
                    break;

                case ResChunkHeader.ResXmlCdataType:
                {
                    if (stack.Count > 0 && chunkSlice.Length >= chunkHeader.HeaderSize + 4)
                    {
                        var cdataCursor = new BinaryCursor(chunkSlice, chunkHeader.HeaderSize);
                        uint textIdx = cdataCursor.ReadUInt32();
                        string? text = textIdx == NullIndex ? null : stringPool.GetOrNull(textIdx);
                        if (!string.IsNullOrEmpty(text))
                            stack.Peek().TextNodes.Add(text);
                    }
                    break;
                }
            }

            pos = chunkEnd;
        }

        return new AxmlDocument
        {
            StringPool = stringPool,
            ResourceMap = resourceMap,
            Namespaces = nsUriToPrefix,
            Root = root,
        };
    }

    private static uint[] ParseResourceMap(ReadOnlySpan<byte> chunk, ushort headerSize)
    {
        int payloadLen = chunk.Length - headerSize;
        if (payloadLen <= 0)
            return Array.Empty<uint>();
        int count = payloadLen / 4;
        var map = new uint[count];
        var cursor = new BinaryCursor(chunk, headerSize);
        for (int i = 0; i < count; i++)
            map[i] = cursor.ReadUInt32();
        return map;
    }

    private static AxmlElement ParseStartElement(
        ReadOnlySpan<byte> chunk,
        ushort headerSize,
        StringPool stringPool,
        uint[] resourceMap,
        Dictionary<string, string> nsUriToPrefix)
    {
        uint lineNumber = 0;
        if (headerSize >= 12)
        {
            var hdrCursor = new BinaryCursor(chunk, 8);
            lineNumber = hdrCursor.ReadUInt32();
        }

        var cursor = new BinaryCursor(chunk, headerSize);
        uint nsIdx = cursor.ReadUInt32();
        uint nameIdx = cursor.ReadUInt32();
        ushort attrStart = cursor.ReadUInt16();
        ushort attrSize = cursor.ReadUInt16();
        ushort attrCount = cursor.ReadUInt16();
        _ = cursor.ReadUInt16(); // idIndex
        _ = cursor.ReadUInt16(); // classIndex
        _ = cursor.ReadUInt16(); // styleIndex

        string? elNs = nsIdx == NullIndex ? null : stringPool.GetOrNull(nsIdx);
        string elName = stringPool.GetOrNull(nameIdx) ?? $"<unknown#{nameIdx}>";

        var element = new AxmlElement
        {
            NamespaceUri = elNs,
            Name = elName,
            LineNumber = lineNumber,
        };

        int attrBase = headerSize + attrStart;
        int stride = attrSize >= 20 ? attrSize : 20;

        for (int i = 0; i < attrCount; i++)
        {
            int attrPos = attrBase + i * stride;
            if (attrPos + 20 > chunk.Length)
                break;

            var attrCursor = new BinaryCursor(chunk, attrPos);
            uint attrNsIdx = attrCursor.ReadUInt32();
            uint attrNameIdx = attrCursor.ReadUInt32();
            uint rawValIdx = attrCursor.ReadUInt32();
            var typedValue = ResValue.Read(ref attrCursor);

            string? attrNs = attrNsIdx == NullIndex ? null : stringPool.GetOrNull(attrNsIdx);
            string? attrPrefix = attrNs != null && nsUriToPrefix.TryGetValue(attrNs, out var p) ? p : null;
            string attrName = stringPool.GetOrNull(attrNameIdx) ?? $"attr_{attrNameIdx}";
            uint? resId = attrNameIdx < (uint)resourceMap.Length ? resourceMap[attrNameIdx] : null;
            string? rawVal = rawValIdx == NullIndex ? null : stringPool.GetOrNull(rawValIdx);

            element.Attributes.Add(new AxmlAttribute
            {
                NamespaceUri = attrNs,
                NamespacePrefix = attrPrefix,
                Name = attrName,
                ResourceId = resId,
                RawValue = rawVal,
                TypedValue = typedValue,
            });
        }

        return element;
    }
}
