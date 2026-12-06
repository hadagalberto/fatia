using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Fatia.Tests;

// Reference matcher for small test strings. It applies the rule expressions
// from UAX #29 directly to the property sequences preceding each candidate break.
// https://www.unicode.org/reports/tr29/tr29-47.html#Grapheme_Cluster_Boundary_Rules
internal static partial class GraphemeOracle
{
    private static readonly Dictionary<int, Properties> Unicode = ReadProperties();

    internal static IReadOnlyList<int> Boundaries(string source)
    {
        var offsets = new List<int>();
        var graphemes = new char[source.Length];
        var indic = new char[source.Length];
        var emoji = new char[source.Length];
        int offset = 0;
        foreach (var rune in source.EnumerateRunes())
        {
            int index = offsets.Count;
            offsets.Add(offset);
            offset += rune.Utf16SequenceLength;
            var properties = Unicode.GetValueOrDefault(rune.Value);
            graphemes[index] = rune.Value is >= 0xac00 and <= 0xd7a3
                ? ((rune.Value - 0xac00) % 28 == 0 ? 'a' : 'b')
                : properties.Grapheme;
            indic[index] = properties.Indic;
            emoji[index] = (properties.Pictographic, graphemes[index]) switch
            {
                (true, 'e') => 'B',
                (true, _) => 'P',
                (_, 'e' or 'z') => graphemes[index],
                _ => 'o',
            };
        }

        var breaks = new List<int>();
        if (offsets.Count > 0)
        {
            breaks.Add(0);
        }

        for (int i = 1; i < offsets.Count; i++)
        {
            char previous = graphemes[i - 1], current = graphemes[i];
            if (previous == 'r' && current == 'n')
            {
                continue;
            }

            if (previous is 'c' or 'r' or 'n' || current is 'c' or 'r' or 'n' ||
                !(AdjacentNoBreak().IsMatch(graphemes.AsSpan(i - 1, 2)) ||
                  (indic[i] == 'C' && IndicPrefix().IsMatch(indic.AsSpan(0, i))) ||
                  (emoji[i] is 'P' or 'B' && EmojiPrefix().IsMatch(emoji.AsSpan(0, i))) ||
                  (current == 'i' && OddRegionalPrefix().IsMatch(graphemes.AsSpan(0, i)))))
            {
                breaks.Add(offsets[i]);
            }
        }

        breaks.Add(source.Length);
        return breaks;
    }

    [GeneratedRegex(@"\A(?:l[lvab]|[av][vt]|[bt]t|.[ezs]|p.)\z")]
    private static partial Regex AdjacentNoBreak();

    [GeneratedRegex(@"C[EL]*L[EL]*\z")]
    private static partial Regex IndicPrefix();

    [GeneratedRegex(@"[PB][eB]*z\z")]
    private static partial Regex EmojiPrefix();

    [GeneratedRegex(@"(?:\A|[^i])(?:ii)*i\z")]
    private static partial Regex OddRegionalPrefix();

    private static Dictionary<int, Properties> ReadProperties()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "GraphemeProperties.txt");
        var properties = new Dictionary<int, Properties>();
        var graphemeCodes = new Dictionary<string, char>(StringComparer.Ordinal)
        {
            ["CR"] = 'r',
            ["LF"] = 'n',
            ["Control"] = 'c',
            ["Extend"] = 'e',
            ["ZWJ"] = 'z',
            ["Regional_Indicator"] = 'i',
            ["Prepend"] = 'p',
            ["SpacingMark"] = 's',
            ["L"] = 'l',
            ["V"] = 'v',
            ["T"] = 't',
        };
        foreach (string line in File.ReadLines(path).Where(line => line.Length > 0 && line[0] != '#'))
        {
            string[] columns = line.Split(';');
            var codePoints = columns[0].Split("..", StringSplitOptions.None)
                .Select(hex => int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
            foreach (int codePoint in Enumerable.Range(codePoints[0], codePoints[^1] - codePoints[0] + 1))
            {
                var previous = properties.GetValueOrDefault(codePoint);
                properties[codePoint] = columns[1] switch
                {
                    "Extended_Pictographic" => previous with { Pictographic = true },
                    "InCB" => previous with { Indic = columns[2][0] },
                    _ => previous with { Grapheme = graphemeCodes[columns[1]] },
                };
            }
        }

        return properties;
    }

    private readonly record struct Properties(char Grapheme, char Indic, bool Pictographic);
}
