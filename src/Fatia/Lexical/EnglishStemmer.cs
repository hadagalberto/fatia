using System.Buffers;
using System.Collections.Frozen;

namespace Fatia.Lexical;

// Snowball English (Porter2): https://snowballstem.org/algorithms/english/stemmer.html
internal static class EnglishStemmer
{
    private static readonly SearchValues<char> Vowels = SearchValues.Create("aeiouy");

    private static readonly string[] SpecialRegions =
        ["gener", "commun", "arsen", "past", "univers", "later", "emerg", "organ", "inter"];

    private static readonly FrozenDictionary<string, string> Exceptions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["skis"] = "ski",
        ["skies"] = "sky",
        ["idly"] = "idl",
        ["gently"] = "gentl",
        ["ugly"] = "ugli",
        ["early"] = "earli",
        ["only"] = "onli",
        ["singly"] = "singl",
        ["sky"] = "sky",
        ["news"] = "news",
        ["howe"] = "howe",
        ["atlas"] = "atlas",
        ["cosmos"] = "cosmos",
        ["bias"] = "bias",
        ["andes"] = "andes",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly (string Suffix, string Replacement)[] Step2 =
    [
        ("ization", "ize"), ("ational", "ate"), ("fulness", "ful"), ("ousness", "ous"),
        ("iveness", "ive"), ("tional", "tion"), ("biliti", "ble"), ("lessli", "less"),
        ("entli", "ent"), ("ation", "ate"), ("alism", "al"), ("aliti", "al"), ("fulli", "ful"),
        ("ousli", "ous"), ("iviti", "ive"), ("ogist", "og"),
        ("enci", "ence"), ("anci", "ance"), ("abli", "able"), ("izer", "ize"),
        ("ator", "ate"), ("alli", "al"), ("bli", "ble"), ("ogi", "og"), ("li", ""),
    ];

    private static readonly (string Suffix, string Replacement)[] Step3 =
    [
        ("ational", "ate"), ("tional", "tion"), ("alize", "al"), ("icate", "ic"),
        ("iciti", "ic"), ("ative", ""), ("ical", "ic"), ("ness", ""), ("ful", ""),
    ];

    private static readonly (string Suffix, string Replacement)[] Step4 =
    [
        ("ement", ""), ("ance", ""), ("ence", ""), ("able", ""), ("ible", ""),
        ("ment", ""), ("ant", ""), ("ent", ""), ("ism", ""), ("ate", ""), ("iti", ""),
        ("ous", ""), ("ive", ""), ("ize", ""), ("ion", ""), ("al", ""), ("er", ""), ("ic", ""),
    ];

    internal static string Stem(string word)
    {
        if (Exceptions.TryGetValue(word, out string? exception))
        {
            return exception;
        }

        if (word.Length < 3)
        {
            return word;
        }

        word = MarkConsonantYs(word[0] == '\'' ? word[1..] : word);
        int firstRegion = FindFirstRegion(word);
        int secondRegion = FindRegion(word, firstRegion);
        word = ReducePlural(RemovePossessive(word));
        word = ReduceVerb(word, firstRegion);
        if (word.Length > 2 && word[^1] is 'y' or 'Y' && !IsVowel(word[^2]))
        {
            word = word[..^1] + "i";
        }

        word = ReplaceSuffix(word, Step2, 2, firstRegion, secondRegion);
        word = ReplaceSuffix(word, Step3, 3, firstRegion, secondRegion);
        word = ReplaceSuffix(word, Step4, 4, secondRegion, secondRegion);
        word = CleanEnding(word, firstRegion, secondRegion);
        return word.Replace('Y', 'y');
    }

    private static string MarkConsonantYs(string word)
    {
        if (!word.Contains('y'))
        {
            return word;
        }

        char[] letters = word.ToCharArray();
        for (int i = 0; i < letters.Length; i++)
        {
            if (letters[i] == 'y' && (i == 0 || IsVowel(letters[i - 1])))
            {
                letters[i] = 'Y';
            }
        }

        return new string(letters);
    }

    private static int FindFirstRegion(string word)
    {
        foreach (string prefix in SpecialRegions)
        {
            if (word.StartsWith(prefix, StringComparison.Ordinal))
            {
                return prefix.Length;
            }
        }

        return FindRegion(word, 0);
    }

    private static int FindRegion(string word, int start)
    {
        for (int i = start + 1; i < word.Length; i++)
        {
            if (IsVowel(word[i - 1]) && !IsVowel(word[i]))
            {
                return i + 1;
            }
        }

        return word.Length;
    }

