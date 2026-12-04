using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Fatia.Lexical;

internal static class UnicodeAnalysis
{
    private static readonly FrozenDictionary<int, string> CaseMappings = LoadCaseMappings();

    internal static StreamReader OpenData(string name) =>
        new(typeof(UnicodeAnalysis).Assembly.GetManifestResourceStream("Fatia.AnalysisData." + name)!);

    internal static string NormalizeAndFoldCase(string text)
    {
        if (Ascii.IsValid(text))
        {
            return text.ToLowerInvariant();
        }

        // Rune enumeration replaces lone surrogates. Noncharacters are separators, including
        // U+FFFE, which the platform normalization API may reject.
        var valid = new StringBuilder(text.Length);
        Span<char> buffer = stackalloc char[2];
        foreach (Rune rune in text.EnumerateRunes())
        {
            int scalar = rune.Value;
            Rune safe = (scalar & 0xfffe) == 0xfffe || scalar is >= 0xfdd0 and <= 0xfdef
                ? Rune.ReplacementChar
                : rune;
            valid.Append(buffer[..safe.EncodeToUtf16(buffer)]);
        }

        string normalized = valid.ToString().Normalize(NormalizationForm.FormKC);
        var folded = new StringBuilder(normalized.Length);
        foreach (Rune rune in normalized.EnumerateRunes())
        {
            if (CaseMappings.TryGetValue(rune.Value, out string? mapping))
            {
                folded.Append(mapping);
            }
            else
            {
                folded.Append(buffer[..rune.EncodeToUtf16(buffer)]);
            }
        }

        return folded.ToString().Normalize(NormalizationForm.FormC);
    }

    internal static bool IsMark(UnicodeCategory category) =>
        category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    internal static string FoldAccents(string text)
    {
        if (Ascii.IsValid(text))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        Span<char> buffer = stackalloc char[2];
        foreach (Rune rune in text.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (!IsMark(Rune.GetUnicodeCategory(rune)))
            {
                result.Append(buffer[..rune.EncodeToUtf16(buffer)]);
            }
        }

        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    private static FrozenDictionary<int, string> LoadCaseMappings()
    {
        using var reader = OpenData("CaseFolding.txt");
        var mappings = new Dictionary<int, string>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] columns = line.Split(';', StringSplitOptions.TrimEntries);
            if (columns[1] is "C" or "F")
            {
                var mapping = new StringBuilder();
                foreach (string hex in columns[2].Split(' '))
                {
                    mapping.Append(new Rune(ParseHex(hex)));
                }

                mappings.Add(ParseHex(columns[0]), mapping.ToString());
            }
        }

        return mappings.ToFrozenDictionary();
    }

    private static int ParseHex(string hex) => int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
