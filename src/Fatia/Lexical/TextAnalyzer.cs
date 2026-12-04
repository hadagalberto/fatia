using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Fatia.Lexical;

public sealed class TextAnalyzer
{
    private readonly FrozenSet<string>? stopWords;

    public TextAnalyzer(
        AnalysisLanguage language = AnalysisLanguage.None, bool foldAccents = true, bool removeStopWords = true, bool stem = true)
    {
        if (!Enum.IsDefined(language))
        {
            throw new ArgumentOutOfRangeException(nameof(language));
        }

        Language = language;
        FoldAccents = foldAccents;
        RemoveStopWords = removeStopWords;
        Stem = stem;
        if (removeStopWords)
        {
            stopWords = language switch
            {
                AnalysisLanguage.English => StopWords.English,
                AnalysisLanguage.Portuguese => foldAccents ? StopWords.PortugueseFolded : StopWords.Portuguese,
                _ => null,
            };
        }
    }

    public AnalysisLanguage Language { get; }

    public bool FoldAccents { get; }

    public bool RemoveStopWords { get; }

    public bool Stem { get; }

    public IReadOnlyList<AnalyzedToken> Analyze(string text)
    {
        var tokens = new List<AnalyzedToken>();
        int position = 0;
        foreach (string word in Words(text))
        {
            string surface = FoldAccents ? UnicodeAnalysis.FoldAccents(word) : word;
            if (stopWords?.Contains(surface) != true)
            {
                string term = Stem ? StemWord(word, surface) : surface;
                tokens.Add(new AnalyzedToken(term, surface, position));
            }

            position++;
        }

        return tokens.AsReadOnly();
    }

    internal string? AnalyzePrefix(string text)
    {
        using var words = Words(text).GetEnumerator();
        if (!words.MoveNext())
        {
            return null;
        }

        string word = words.Current;
        if (words.MoveNext())
        {
            throw new ArgumentException("A prefix query must contain a single word.", nameof(text));
        }

        return FoldAccents ? UnicodeAnalysis.FoldAccents(word) : word;
    }

    private string StemWord(string word, string surface) => Language switch
    {
        AnalysisLanguage.English => EnglishStemmer.Stem(surface),
        AnalysisLanguage.Portuguese => FoldAccents
            ? UnicodeAnalysis.FoldAccents(PortugueseStemmer.Stem(word))
            : PortugueseStemmer.Stem(word),
        _ => surface,
    };

    private static IEnumerable<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string normalized = UnicodeAnalysis.NormalizeAndFoldCase(text).Replace('’', '\'');
        int start = -1;
        for (int offset = 0; offset < normalized.Length;)
        {
            Rune rune = Rune.GetRuneAt(normalized, offset);
            int next = offset + rune.Utf16SequenceLength;
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (IsWordBase(rune))
            {
                if (start < 0)
                {
                    start = offset;
                }
            }
            else if (start >= 0 && !ContinuesWord(normalized, next, rune, category))
            {
                yield return normalized[start..offset];
                start = -1;
            }

            offset = next;
        }

        if (start >= 0)
        {
            yield return normalized[start..];
        }
    }

    private static bool IsWordBase(Rune rune) => Rune.IsLetterOrDigit(rune)
        || Rune.GetUnicodeCategory(rune) is UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;

    private static bool ContinuesWord(string text, int next, Rune rune, UnicodeCategory category) =>
        UnicodeAnalysis.IsMark(category) || category == UnicodeCategory.ConnectorPunctuation
        || (rune.Value == '\'' && next < text.Length && IsWordBase(Rune.GetRuneAt(text, next)));

    private static class StopWords
    {
        // The list used by Lucene 4.8 EnglishAnalyzer.
        internal static readonly FrozenSet<string> English =
            ("a an and are as at be but by for if in into is it no not of on or such that the their then there these they this to was will with")
            .Split(' ').ToFrozenSet(StringComparer.Ordinal);

        internal static readonly FrozenSet<string> Portuguese = LoadPortuguese();

        internal static readonly FrozenSet<string> PortugueseFolded = Portuguese
            .Select(UnicodeAnalysis.FoldAccents).ToFrozenSet(StringComparer.Ordinal);

        private static FrozenSet<string> LoadPortuguese()
        {
            using var reader = UnicodeAnalysis.OpenData("portuguese-stop.txt");
            var words = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                string word = line.Split('|', 2)[0].Trim();
                if (word.Length > 0)
                {
                    words.Add(word);
                }
            }

            return words.ToFrozenSet(StringComparer.Ordinal);
        }
    }
}
