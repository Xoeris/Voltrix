using System.Text;
using Xoeris.Raven.Pkg.Resources;

namespace Xoeris.Raven.Pkg.Axml;

public sealed class AxmlAttribute
{
    public string? NamespaceUri { get; init; }
    public string? NamespacePrefix { get; init; }
    public required string Name { get; init; }
    public uint? ResourceId { get; init; }
    public string? RawValue { get; init; }
    public ResValue TypedValue { get; init; }

    public string FormatValue(StringPool stringPool, ArscTable? arsc = null)
    {
        if (TypedValue.DataType == ResValueType.String && !string.IsNullOrEmpty(RawValue))
            return RawValue;
        if (TypedValue.IsReference && arsc != null && arsc.TryResolveDisplayValue(TypedValue.Data, out var resolved))
            return resolved;
        return TypedValue.Format(stringPool, arsc);
    }
}

public sealed class AxmlElement
{
    public string? NamespaceUri { get; init; }
    public required string Name { get; init; }
    public uint LineNumber { get; init; }
    public List<AxmlAttribute> Attributes { get; } = [];
    public List<AxmlElement> Children { get; } = [];
    public List<string> TextNodes { get; } = [];

    public AxmlAttribute? GetAttribute(string name, string? namespaceUri = null)
    {
        foreach (var attr in Attributes)
        {
            if (!string.Equals(attr.Name, name, StringComparison.Ordinal))
                continue;
            if (namespaceUri != null && !string.Equals(attr.NamespaceUri, namespaceUri, StringComparison.Ordinal))
                continue;
            return attr;
        }
        return null;
    }

    public IEnumerable<AxmlElement> Elements(string name) =>
        Children.Where(c => string.Equals(c.Name, name, StringComparison.Ordinal));
}

public sealed class AxmlDocument
{
    public const string AndroidNamespace = "http://schemas.android.com/apk/res/android";

    public required StringPool StringPool { get; init; }
    public required uint[] ResourceMap { get; init; }
    public required IReadOnlyDictionary<string, string> Namespaces { get; init; }
    public AxmlElement? Root { get; init; }

    public string ToXmlString(ArscTable? arsc = null)
    {
        if (Root is null)
            return string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        RenderElement(sb, Root, 0, isRoot: true, arsc);
        return sb.ToString();
    }

    private void RenderElement(StringBuilder sb, AxmlElement el, int indent, bool isRoot, ArscTable? arsc)
    {
        string pad = new(' ', indent * 2);
        sb.Append(pad).Append('<').Append(el.Name);

        if (isRoot)
        {
            foreach (var (uri, prefix) in Namespaces)
                sb.Append($" xmlns:{prefix}=\"{EscapeXml(uri)}\"");
        }

        foreach (var attr in el.Attributes)
        {
            string qname = string.IsNullOrEmpty(attr.NamespacePrefix)
                ? attr.Name
                : $"{attr.NamespacePrefix}:{attr.Name}";
            string val = attr.FormatValue(StringPool, arsc);
            sb.Append($" {qname}=\"{EscapeXml(val)}\"");
        }

        if (el.Children.Count == 0 && el.TextNodes.Count == 0)
        {
            sb.AppendLine(" />");
            return;
        }

        sb.AppendLine(">");
        foreach (var text in el.TextNodes)
            sb.Append(pad).Append("  ").AppendLine(EscapeXml(text));
        foreach (var child in el.Children)
            RenderElement(sb, child, indent + 1, isRoot: false, arsc);
        sb.Append(pad).Append("</").Append(el.Name).AppendLine(">");
    }

    private static string EscapeXml(string s) =>
        s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");
}
