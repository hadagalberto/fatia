namespace Fatia;

/// <summary>Groups English or Portuguese sentences using punctuation, abbreviations and list markers.</summary>
public sealed class SentenceChunker : IChunker
{
    // Titles and other abbreviations that usually precede a capitalized word. A period followed by
    // a lowercase word or by a number after an alphabetic word is handled by general rules, so
    // "Inc.", "etc.", "Fig. 3" and "No. 7" need no entry here and can still end a sentence.
    private static readonly string[] EnglishAbbreviations =
        ["mr", "mrs", "ms", "dr", "prof", "st", "rev", "gen", "col", "capt", "lt", "sgt", "gov", "sen", "rep", "hon",
         "e.g", "i.e", "vs"];
    private static readonly string[] PortugueseAbbreviations =
        ["sr", "sra", "srta", "dr", "dra", "prof", "profa", "av", "pe", "gen", "cel", "ten", "sto", "sta",
         "exmo", "exma", "ilmo", "ilma", "art", "pág", "cap", "n", "nº", "n.º", "ex"];
    private readonly string[] abbreviations;

    public SentenceChunker(SentenceLanguage language)
    {
        abbreviations = language switch
        {
            SentenceLanguage.English => EnglishAbbreviations,
            SentenceLanguage.Portuguese => PortugueseAbbreviations,
            _ => throw new ArgumentOutOfRangeException(nameof(language)),
        };
    }

    /// <summary>Returns exclusive UTF-16 sentence ends, including following whitespace and the final source offset.</summary>
    public IReadOnlyList<int> GetSentenceEndOffsets(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var ends = new List<int>();
        int index = 0;
        while (index < text.Length)
        {
            char current = text[index];
            if (char.IsWhiteSpace(current))
            {
                int next = SkipWhitespace(text, index, out int newlines);
                if (next < text.Length && (newlines >= 2 || (newlines == 1 && IsListMarker(text.AsSpan(next)))) &&
                    (ends.Count == 0 ? index > 0 : index > ends[^1]))
                {
                    ends.Add(next);
                }

                index = next;
                continue;
            }

            if (!IsTerminal(current))
            {
                index++;
                continue;
            }

            int stop = index + 1;
            while (stop < text.Length && (IsTerminal(text[stop]) || IsClosing(text[stop])))
            {
                stop++;
            }

            if (stop < text.Length && char.IsWhiteSpace(text[stop]))
            {
                int next = SkipWhitespace(text, stop, out int newlines);
                if (next < text.Length &&
                    (newlines >= 2 || (newlines == 1 && IsListMarker(text.AsSpan(next))) ||
                     StopsSentence(text, index, stop, next)))
                {
                    ends.Add(next);
                    stop = next;
                }
            }

            index = stop;
        }

        if (text.Length > 0)
        {
            ends.Add(text.Length);
        }

        return ends.AsReadOnly();
    }

    public IReadOnlyList<Chunk> Split(string text, ChunkOptions options)
    {
        var writer = new ChunkWriter(text, options);
        foreach (int end in GetSentenceEndOffsets(text))
        {
            writer.AddUnit(end);
        }

        return writer.Finish();
    }

    private bool StopsSentence(string text, int mark, int stop, int next)
    {
        var source = text.AsSpan();
        var following = source[next..].TrimStart("\"'“‘(«");
        bool followedByLower = !following.IsEmpty && char.IsLower(following[0]);
        if (source[mark] == '…' || (source[mark] == '.' && mark + 1 < stop && source[mark + 1] == '.'))
        {
            return !followedByLower;
        }

        if (source[mark] != '.')
        {
            return !IsClosing(source[stop - 1]) || !followedByLower;
        }

        int start = mark;
        while (start > 0 && (char.IsLetterOrDigit(source[start - 1]) || source[start - 1] == '.'))
        {
            start--;
        }

        var word = source[start..mark];
        // A sentence rarely starts with a lowercase word, so "p.m. today", "Ph.D. in" and
        // "Ltda. abriu" continue. An alphabetic word followed by a number is a reference
        // such as "Fig. 3", "vol. 2" or "No. 7".
        return !followedByLower &&
            !(!following.IsEmpty && char.IsAsciiDigit(following[0]) && IsAlphabetic(word)) &&
            !IsNumberedMarker(source, start, word) &&
            !ContainsAbbreviation(abbreviations, word) &&
            !IsDottedInitialism(word);
    }

    private static bool IsAlphabetic(ReadOnlySpan<char> word)
    {
        if (word.IsEmpty)
        {
            return false;
        }

        foreach (char character in word)
        {
            if (!char.IsLetter(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsAbbreviation(string[] abbreviations, ReadOnlySpan<char> word)
    {
        foreach (string abbreviation in abbreviations)
        {
            if (word.Equals(abbreviation, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDottedInitialism(ReadOnlySpan<char> word)
    {
        if (word.Length < 3 || word.Length % 2 == 0)
        {
            return false;
        }

        for (int i = 0; i < word.Length; i++)
        {
            if (i % 2 == 0 ? !char.IsAsciiLetterUpper(word[i]) : word[i] != '.')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNumberedMarker(ReadOnlySpan<char> source, int start, ReadOnlySpan<char> word)
    {
        if (word.IsEmpty || ReadDigits(word) != word.Length)
        {
            return false;
        }

        while (start > 0 && source[start - 1] is ' ' or '\t')
        {
            start--;
        }

        return start == 0 || source[start - 1] is '\r' or '\n';
    }

    private static bool IsListMarker(ReadOnlySpan<char> text)
    {
        int marker = text[0] is '-' or '+' or '*' or '•' ? 0 : ReadDigits(text);
        return marker + 1 < text.Length && char.IsWhiteSpace(text[marker + 1]) &&
            (marker == 0 ? text[0] is '-' or '+' or '*' or '•' : text[marker] is '.' or ')');
    }

    private static int ReadDigits(ReadOnlySpan<char> text)
    {
        int index = 0;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
        {
            index++;
        }

        return index;
    }

    private static int SkipWhitespace(string text, int index, out int newlines)
    {
        newlines = 0;
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            if (text[index] == '\r' || (text[index] == '\n' && (index == 0 || text[index - 1] != '\r')))
            {
                newlines++;
            }

            index++;
        }

        return index;
    }

    private static bool IsTerminal(char character) => character is '.' or '?' or '!' or '…';
    private static bool IsClosing(char character) => character is '"' or '\'' or '”' or '’' or '»' or ')' or ']' or '}';
}
