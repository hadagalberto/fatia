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
}
