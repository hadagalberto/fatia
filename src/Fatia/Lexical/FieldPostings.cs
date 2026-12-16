namespace Fatia.Lexical;

internal sealed class FieldPostings
{
    private readonly Dictionary<string, IReadOnlyList<AnalyzedToken>> documents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, int[]>> terms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, int>> surfaces = new(StringComparer.Ordinal);
    private readonly SortedSet<string> surfaceVocabulary = new(StringComparer.Ordinal);
    private long totalLength;

    internal int Count => documents.Count;

    internal void Add(string id, IReadOnlyList<AnalyzedToken> tokens)
    {
        documents.Add(id, tokens);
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
        totalLength -= documents[id].Count;
        documents.Remove(id);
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
                    scores[id] = scores.GetValueOrDefault(id) + idf * options.TermWeight(positions.Length, documents[id].Count, averageLength);
                }
            }
            else if (phrase)
            {
                return [];
            }
        }

        if (phrase && query.Count > 1)
        {
            bool contiguous = query[^1].Position - query[0].Position == query.Count - 1;
            int[] prefix = contiguous ? BuildPhrasePrefix(query) : [];
            int[][] occurrences = contiguous ? [] : new int[query.Count][];
            foreach (string id in scores.Keys)
            {
                // .NET permits removing entries during Dictionary enumeration.
                var tokens = documents[id];
                if (tokens.Count < query.Count || (contiguous
                    ? !HasContiguousPhrase(tokens, query, prefix)
                    : !HasGappedPhrase(id, query, occurrences, tokens[^1].Position)))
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
            scores.Add(id, idf * options.TermWeight(frequency, documents[id].Count, averageLength));
        }
    }

    private static int[] BuildPhrasePrefix(IReadOnlyList<AnalyzedToken> query)
    {
        // Knuth-Morris-Pratt. Each entry records the longest proper prefix that
        // is also a suffix, so repetitive near-matches don't rescan prefixes.
        var prefix = new int[query.Count];
        for (int i = 1; i < query.Count; i++)
        {
            prefix[i] = AdvancePhrase(query, prefix, prefix[i - 1], query[i].Term);
        }

        return prefix;
    }

    private static bool HasContiguousPhrase(IReadOnlyList<AnalyzedToken> tokens, IReadOnlyList<AnalyzedToken> query,
        int[] prefix)
    {
        int matched = 0;
        int previous = -1;
        foreach (var token in tokens)
        {
            if (token.Position - 1 != previous)
            {
                matched = 0;
            }

            matched = AdvancePhrase(query, prefix, matched, token.Term);
            if (matched == query.Count)
            {
                return true;
            }

            previous = token.Position;
        }

        return false;
    }

    private static int AdvancePhrase(IReadOnlyList<AnalyzedToken> query, int[] prefix, int matched, string term)
    {
        while (matched > 0 && !string.Equals(term, query[matched].Term, StringComparison.Ordinal))
        {
            matched = prefix[matched - 1];
        }

        return string.Equals(term, query[matched].Term, StringComparison.Ordinal) ? matched + 1 : matched;
    }

    private bool HasGappedPhrase(string id, IReadOnlyList<AnalyzedToken> query, int[][] positions, int lastPosition)
    {
        int anchor = 0;
        for (int i = 0; i < query.Count; i++)
        {
            if (!terms[query[i].Term].TryGetValue(id, out var occurrences))
            {
                return false;
            }

            positions[i] = occurrences;
            if (occurrences.Length < positions[anchor].Length)
            {
                anchor = i;
            }
        }

        // A match must align with an occurrence of every term. Start from the
        // shortest list so a common first term cannot dominate the candidate count.
        int anchorOffset = query[anchor].Position - query[0].Position;
        int lastStart = lastPosition - (query[^1].Position - query[0].Position);
        foreach (int position in positions[anchor])
        {
            int first = position - anchorOffset;
            if (first < 0 || first > lastStart)
            {
                continue;
            }

            int i = 0;
            for (; i < query.Count; i++)
            {
                int delta = query[i].Position - query[0].Position;
                if (i != anchor && Array.BinarySearch(positions[i], first + delta) < 0)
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