    private static string RemovePossessive(string word)
    {
        if (word.EndsWith("'s'", StringComparison.Ordinal))
        {
            return word[..^3];
        }

        if (word.EndsWith("'s", StringComparison.Ordinal))
        {
            return word[..^2];
        }

        return word.EndsWith('\'') ? word[..^1] : word;
    }

    private static string ReducePlural(string word)
    {
        if (word.EndsWith("sses", StringComparison.Ordinal))
        {
            return word[..^2];
        }

        if (word.EndsWith("ied", StringComparison.Ordinal) || word.EndsWith("ies", StringComparison.Ordinal))
        {
            return word.Length > 4 ? word[..^2] : word[..^1];
        }

        return word.Length > 2 && word.EndsWith('s') && word[^2] is not ('s' or 'u') && HasVowel(word.AsSpan(..^2))
            ? word[..^1]
            : word;
    }

    private static string ReduceVerb(string word, int firstRegion)
    {
        int suffixLength = VerbSuffixLength(word, out bool isEed);
        if (suffixLength == 0)
        {
            return word;
        }

        int end = word.Length - suffixLength;
        ReadOnlySpan<char> root = word.AsSpan(0, end);
        if (isEed)
        {
            return end < firstRegion || root is "proc" or "exc" or "succ" ? word : word[..end] + "ee";
        }

        if (suffixLength == 3)
        {
            if (root is "inn" or "out" or "cann" or "herr" or "earr" or "even")
            {
                return word;
            }

            if (end == 2 && root[1] == 'y' && !IsVowel(root[0]))
            {
                return word[..1] + "ie";
            }
        }

        if (!HasVowel(root))
        {
            return word;
        }

        if (root.EndsWith("at", StringComparison.Ordinal) || root.EndsWith("bl", StringComparison.Ordinal)
            || root.EndsWith("iz", StringComparison.Ordinal) || (end == firstRegion && EndsWithShortSyllable(root)))
        {
            return word[..end] + "e";
        }

        if (end >= 2 && root[^1] == root[^2] && "bdfgmnprt".Contains(root[^1])
            && !(end == 3 && "aeo".Contains(root[0])))
        {
            end--;
        }

        return word[..end];
    }

    private static int VerbSuffixLength(string word, out bool isEed)
    {
        isEed = true;
        if (word.EndsWith("eedly", StringComparison.Ordinal))
        {
            return 5;
        }

        if (word.EndsWith("eed", StringComparison.Ordinal))
        {
            return 3;
        }

        isEed = false;
        if (word.EndsWith("ingly", StringComparison.Ordinal))
        {
            return 5;
        }

        if (word.EndsWith("edly", StringComparison.Ordinal))
        {
            return 4;
        }

        if (word.EndsWith("ing", StringComparison.Ordinal))
        {
            return 3;
        }

        return word.EndsWith("ed", StringComparison.Ordinal) ? 2 : 0;
    }

    private static string ReplaceSuffix(string word, (string Suffix, string Replacement)[] rules, int step, int region, int secondRegion)
    {
        foreach ((string suffix, string replacement) in rules)
        {
            if (!word.EndsWith(suffix, StringComparison.Ordinal))
            {
                continue;
            }

            int start = word.Length - suffix.Length;
            if (start < region)
            {
                break;
            }

            char before = start > 0 ? word[start - 1] : '\0';
            bool allowed = (step, suffix) switch
            {
                (2, "ogi") => before == 'l',
                (2, "li") => "cdeghkmnrt".Contains(before),
                (3, "ative") => start >= secondRegion,
                (4, "ion") => before is 's' or 't',
                _ => true,
            };
            return allowed ? word[..start] + replacement : word;
        }

        return word;
    }

    private static string CleanEnding(string word, int firstRegion, int secondRegion)
    {
        int end = word.Length - 1;
        if (word.EndsWith('e') && (end >= secondRegion
            || (end >= firstRegion && !EndsWithShortSyllable(word.AsSpan(0, end)))))
        {
            return word[..end];
        }

        return end >= secondRegion && word.EndsWith("ll", StringComparison.Ordinal) ? word[..end] : word;
    }

    private static bool IsVowel(char letter) => "aeiouy".Contains(letter);

    private static bool HasVowel(ReadOnlySpan<char> letters) => letters.ContainsAny(Vowels);

    private static bool EndsWithShortSyllable(ReadOnlySpan<char> word) =>
        (word.Length >= 3 && !IsVowel(word[^3]) && IsVowel(word[^2]) && !"aeiouywxY".Contains(word[^1]))
        || (word.Length == 2 && IsVowel(word[0]) && !IsVowel(word[1]))
        || word.EndsWith("past", StringComparison.Ordinal);
}
