using System.Globalization;
using Fatia.Lexical;
using Lucene.Net.Analysis.Core;
using Lucene.Net.Documents;
using Lucene.Net.Index;
using Lucene.Net.Search;
using Lucene.Net.Search.Similarities;
using Lucene.Net.Store;
using Lucene.Net.Util;

namespace Fatia.Tests;

public sealed class LuceneDifferentialTests
{
    [Theory]
    [InlineData(1.2f, 0.75f, false)]
    [InlineData(0.6f, 1f, false)]
    [InlineData(1.7f, 0f, false)]
    [InlineData(1.2f, 0.75f, true)]
    public void Bm25AgreesWithLuceneOnTheSameAnalyzedCorpus(float k1, float b, bool lossyNorms)
    {
        // Lucene 4.8's byte315 encodes 1/sqrt(length). Lengths 4, 16 and 64 have exact norms.
        // For the lossy case lengths 5, 5, 5 and 6 decode to 5.22449, 5.22449, 5.22449 and 7.11111.
        // https://github.com/apache/lucenenet/blob/Lucene.Net_4_8_0_beta00018/src/Lucene.Net/Search/Similarities/BM25Similarity.cs
        string[][] exact =
        [
            ["the", "walking", "walking", "crates", "moss"],
            ["walking", "crates", .. Enumerable.Repeat("soil", 14)],
            ["crates", .. Enumerable.Repeat("soil", 63)],
            ["moss", "moss", "soil", "soil"],
        ];
        string[][] lossy =
        [
            ["walking", "walking", "walking", "crates", "moss"],
            ["walking", "walking", "crates", "soil", "soil"],
            ["crates", "soil", "soil", "soil", "soil", "soil"],
            ["moss", "moss", "soil", "soil", "soil"],
        ];
        var analyzer = new TextAnalyzer(AnalysisLanguage.English);
        var index = new LexicalIndex(analyzer);
        using var directory = new RAMDirectory();
        using var whitespace = new WhitespaceAnalyzer(LuceneVersion.LUCENE_48);
        var similarity = new BM25Similarity(k1, b);
        using var writer = new IndexWriter(directory,
            new IndexWriterConfig(LuceneVersion.LUCENE_48, whitespace) { Similarity = similarity });
        int ordinal = 0;
        foreach (string[] words in lossyNorms ? lossy : exact)
        {
            string id = ((char)('a' + ordinal++)).ToString();
            string text = string.Join(' ', words);
            index.Add(id, LexicalIndexTests.Text(text));
            writer.AddDocument(new Document
            {
                new StringField("id", id, Field.Store.YES),
                new TextField("body", string.Join(' ', analyzer.Analyze(text).Select(token => token.Term)), Field.Store.NO),
            });
        }

        writer.Commit();
        using var reader = DirectoryReader.Open(directory);
        var searcher = new IndexSearcher(reader) { Similarity = similarity };
        foreach (string raw in new[] { "walking crates", "crates", "missing walking", "moss" })
        {
            var query = new BooleanQuery();
            foreach (var token in analyzer.Analyze(raw))
            {
                query.Add(new TermQuery(new Term("body", token.Term)), Occur.SHOULD);
            }

            var oracle = searcher.Search(query, 3).ScoreDocs;
            var actual = index.Search(raw, limit: 3, field: "body", scoring: new Bm25Options(k1: k1, b: b));
            Assert.NotEmpty(oracle);
            Assert.Equal(oracle.Select(hit => searcher.Doc(hit.Doc).Get("id", CultureInfo.InvariantCulture)), actual.Select(hit => hit.Id));
            for (int i = 0; i < oracle.Length; i++)
            {
                double relativeError = Math.Abs(oracle[i].Score - actual[i].Score) / oracle[i].Score;
                Assert.InRange(relativeError, 0, lossyNorms ? 0.09 : 0.000002);
            }
        }
    }

