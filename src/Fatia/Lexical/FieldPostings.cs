namespace Fatia.Lexical;

internal sealed class FieldPostings
{
    private readonly Dictionary<string, int> lengths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, int[]>> terms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, int>> surfaces = new(StringComparer.Ordinal);
    private readonly SortedSet<string> surfaceVocabulary = new(StringComparer.Ordinal);
    private long totalLength;

    internal int Count => lengths.Count;

    internal void Add(string id, IReadOnlyList<AnalyzedToken> tokens)
    {
        lengths.Add(id, tokens.Count);
        totalLength += tokens.Count;

        foreach (var group in tokens.GroupBy(token => token.Term, StringComparer.Ordinal))
        {
            GetPostings(terms, group.Key).Add(id, group.Select(token => token.Position).ToArray());
        }

        foreach (var group in tokens.GroupBy(token => token.Surface, StringComparer.Ordinal))
        {
            if (!surfaces.TryGetValue(group.Key, out var postings))
            {
                postings = GetPostings(surfaces, group.Key);
                surfaceVocabulary.Add(group.Key);
            }

            postings.Add(id, group.Count());
        }
    }

    internal void Remove(string id, IReadOnlyList<AnalyzedToken> tokens)
    {
        totalLength -= lengths[id];
        lengths.Remove(id);
        foreach (string term in tokens.Select(token => token.Term).Distinct(StringComparer.Ordinal))
        {
            RemovePosting(terms, term, id);
        }

        foreach (string surface in tokens.Select(token => token.Surface).Distinct(StringComparer.Ordinal))
        {
            if (RemovePosting(surfaces, surface, id))
            {
                surfaceVocabulary.Remove(surface);
            }
        }
    }

    internal Dictionary<string, double> ScorePrefix(string prefix, Bm25Options options)
    {
        var frequencies = new Dictionary<string, int>(StringComparer.Ordinal);
        // A token cannot begin with or contain U+FFFF, so this covers its entire ordinal prefix range.
        foreach (string surface in surfaceVocabulary.GetViewBetween(prefix, prefix + '\uffff'))
        {
            foreach ((string id, int count) in surfaces[surface])
            {
                frequencies[id] = frequencies.GetValueOrDefault(id) + count;
            }
        }

        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        Accumulate(scores, frequencies, frequencies.Count, options);
        return scores;
    }

    internal Dictionary<string, double> ScoreTerms(IReadOnlyList<AnalyzedToken> query, bool phrase, Bm25Options options)
    {
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string term in query.Select(token => token.Term).Distinct(StringComparer.Ordinal))
        {
            if (terms.TryGetValue(term, out var postings))
            {
                double idf = options.InverseFrequency(Count, postings.Count);
                double averageLength = (double)totalLength / Count;
                foreach ((string id, int[] positions) in postings)
                {
                    scores[id] = scores.GetValueOrDefault(id) + idf * options.TermWeight(positions.Length, lengths[id], averageLength);
                }
            }
            else if (phrase)
            {
                return [];
            }
        }

        if (phrase && query.Count > 1)
        {
            foreach (string id in scores.Keys)
            {
                // .NET permits removing entries during Dictionary enumeration.
                if (!HasPhrase(id, query))
                {
                    scores.Remove(id);
                }
            }
        }

        return scores;
    }

    private void Accumulate(Dictionary<string, double> scores, Dictionary<string, int> frequencies, int df, Bm25Options options)
    {
        if (df == 0)
        {
            return;
        }

        double averageLength = (double)totalLength / Count;
        double idf = options.InverseFrequency(Count, df);
        foreach ((string id, int frequency) in frequencies)
        {
            scores.Add(id, idf * options.TermWeight(frequency, lengths[id], averageLength));
        }
    }

    private bool HasPhrase(string id, IReadOnlyList<AnalyzedToken> query)
    {
        var positions = new int[query.Count][];
        for (int i = 0; i < query.Count; i++)
        {
            if (!terms[query[i].Term].TryGetValue(id, out var occurrences))
            {
                return false;
            }

            positions[i] = occurrences;
        }

        foreach (int first in positions[0])
        {
            int i = 1;
            for (; i < query.Count; i++)
            {
                int delta = query[i].Position - query[0].Position;
                if (first > int.MaxValue - delta || Array.BinarySearch(positions[i], first + delta) < 0)
                {
                    break;
                }
            }

            if (i == query.Count)
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, T> GetPostings<T>(Dictionary<string, Dictionary<string, T>> vocabulary, string word)
    {
        if (!vocabulary.TryGetValue(word, out var postings))
        {
            postings = new Dictionary<string, T>(StringComparer.Ordinal);
            vocabulary.Add(word, postings);
        }

        return postings;
    }

    private static bool RemovePosting<T>(Dictionary<string, Dictionary<string, T>> vocabulary, string word, string id)
    {
        var postings = vocabulary[word];
        postings.Remove(id);
        return postings.Count == 0 && vocabulary.Remove(word);
    }
}
