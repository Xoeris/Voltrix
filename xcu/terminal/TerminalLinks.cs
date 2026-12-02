using System.Text.RegularExpressions;

namespace Voltrix.Terminal;

/// <summary>Finds the web link under a terminal cell, including links wrapped over several rows.</summary>
internal static partial class TerminalLinks
{
    [GeneratedRegex(@"https?://[^\s""'<>`\u2500-\u259F]+")]
    private static partial Regex Link();

    /// <param name="row">Text of an absolute row, exactly one character per cell.</param>
    public static string? At(Func<int, string> row, int rows, int line, int col)
    {
        // shortcut: no wrap flag in the emulator, so a row filled to its last cell is taken as continuing; OSC 8 labels and
        // links an app hard-wraps with indentation are not joined. Add a per-line wrap flag / OSC 8 cells if that bites.
        static bool Continues(string text) => text.Length > 0 && text[^1] != ' ';
        var first = line;
        while (first > 0 && line - first < 50 && Continues(row(first - 1))) first--;
        var text = new System.Text.StringBuilder();
        var at = -1;
        for (var i = first; i < rows && i - first < 100; i++)
        {
            var current = row(i);
            if (i == line) at = text.Length + col;
            text.Append(current);
            if (!Continues(current)) break;
        }
        foreach (Match match in Link().Matches(text.ToString()))
        {
            var url = match.Value.TrimEnd('.', ',', ';', ':', '!', '?');
            while (url.EndsWith(')') && url.Count(c => c == ')') > url.Count(c => c == '(') || url.EndsWith(']') && !url.Contains('['))
                url = url[..^1];
            if (at >= match.Index && at < match.Index + url.Length) return url;
        }
        return null;
    }
}
