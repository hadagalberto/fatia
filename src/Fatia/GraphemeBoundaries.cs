using System.Globalization;
using System.Text;

namespace Fatia;

internal static class GraphemeBoundaries
{
    private const byte BreakMask = 0x0f;
    private const byte Pictographic = 0x10;
    private const byte IndicMask = 0x60;

    internal static int[] GetStarts(string text)
    {
        // On ASCII, the only pair that can stay together is CR LF.
        if (Ascii.IsValid(text))
        {
            return StringInfo.ParseCombiningCharacters(text);
        }

        var starts = new List<int>();
        var previous = BreakType.Control;
        bool oddRegionalIndicators = false;
        bool pictographicBase = false;
        bool pictographicJoiner = false;
        var indic = Indic.None;
        int offset = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            byte properties = PropertyTable.Values[rune.Value];
            var current = (BreakType)(properties & BreakMask);
            if (rune.Value is >= 0xac00 and <= 0xd7a3)
            {
                current = (rune.Value - 0xac00) % 28 == 0 ? BreakType.LV : BreakType.LVT;
            }

            bool isPictographic = (properties & Pictographic) != 0;
            var currentIndic = (Indic)(properties & IndicMask);
            if (HasBoundary(previous, current,
                indic == Indic.Linker && currentIndic == Indic.Consonant,
                pictographicJoiner && isPictographic, oddRegionalIndicators))
            {
                starts.Add(offset);
            }

            oddRegionalIndicators = current == BreakType.RegionalIndicator && !oddRegionalIndicators;
            pictographicJoiner = current == BreakType.ZWJ && pictographicBase;
            pictographicBase = isPictographic || (current == BreakType.Extend && pictographicBase);
            indic = currentIndic switch
            {
                Indic.Consonant => Indic.Consonant,
                Indic.Linker when indic != Indic.None => Indic.Linker,
                Indic.Extend => indic,
                _ => Indic.None,
            };
            previous = current;
            // Rune enumeration uses one replacement scalar for each malformed code unit.
            offset += rune.Utf16SequenceLength;
        }

        return [.. starts];
    }

    // Extended grapheme cluster rules, in precedence order.
    // https://www.unicode.org/reports/tr29/tr29-47.html#Grapheme_Cluster_Boundary_Rules
    private static bool HasBoundary(BreakType previous, BreakType current, bool indicConjunct, bool emojiSequence,
        bool oddRegionalIndicators)
    {
        if (previous == BreakType.CR && current == BreakType.LF)
        {
            return false; // GB3
        }

        if (previous is BreakType.Control or BreakType.CR or BreakType.LF ||
            current is BreakType.Control or BreakType.CR or BreakType.LF)
        {
            return true; // GB4–5
        }

        if ((previous == BreakType.L && current is BreakType.L or BreakType.V or BreakType.LV or BreakType.LVT) ||
            (previous is BreakType.LV or BreakType.V && current is BreakType.V or BreakType.T) ||
            (previous is BreakType.LVT or BreakType.T && current == BreakType.T))
        {
            return false; // GB6–8
        }

        if (current is BreakType.Extend or BreakType.ZWJ or BreakType.SpacingMark || previous == BreakType.Prepend ||
            indicConjunct || emojiSequence)
        {
            return false; // GB9–9c, GB11
        }

        return current != BreakType.RegionalIndicator || !oddRegionalIndicators; // GB12–13, GB999
    }

    private enum BreakType : byte
    {
        Other, CR, LF, Control, Extend, ZWJ, RegionalIndicator, Prepend, SpacingMark, L, V, T, LV, LVT,
    }

    private enum Indic : byte
    {
        None = 0, Consonant = 0x20, Extend = 0x40, Linker = 0x60,
    }

    private static class PropertyTable
    {
        internal static readonly byte[] Values = Load();

        private static byte[] Load()
        {
            using var reader = new StreamReader(typeof(GraphemeBoundaries).Assembly
                .GetManifestResourceStream("Fatia.AnalysisData.GraphemeProperties.txt")!);
            var result = new byte[0x110000];
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                string[] fields = line.Split(';');
                var range = fields[0].AsSpan();
                int separator = range.IndexOf("..", StringComparison.Ordinal);
                int first = ParseScalar(separator < 0 ? range : range[..separator]);
                int last = separator < 0 ? first : ParseScalar(range[(separator + 2)..]);
                byte properties = fields[1] switch
                {
                    "Extended_Pictographic" => Pictographic,
                    "InCB" => (byte)Enum.Parse<Indic>(fields[2]),
                    "Regional_Indicator" => (byte)BreakType.RegionalIndicator,
                    _ => (byte)Enum.Parse<BreakType>(fields[1]),
                };
                for (int scalar = first; scalar <= last; scalar++)
                {
                    result[scalar] |= properties;
                }
            }

            return result;
        }

        private static int ParseScalar(ReadOnlySpan<char> hex) =>
            int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }
}
