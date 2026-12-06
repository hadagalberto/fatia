using Fatia.Lexical;

namespace Fatia.Tests;

public sealed class LexicalIndexTests
{
    [Fact]
    public void RejectsOverflowWhenAddingBoostedFieldScores()
    {
        // Lucene BM25 at b=0, k1=1, tf=1 gives ln(2) in each field (N=2, df=1).
        // https://lucenenet.apache.org/docs/4.8.0-beta00018/api/core/Lucene.Net.Search.Similarities.BM25Similarity.html
        // A single boosted contribution remains finite, but adding both exceeds double.MaxValue.
        var index = new LexicalIndex(fieldBoosts: new Dictionary<string, double>
        {
            ["title"] = double.MaxValue,
            ["body"] = double.MaxValue,
        });
        index.Add("a", new Dictionary<string, string> { ["title"] = "quartz", ["body"] = "quartz" });
        index.Add("b", new Dictionary<string, string> { ["title"] = "slate", ["body"] = "slate" });
        var scoring = new Bm25Options(k1: 1, b: 0);
        Assert.Equal(double.MaxValue * Math.Log(2), Assert.Single(index.Search("quartz", field: "body", scoring: scoring)).Score);
        Assert.Throws<OverflowException>(() => index.Search("quartz", scoring: scoring));
    }

    [Fact]
    public void RejectsNullMetadataWithoutReplacingExistingDocument()
    {
        // Null metadata values violate the index contract. A rejected update
        // leaves the old document searchable, while a rejected filter cannot match it.
        var index = new LexicalIndex();
        index.Add("a", Text("quartz"), new Dictionary<string, string> { ["tag"] = "stone" });
        var invalid = new Dictionary<string, string> { ["tag"] = null! };
        Assert.Throws<ArgumentException>(() => index.Update("a", Text("slate"), invalid));
        Assert.Throws<ArgumentException>(() => index.Search("quartz", filter: invalid));
        Assert.Empty(index.Search("slate"));
        Assert.Equal("a", Assert.Single(index.Search("quartz", filter: new Dictionary<string, string> { ["tag"] = "stone" })).Id);
    }

    [Fact]
    public void LongPhraseDoesNotAllocateAQuerySizedArrayForEachCandidate()
    {
        // Only the complete ordered sequence can match. The decoys contain
        // the final term so they are lexical candidates but too short for the phrase.
        const string field = "body";
        string query = string.Concat(Enumerable.Repeat("quartz ", 6_000)) + "slate";
        var index = new LexicalIndex();
        index.Add("match", new Dictionary<string, string> { [field] = query });
        for (int i = 0; i < 96; i++)
        {
            index.Add(FormattableString.Invariant($"decoy-{i}"), new Dictionary<string, string> { [field] = "slate" });
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        var hits = index.Search(query, match: LexicalMatch.Phrase);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal("match", Assert.Single(hits).Id);
        Assert.InRange(allocated, 0, 2 * 1024 * 1024);
    }

    [Fact]
    public void RepeatedTermNearMatchesDoNotHideAnExactPhrase()
    {
        // An occurrence needs exactly N consecutive quartz tokens followed by
        // slate. In the decoy, slate precedes all the quartz tokens.
        bool timePerformance = Environment.GetEnvironmentVariable("FATIA_ASSERT_PERFORMANCE") == "1";
        int count = timePerformance ? 24_000 : 192;
        string repeated = string.Concat(Enumerable.Repeat("quartz ", count));
        string query = repeated + "slate";
        var index = new LexicalIndex();
        index.Add("decoy", new Dictionary<string, string> { ["body"] = "slate " + repeated + repeated });
        index.Add("match", new Dictionary<string, string> { ["body"] = "quartz " + query });
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("match", Assert.Single(index.Search(query, match: LexicalMatch.Phrase)).Id);
        if (timePerformance)
        {
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(2), $"Phrase lookup took {started.Elapsed}.");
        }
    }

