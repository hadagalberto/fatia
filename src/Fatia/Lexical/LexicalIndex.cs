using System.Text;

namespace Fatia.Lexical;

public sealed partial class LexicalIndex
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Lock gate = new();
    private readonly Dictionary<string, double> boosts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IndexedDocument> documents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FieldPostings> fields = new(StringComparer.Ordinal);

    public LexicalIndex(TextAnalyzer? analyzer = null, IReadOnlyDictionary<string, double>? fieldBoosts = null)
    {
        Analyzer = analyzer ?? new TextAnalyzer();
        if (fieldBoosts is not null)
        {
            foreach ((string field, double boost) in fieldBoosts)
            {
                ValidateKey(field, nameof(fieldBoosts));
                Bm25Options.ValidateNonnegative(boost, nameof(fieldBoosts));
                boosts.Add(field, boost);
            }
        }
    }

    public TextAnalyzer Analyzer { get; }

    public int Count
    {
        get
        {
            lock (gate)
            {
                return documents.Count;
            }
        }
    }

    public void Add(string id, IReadOnlyDictionary<string, string> fields, IReadOnlyDictionary<string, string>? metadata = null)
    {
        var document = AnalyzeDocument(id, fields, metadata);
        lock (gate)
        {
            if (documents.ContainsKey(id))
            {
                throw new ArgumentException("The document identifier already exists.", nameof(id));
            }

            AddDocument(id, document);
        }
    }

    public bool Update(string id, IReadOnlyDictionary<string, string> fields, IReadOnlyDictionary<string, string>? metadata = null)
    {
        var replacement = AnalyzeDocument(id, fields, metadata);
        lock (gate)
        {
            if (!RemoveDocument(id))
            {
                return false;
            }

            AddDocument(id, replacement);
            return true;
        }
    }

    public bool Delete(string id)
    {
        ValidateKey(id, nameof(id));
        lock (gate)
        {
            return RemoveDocument(id);
        }
    }

    public IReadOnlyList<LexicalHit> Search(
        string text, int limit = 10, LexicalMatch match = LexicalMatch.Terms, string? field = null,
        IReadOnlyDictionary<string, string>? filter = null, Bm25Options? scoring = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (!Enum.IsDefined(match))
        {
            throw new ArgumentOutOfRangeException(nameof(match));
        }

        if (field is not null)
        {
            ValidateKey(field, nameof(field));
        }

        var constraints = CopyMetadata(filter, nameof(filter));
        string? prefix = match == LexicalMatch.Prefix ? Analyzer.AnalyzePrefix(text) : null;
        IReadOnlyList<AnalyzedToken> tokens = match == LexicalMatch.Prefix ? [] : Analyzer.Analyze(text);
        if (prefix is null && tokens.Count == 0)
        {
            return [];
        }

        scoring ??= Bm25Options.Default;
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        lock (gate)
        {
            if (field is not null)
            {
                if (fields.TryGetValue(field, out FieldPostings? postings))
                {
                    ScoreField(field, postings);
                }
            }
            else
            {
                foreach ((string name, FieldPostings postings) in fields.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    ScoreField(name, postings);
                }
            }
        }

        return scores.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(limit).Select(pair => new LexicalHit(pair.Key, pair.Value)).ToArray();

        void ScoreField(string name, FieldPostings postings)
        {
            double boost = boosts.GetValueOrDefault(name, 1);
            if (boost == 0)
            {
                return;
            }

            var fieldScores = prefix is not null
                ? postings.ScorePrefix(prefix, scoring)
                : postings.ScoreTerms(tokens, match == LexicalMatch.Phrase, scoring);
            foreach ((string id, double score) in fieldScores)
            {
                if (Matches(documents[id].Metadata, constraints))
                {
                    double total = scores.GetValueOrDefault(id) + (boost * score);
                    if (!double.IsFinite(total))
                    {
                        throw new OverflowException("The lexical score exceeds the range of a double.");
                    }

                    scores[id] = total;
                }
            }
        }
    }

    private IndexedDocument AnalyzeDocument(string id, IReadOnlyDictionary<string, string> textFields,
        IReadOnlyDictionary<string, string>? metadata)
    {
        ValidateKey(id, nameof(id));
        ArgumentNullException.ThrowIfNull(textFields);
        var indexedFields = new Dictionary<string, IReadOnlyList<AnalyzedToken>>(StringComparer.Ordinal);
        foreach ((string name, string text) in textFields)
        {
            ValidateKey(name, nameof(textFields));
            if (text is null)
            {
                throw new ArgumentException("Field text cannot be null.", nameof(textFields));
            }

            var tokens = Analyzer.Analyze(text);
            if (tokens.Count != 0)
            {
                indexedFields.Add(name, tokens);
            }
        }

        return new IndexedDocument(indexedFields, CopyMetadata(metadata, nameof(metadata)));
    }

    private void AddDocument(string id, IndexedDocument document)
    {
        documents.Add(id, document);
        foreach ((string field, var tokens) in document.Fields)
        {
            if (!fields.TryGetValue(field, out FieldPostings? postings))
            {
                postings = new FieldPostings();
                fields.Add(field, postings);
            }

            postings.Add(id, tokens);
        }
    }

    private bool RemoveDocument(string id)
    {
        if (!documents.Remove(id, out IndexedDocument? document))
        {
            return false;
        }

        foreach ((string name, var tokens) in document.Fields)
        {
            var postings = fields[name];
            postings.Remove(id, tokens);
            if (postings.Count == 0)
            {
                fields.Remove(name);
            }
        }

        return true;
    }

    private static bool Matches(Dictionary<string, string> metadata, Dictionary<string, string> constraints)
    {
        foreach ((string key, string value) in constraints)
        {
            if (!metadata.TryGetValue(key, out string? actual) || !string.Equals(actual, value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static Dictionary<string, string> CopyMetadata(IReadOnlyDictionary<string, string>? source, string parameter)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source is not null)
        {
            foreach ((string key, string value) in source)
            {
                ValidateKey(key, parameter);
                if (value is null)
                {
                    throw new ArgumentException("Metadata values cannot be null.", parameter);
                }

                ValidateUnicode(value, parameter);
                result.Add(key, value);
            }
        }

        return result;
    }

    private static void ValidateKey(string key, string parameter)
    {
        ArgumentException.ThrowIfNullOrEmpty(key, parameter);
        ValidateUnicode(key, parameter);
    }

    private static void ValidateUnicode(string value, string parameter)
    {
        try
        {
            StrictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException("Identifiers, names and metadata must contain well-formed UTF-16.", parameter, exception);
        }
    }

    private sealed record IndexedDocument(
        Dictionary<string, IReadOnlyList<AnalyzedToken>> Fields, Dictionary<string, string> Metadata);
}
