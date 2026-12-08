using System.Text.RegularExpressions;

namespace Voltrix.Showcaser;

/// <summary>Where each scene starts and ends, for rendering them to separate files (--splits).</summary>
internal sealed partial class Film
{
    public (string Name, float Start, float End)[] Segments()
    {
        var parts = new List<(string, float, float)>();
        if (Program.V2)
        {
            // V2 is one continuous shot with its own scene table, entered V2Skip seconds in.
            for (var i = 0; i < Scenes.Length; i++)
            {
                var start = Math.Max(0, BarTime(Scenes[i].Bar) - V2Skip);
                var end = i + 1 < Scenes.Length ? BarTime(Scenes[i + 1].Bar) - V2Skip : Duration;
                if (end > start) parts.Add((Scenes[i].Label, start, end));
            }
        }
        else
        {
            var at = 0f;
            for (var i = 0; i < _shots.Length; i++)
            {
                var method = _shots[i].Draw.Method.Name;
                var name = Program.V3 ? $"{_numbers[i]:00} {_chosen[i].Topic} {_chosen[i].Letter} {_chosen[i].Name}"
                    : method.StartsWith('<') ? "Scene" : method;
                parts.Add((name, at, at + _shots[i].Length));
                at += _shots[i].Length;
            }
        }
        return parts.Select((p, i) => ($"{i + 1:00}-{Regex.Replace(p.Item1, "[^A-Za-z0-9]+", "-").Trim('-')}", p.Item2, p.Item3)).ToArray();
    }
}