    [Theory]
    [InlineData(1.2f, 0.75f, 11)]
    [InlineData(0.9f, 0.4f, 23)]
    [InlineData(2.0f, 1f, 37)]
    [InlineData(1.5f, 0f, 41)]
    public void Bm25MatchesLuceneScoresForEveryMatchOnASeededCorpus(float k1, float b, int seed)
    {
        // Lucene 4.8 quantizes field lengths into one byte. This subclass only changes that norm codec
        // so Lucene stores exact lengths below 256. Lucene's own code still computes IDF, average length,
        // the per-length cache, term saturation, and Boolean sums, independently of Fatia.
        // https://github.com/apache/lucenenet/blob/Lucene.Net_4_8_0_beta00018/src/Lucene.Net/Search/Similarities/BM25Similarity.cs
        const int documents = 300;
        const double tolerance = 1e-5; // Lucene accumulates in float32; Fatia uses double.
        var random = new Random(seed);
        string[] vocabulary = Enumerable.Range(0, 120).Select(Word).ToArray();
        var analyzer = new TextAnalyzer(AnalysisLanguage.English);
        var index = new LexicalIndex(analyzer);
        using var directory = new RAMDirectory();
        using var whitespace = new WhitespaceAnalyzer(LuceneVersion.LUCENE_48);
        var similarity = new ExactLengthBm25Similarity(k1, b);
        using (var writer = new IndexWriter(directory,
            new IndexWriterConfig(LuceneVersion.LUCENE_48, whitespace) { Similarity = similarity }))
        {
            for (int i = 0; i < documents; i++)
            {
                // Zipf-like term frequencies and lengths from 1 to 200 analyzed tokens.
                int length = 1 + random.Next(200);
                string text = string.Join(' ', Enumerable.Range(0, length).Select(_ => Zipf(random, vocabulary)));
                string id = FormattableString.Invariant($"d{i:D4}");
                index.Add(id, LexicalIndexTests.Text(text));
                var terms = analyzer.Analyze(text).Select(token => token.Term).ToArray();
                Assert.Equal(length, terms.Length);
                writer.AddDocument(new Document
                {
                    new StringField("id", id, Field.Store.YES),
                    new TextField("body", string.Join(' ', terms), Field.Store.NO),
                });
            }

            writer.Commit();
        }

        using var reader = DirectoryReader.Open(directory);
        var searcher = new IndexSearcher(reader) { Similarity = similarity };
        var options = new Bm25Options(k1: k1, b: b);
        int compared = 0;
        int nearTies = 0;
        for (int q = 0; q < 60; q++)
        {
            // One to four distinct terms. Some are rare and some never occur in the corpus.
            string[] words = Enumerable.Range(0, 1 + random.Next(4))
                .Select(_ => random.Next(10) == 0 ? "absentword" + random.Next(3) : Zipf(random, vocabulary))
                .Distinct(StringComparer.Ordinal).ToArray();
            string raw = string.Join(' ', words);
            var query = new BooleanQuery();
            foreach (var token in analyzer.Analyze(raw))
            {
                query.Add(new TermQuery(new Term("body", token.Term)), Occur.SHOULD);
            }

            var oracle = searcher.Search(query, documents).ScoreDocs
                .Select(hit => (Id: searcher.Doc(hit.Doc).Get("id", CultureInfo.InvariantCulture), Score: (double)hit.Score))
                .ToArray();
            var actual = index.Search(raw, limit: documents, field: "body", scoring: options);
            Assert.Equal(oracle.Length, actual.Count);
            var expectedScores = oracle.ToDictionary(hit => hit.Id, hit => hit.Score, StringComparer.Ordinal);
            foreach (var hit in actual)
            {
                double expected = expectedScores[hit.Id];
                Assert.True(Math.Abs(expected - hit.Score) <= tolerance * expected,
                    $"Query '{raw}', document {hit.Id}: Lucene {expected:R}, Fatia {hit.Score:R}.");
                compared++;
            }

            // The full rankings agree except where float32 rounding reorders scores closer than the tolerance.
            for (int rank = 0; rank < actual.Count; rank++)
            {
                if (actual[rank].Id != oracle[rank].Id)
                {
                    Assert.True(Math.Abs(actual[rank].Score - oracle[rank].Score) <= tolerance * oracle[rank].Score,
                        $"Query '{raw}' rank {rank + 1}: Lucene {oracle[rank].Id}, Fatia {actual[rank].Id}.");
                    nearTies++;
                }
            }
        }

        // Mathematically equal scores (same frequency-to-length ratio when b = 1, for example) can
        // round differently in float32 and double, so only reorderings inside the tolerance are allowed.
        TestContext.Current.TestOutputHelper?.WriteLine($"{compared} scores compared, {nearTies} near-tie reorderings.");
        Assert.True(compared > 2_000, $"Only {compared} scores were compared.");
    }

    private static string Word(int index)
    {
        // Synthetic consonant-vowel words. Porter2 leaves them unchanged and none is a stop word.
        const string consonants = "bdfgklmnpstvz";
        const string vowels = "aeiou";
        return string.Concat(consonants[index % 13], vowels[index / 13 % 5], consonants[(index / 5) % 13], "ot");
    }

    private static string Zipf(Random random, string[] vocabulary) =>
        vocabulary[(int)Math.Floor(Math.Pow(vocabulary.Length, random.NextDouble())) - 1];

    private sealed class ExactLengthBm25Similarity(float k1, float b) : BM25Similarity(k1, b)
    {
        protected override byte EncodeNormValue(float boost, int fieldLength) => checked((byte)fieldLength);

        protected override float DecodeNormValue(byte b) => b;
    }
}
