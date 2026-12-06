using System.Runtime.CompilerServices;
using Fatia;
using Fatia.Evaluation;
using Fatia.Extensions.AI;
using Fatia.Hybrid;
using Fatia.Lexical;
using Fatia.Vectors;
using Microsoft.Extensions.AI;

if (args is ["--require-native"] && RuntimeFeature.IsDynamicCodeSupported)
{
    Console.Error.WriteLine("The smoke test requires a Native AOT executable.");
    return 1;
}

// The upstream vocabulary has independent "hello" and " world" entries, and
// both pre-tokenizers split this text into those two words.
// https://github.com/openai/tiktoken/blob/main/tiktoken_ext/openai_public.py
foreach (string encoding in new[] { "cl100k_base", "o200k_base" })
{
    const string source = "# Intro\n\nhello world";
    var chunks = new MarkdownChunker().Split(source,
        new ChunkOptions(2) { LengthFunction = LengthFunctions.Tokens(encoding), IncludeUtf8Offsets = true });
    var last = chunks[^1];
    Require(last.Text == "hello world" && last.Start == 9 && last.End == 20 &&
        last.Utf8Start == 9 && last.Utf8End == 20 && last.TokenCount == 2 &&
        last.HeadingPath.SequenceEqual(["Intro"]), encoding);
}

// UAX #29 GB9c keeps the Devanagari consonants connected by a virama together.
// https://www.unicode.org/reports/tr29/tr29-47.html#GB9c
const string conjunct = "\u0915\u094d\u0924";
Require(new RecursiveChunker().Split(conjunct, new ChunkOptions(1)).Single().Text == conjunct, "Unicode graphemes");

var lexical = new LexicalIndex(new TextAnalyzer(AnalysisLanguage.Portuguese));
lexical.Add("ridge", new Dictionary<string, string> { ["body"] = "CAFÉ" });
lexical.Add("origin", new Dictionary<string, string> { ["body"] = "quartzo" });
using var lexicalImage = new MemoryStream();
lexical.Save(lexicalImage);
lexicalImage.Position = 0;
lexical = LexicalIndex.Load(lexicalImage);
var termHit = lexical.Search("café").Single();
// One occurrence in a field of average length gives weight 1. N=2, df=1 gives IDF ln(2).
Require(termHit.Id == "ridge" && Math.Abs(termHit.Score - Math.Log(2)) < 1e-12, "BM25");
Require(lexical.Search("argila").Count == 0, "absent term");

var exact = new ExactVectorIndex(2, VectorMetric.L2);
var graph = new HnswIndex(2, VectorMetric.L2, new HnswOptions(useInt8: true));
exact.Add("origin", [0, 0]);
exact.Add("ridge", [2, 0]);
graph.Add("origin", [0, 0]);
graph.Add("ridge", [2, 0]);
using var vectorImage = new MemoryStream();
graph.Save(vectorImage);
vectorImage.Position = 0;
graph = HnswIndex.Load(vectorImage);
// In two dimensions the x-axis point (2,0) is one unit from (3,0).
Require(exact.Search([3, 0], 1).Single() is { Id: "ridge", Score: 1 }, "exact search");
Require(graph.Search([3, 0], 1).Single() is { Id: "ridge", Score: 1 }, "HNSW search");

var hybrid = await HybridRetriever.WithHnsw(lexical, graph).SearchAsync("café", new float[] { 3, 0 }, 1);
// Ridge ranks first in both sources, so its default reciprocal rank score is 2/61.
Require(hybrid.Single() is { Id: "ridge", LexicalRank: 1, VectorRank: 1 } first &&
    first.FusedScore == 2d / 61, "hybrid ranking");
using var qrelsText = new StringReader("q 0 ridge 1\n");
using var runText = new StringReader("q Q0 ridge 1 1 smoke\n");
var metrics = RetrievalMetrics.Evaluate(TrecReader.ReadQrels(qrelsText), TrecReader.ReadRun(runText), 1);
Require(metrics.Precision == 1 && metrics.Recall == 1 && metrics.NdcgExponential == 1, "evaluation");

using var generator = new TopicGenerator();
var cache = new CachedEmbeddings(generator, 2);
var embeddings = await cache.GenerateAsync(["Seeds grow.", "Rain falls.", "Seeds grow."]);
await cache.GenerateAsync(["Seeds grow."]);
Require(embeddings[0].Span.SequenceEqual([1f, 0f]) && embeddings[1].Span.SequenceEqual([0f, 1f]) &&
    embeddings[2].Span.SequenceEqual(embeddings[0].Span) && generator.InputCount == 2, "cached embeddings");

var semantic = new SemanticChunker(generator, new SemanticChunkerOptions(thresholdValue: 0.5, windowRadius: 0));
var topics = await semantic.SplitAsync("Seeds grow. Seeds sprout. Rain falls.", new ChunkOptions(80));
// Adjacent gaps are 0 and 1. Only the second gap exceeds the median of 0.5.
Require(topics.Select(topic => topic.Text).SequenceEqual(["Seeds grow. Seeds sprout. ", "Rain falls."]), "semantic chunking");

using var collection = new InMemoryVectorStoreCollection<int, Item>("smoke", row => row.Id, row => row with { },
    [new(nameof(Item.Vector), 2, row => row.Vector, (row, vector) => row.Vector = vector, VectorMetric.Dot)]);
await collection.EnsureCollectionExistsAsync();
await collection.UpsertAsync([
    new Item(1) { Vector = new float[] { 2, 0 } }, new Item(2) { Vector = new float[] { 1, 0 } },
]);
// A filter excludes the higher dot product. The remaining score is 1 and vectors are omitted by default.
int found = 0;
await foreach (var hit in collection.SearchAsync(new float[] { 1, 0 }, 2, new() { Filter = row => row.Id > 1 }))
{
    Require(hit.Record.Id == 2 && hit.Score == 1 && hit.Record.Vector.IsEmpty, "filtered VectorData search");
    found++;
}

Require(found == 1, "VectorData result count");
Console.WriteLine("Fatia smoke test passed.");
return 0;

static void Require(bool condition, string feature)
{
    if (!condition)
    {
        throw new InvalidOperationException($"Smoke test failed for {feature}.");
    }
}

internal sealed record Item(int Id)
{
    public ReadOnlyMemory<float> Vector { get; set; }
}

internal sealed class TopicGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    internal int InputCount { get; private set; }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string value in values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InputCount++;
            result.Add(new Embedding<float>(value.StartsWith("Seeds", StringComparison.Ordinal) ? new float[] { 1, 0 } : new float[] { 0, 1 }));
        }

        return Task.FromResult(result);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}
