using System.Globalization;
using System.Text.RegularExpressions;

namespace Fatia.Lexical;

// RSLP (Orengo and Huyck, 2001). Rule order, exception semantics and gates follow Apache Lucene.
internal static partial class PortugueseStemmer
{
    private static readonly Dictionary<string, Step> Steps = ReadSteps();

    internal static string Stem(string word)
    {
        word = Steps["Plural"].Apply(word);
        word = Steps["Adverb"].Apply(word);
        word = Steps["Feminine"].Apply(word);
        word = Steps["Augmentative"].Apply(word);
        string noun = Steps["Noun"].Apply(word);
        if (noun.Length != word.Length)
        {
            return noun;
        }

        string verb = Steps["Verb"].Apply(noun);
        return verb.Length != noun.Length ? verb : Steps["Vowel"].Apply(verb);
    }

    private static Dictionary<string, Step> ReadSteps()
    {
        using var reader = UnicodeAnalysis.OpenData("portuguese.rslp");
        var steps = new Dictionary<string, Step>(StringComparer.Ordinal);
        while (ReadRuleLine(reader) is { } header)
        {
            Match step = StepPattern().Match(header);
            var rules = new List<Rule>();
            string line;
            do
            {
                line = ReadRuleLine(reader)!;
                Match rule = RulePattern().Match(line);
                rules.Add(new Rule(rule.Groups[1].Value, ParseNumber(rule.Groups[2]), rule.Groups[3].Value,
                    QuotedStrings(rule.Groups[4].Value)));
            }
            while (line[^1] != ';');

            int min = ParseNumber(step.Groups[2]);
            if (min == 0)
            {
                min = rules.Min(rule => rule.MinStem + rule.Suffix.Length);
            }

            steps.Add(step.Groups[1].Value, new Step(min, step.Groups[3].Value == "1",
                QuotedStrings(step.Groups[4].Value), rules.ToArray()));
        }

        return steps;
    }

    private static int ParseNumber(Group group) => int.Parse(group.Value, CultureInfo.InvariantCulture);

    private static string[] QuotedStrings(string text) =>
        QuotedStringPattern().Matches(text).Select(match => match.Groups[1].Value).ToArray();

    private static string? ReadRuleLine(StreamReader reader)
    {
        while (reader.ReadLine()?.Trim() is { } line)
        {
            if (line.Length > 0 && line[0] != '#')
            {
                return line;
            }
        }

        return null;
    }

    [GeneratedRegex("""^\{\s*"([^"]*)",\s*(\d+),\s*([01]),\s*\{(.*)\},$""", RegexOptions.CultureInvariant)]
    private static partial Regex StepPattern();

    [GeneratedRegex("""^\{\s*"([^"]*)",\s*(\d+)(?:,\s*"([^"]*)"(?:,\s*\{(.*)\})?)?\s*\}""",
        RegexOptions.CultureInvariant)]
    private static partial Regex RulePattern();

    [GeneratedRegex("\"([^\"]*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedStringPattern();

    private sealed record Rule(string Suffix, int MinStem, string Replacement, string[] Exceptions);

    private sealed record Step(int Minimum, bool WholeWordExceptions, string[] Endings, Rule[] Rules)
    {
        internal string Apply(string word)
        {
            if (word.Length < Minimum || (Endings.Length != 0 && !EndsWithOneOf(word, Endings)))
            {
                return word;
            }

            foreach (Rule rule in Rules)
            {
                int stemLength = word.Length - rule.Suffix.Length;
                if (stemLength >= rule.MinStem && word.EndsWith(rule.Suffix, StringComparison.Ordinal))
                {
                    bool excepted = WholeWordExceptions
                        ? rule.Exceptions.Contains(word, StringComparer.Ordinal)
                        : EndsWithOneOf(word, rule.Exceptions);
                    if (!excepted)
                    {
                        return string.Concat(word.AsSpan(0, stemLength), rule.Replacement);
                    }
                }
            }

            return word;
        }
    }

    private static bool EndsWithOneOf(string word, string[] endings)
    {
        foreach (string ending in endings)
        {
            if (word.EndsWith(ending, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