    [Fact]
    public void RareGappedPhraseTermDoesNotRequireTestingEveryCommonTermPosition()
    {
        // The stop word creates a gap of one token, which can be occupied by
        // an indexed word. The only possible offset aligns the two slate tokens.
        bool timePerformance = Environment.GetEnvironmentVariable("FATIA_ASSERT_PERFORMANCE") == "1";
        int count = timePerformance ? 12_000 : 96;
        string query = string.Concat(Enumerable.Repeat("quartz the ", count)) + "slate";
        string repeated = string.Concat(Enumerable.Repeat("quartz feldspar ", count));
        var index = new LexicalIndex(new TextAnalyzer(AnalysisLanguage.English, stem: false));
        index.Add("decoy", Text("slate " + repeated + repeated));
        index.Add("match", Text("granite " + repeated + "slate"));
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("match", Assert.Single(index.Search(query, match: LexicalMatch.Phrase)).Id);
        if (timePerformance)
        {
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(2), $"Gapped phrase lookup took {started.Elapsed}.");
        }
    }

    [Fact]
    public void PhraseMatchesASeededDirectPositionOracle()
    {
        string[] vocabulary = ["slate", "quartz", "granite", "the"];
        var random = new Random(53781);
        string[][] documents = Enumerable.Range(0, 20).Select(_ => Draw(18)).ToArray();
        var index = new LexicalIndex(new TextAnalyzer(AnalysisLanguage.English, stem: false));
        for (int id = 0; id < documents.Length; id++)
        {
            index.Add(Id(id), Text(string.Join(' ', documents[id])));
        }

        for (int trial = 0; trial < 80; trial++)
        {
            string[] query = trial % 2 == 0 ? Draw(random.Next(1, 8)) : documents[trial % documents.Length][3..8];
            // "the" imposes no lexical constraint. For every possible alignment, compare each
            // other word at its original relative position, ignoring leading and trailing gaps.
            var constraints = query.Select((word, offset) => (word, offset)).Where(item => item.word != "the").ToArray();
            var expected = documents.Select((words, id) => (words, id)).Where(document => constraints.Length > 0 &&
                Enumerable.Range(0, document.words.Length).Any(start => constraints.All(item =>
                {
                    int position = start + item.offset - constraints[0].offset;
                    return position < document.words.Length && item.word == document.words[position];
                }))).Select(document => Id(document.id));
            var actual = index.Search(string.Join(' ', query), documents.Length, LexicalMatch.Phrase);
            Assert.Equal(expected, Ids(actual).Order(StringComparer.Ordinal));
        }

        string[] Draw(int count) => Enumerable.Range(0, count).Select(_ => vocabulary[random.Next(vocabulary.Length)]).ToArray();
        static string Id(int id) => FormattableString.Invariant($"d-{id:D2}");
    }

    [Theory]
    [InlineData(Bm25Variant.Bm25)]
    [InlineData(Bm25Variant.Bm25Plus)]
    [InlineData(Bm25Variant.Bm25L)]
    public void ScoresFollowPublishedEquations(Bm25Variant variant)
    {
        var index = new LexicalIndex();
        index.Add("long", Text("mint mint leaf leaf leaf leaf"));
        index.Add("short", Text("mint stem"));
        index.Add("other", Text("rose rose rose rose"));
        index.Add("empty", Text("..."));
        // N=3 nonempty fields, df=2, avgdl=4. k1=1, b=1, so the
        // normalized term frequencies are 4/3 and 2 for long and short.
        // Lucene BM25: https://lucenenet.apache.org/docs/4.8.0-beta00018/api/core/Lucene.Net.Search.Similarities.BM25Similarity.html
        // BM25+ eq. 13: https://lintool.github.io/robust04-analysis-papers/p7-lv.pdf
        // BM25L eqs. 1 and 4: https://lintool.github.io/robust04-analysis-papers/p1103-lv.pdf
        (double shortScore, double longScore) = variant switch
        {
            Bm25Variant.Bm25 => (Math.Log(1.6) * 4 / 3, Math.Log(1.6) * 8 / 7),
            Bm25Variant.Bm25Plus => (Math.Log(2) * 7 / 3, Math.Log(2) * 15 / 7),
            Bm25Variant.Bm25L => (Math.Log(1.6) * 10 / 7, Math.Log(1.6) * 22 / 17),
            _ => throw new ArgumentOutOfRangeException(nameof(variant)),
        };
        var results = index.Search("mint mint absent", scoring: new Bm25Options(variant, k1: 1, b: 1));
        Assert.Collection(results,
            hit => { Assert.Equal("short", hit.Id); Assert.Equal(shortScore, hit.Score, 12); },
            hit => { Assert.Equal("long", hit.Id); Assert.Equal(longScore, hit.Score, 12); });
    }

    [Fact]
    public void BoostsAndFiltersApplyPerFieldWithoutChangingCorpusStatistics()
    {
        var boosts = new Dictionary<string, double> { ["title"] = 3, ["hidden"] = 0 };
        var index = new LexicalIndex(fieldBoosts: boosts);
        boosts["title"] = 0;
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["team"] = "Blue",
            ["stage"] = "draft",
        };
        index.Add("title-match", new Dictionary<string, string> { ["title"] = "mint", ["body"] = "hay" }, metadata);
        metadata["team"] = "red";
        index.Add("body-match", new Dictionary<string, string> { ["title"] = "hay", ["body"] = "mint" }, metadata);
        index.Add("hidden", new Dictionary<string, string> { ["hidden"] = "mint" });

        // Each searchable field has 2 documents of length 1, tf=1, df=1: IDF=ln(2), TF weight=1.
        Assert.Collection(index.Search("mint"),
            hit => { Assert.Equal("title-match", hit.Id); Assert.Equal(3 * Math.Log(2), hit.Score, 12); },
            hit => { Assert.Equal("body-match", hit.Id); Assert.Equal(Math.Log(2), hit.Score, 12); });
        Assert.Equal("body-match", Assert.Single(index.Search("mint", field: "body")).Id);
        Assert.Empty(index.Search("mint", field: "TITLE"));
        Assert.Empty(index.Search("mint", field: "hidden"));
        var filter = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["team"] = "Blue", ["stage"] = "draft" };
        var result = Assert.Single(index.Search("mint", filter: filter, limit: 1));
        Assert.Equal("title-match", result.Id);
        Assert.Equal(3 * Math.Log(2), result.Score, 12);
        filter["team"] = "blue";
        Assert.Empty(index.Search("mint", filter: filter));
        Assert.Empty(index.Search("mint", filter: new Dictionary<string, string> { ["Team"] = "Blue" }));
        filter["team"] = "red";
        Assert.Equal("body-match", Assert.Single(index.Search("mint", filter: filter, limit: 1)).Id);
    }

    [Fact]
    public void PhraseRequiresOrderAndDistancesWithinOneField()
    {
        var index = new LexicalIndex(new TextAnalyzer(AnalysisLanguage.English));
        index.Add("gap", Text("mint and seeds"));
        index.Add("gap-content", Text("mint rare seeds"));
        index.Add("adjacent", Text("mint seeds"));
        index.Add("reverse", Text("seeds and mint"));
        index.Add("far", Text("mint and the seeds"));
        index.Add("split", new Dictionary<string, string> { ["title"] = "mint", ["body"] = "seeds" });
        index.Add("repeated", Text("mint mint mint"));
        Assert.Equal(["gap", "gap-content"], Ids(index.Search("mint and seed", match: LexicalMatch.Phrase)));
        Assert.Equal("adjacent", Assert.Single(index.Search("mint seed", match: LexicalMatch.Phrase)).Id);
        Assert.Equal("repeated", Assert.Single(index.Search("mint mint", match: LexicalMatch.Phrase)).Id);
        Assert.Empty(index.Search("and the", match: LexicalMatch.Phrase));
        Assert.Equal(7, index.Search("mint seed").Count);
    }

    [Fact]
    public void PrefixMatchesSurfaceFormsAndScoresTheirUnion()
    {
        var index = new LexicalIndex(new TextAnalyzer(AnalysisLanguage.English));
        index.Add("a", Text("running runners"));
        index.Add("b", Text("running leaf"));
        index.Add("c", Text("run leaf"));
        index.Add("d", Text("underrunning runners"));
        // The union for "runn" occurs twice in a and once in b and d. N=4, df=3, dl=avgdl, k1=1.
        var hits = index.Search("ＲＵＮＮ", match: LexicalMatch.Prefix, scoring: new Bm25Options(k1: 1));
        Assert.Equal(["a", "b", "d"], Ids(hits));
        Assert.Equal(Math.Log(5 / 3.5) * 4 / 3, hits[0].Score, 12);
        Assert.Equal(Math.Log(5 / 3.5), hits[1].Score, 12);
        Assert.Empty(index.Search("seed", match: LexicalMatch.Prefix));
        Assert.Empty(index.Search("", match: LexicalMatch.Prefix));
        Assert.Throws<ArgumentException>(() => index.Search("run lea", match: LexicalMatch.Prefix));
        index.Add("e", Text("theater"));
        Assert.Equal("e", Assert.Single(index.Search("the", match: LexicalMatch.Prefix)).Id);
    }

    [Fact]
    public void MutationsReplacePostingsMetadataAndStatistics()
    {
        var index = new LexicalIndex();
        var fields = Text("mint");
        index.Add("a", fields);
        fields["body"] = "seed";
        index.Add("b", Text("mint"));
        Assert.Throws<ArgumentException>(() => index.Add("a", Text("weed")));
        Assert.Empty(index.Search("weed"));
        Assert.Empty(index.Search("seed"));
        Assert.False(index.Update("missing", Text("seed")));
        Assert.False(index.Delete("missing"));
        Assert.Equal(2, index.Count);
        Assert.Equal(Math.Log(1.2), index.Search("mint")[0].Score, 12);
        Assert.Equal("a", Assert.Single(index.Search("mint", limit: 1)).Id);
        Assert.Throws<ArgumentException>(() => index.Update("a", new Dictionary<string, string> { [""] = "invalid" }));
        Assert.Equal(["a", "b"], Ids(index.Search("mint", match: LexicalMatch.Prefix)));

        Assert.True(index.Update("a", new Dictionary<string, string> { ["title"] = "seed" },
            new Dictionary<string, string> { ["version"] = "2" }));
        Assert.Equal(Math.Log(4 / 3.0), Assert.Single(index.Search("mint")).Score, 12);
        Assert.Equal("a", Assert.Single(index.Search("se", match: LexicalMatch.Prefix,
            filter: new Dictionary<string, string> { ["version"] = "2" })).Id);
        Assert.True(index.Delete("b"));
        Assert.Empty(index.Search("mint", match: LexicalMatch.Prefix));
        Assert.Empty(index.Search("mint", field: "body"));
        Assert.Equal(1, index.Count);
        index.Add("b", Text("mint"));
        Assert.Equal("b", Assert.Single(index.Search("mint")).Id);
    }

    [Fact]
    public void ConcurrentMutationsLeaveCompleteDocumentsAndPostings()
    {
        var index = new LexicalIndex();
        Parallel.For(0, 64, value =>
        {
            string id = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            index.Add(id, Text("old mint"));
            Assert.True(index.Update(id, Text("new seed")));
            if (value % 2 == 0)
            {
                Assert.True(index.Delete(id));
            }
        });
        Assert.Equal(32, index.Count);
        Assert.Equal(32, index.Search("new seed", limit: 64, match: LexicalMatch.Phrase).Count);
        Assert.Empty(index.Search("old"));
    }

    [Fact]
    public void RejectsInvalidInputsAndAcceptsEmptyIndex()
    {
        var index = new LexicalIndex();
        Assert.Empty(index.Search("mint"));
        Assert.Throws<ArgumentNullException>(() => new TextAnalyzer().Analyze(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextAnalyzer((AnalysisLanguage)255));
        Assert.Throws<ArgumentException>(() => index.Add("", Text("mint")));
        Assert.Throws<ArgumentException>(() => index.Add("a", new Dictionary<string, string> { ["body"] = null! }));
        Assert.Throws<ArgumentException>(() => index.Add("a", Text("mint"), new Dictionary<string, string> { [""] = "" }));
        Assert.Throws<ArgumentNullException>(() => index.Add("a", null!));
        Assert.Throws<ArgumentException>(() => index.Add("bad\ud800", Text("mint")));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.Search("mint", limit: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.Search("mint", match: (LexicalMatch)255));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Bm25Options((Bm25Variant)255));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Bm25Options(k1: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Bm25Options(k1: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Bm25Options(b: double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Bm25Options(b: -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Bm25Options(delta: -0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LexicalIndex(fieldBoosts: new Dictionary<string, double> { ["body"] = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LexicalIndex(fieldBoosts: new Dictionary<string, double> { ["body"] = -1 }));
        Assert.Empty(index.Search("mint"));
    }

    internal static Dictionary<string, string> Text(string text) => new(StringComparer.Ordinal) { ["body"] = text };

    private static string[] Ids(IReadOnlyList<LexicalHit> hits) => hits.Select(hit => hit.Id).ToArray();
}
