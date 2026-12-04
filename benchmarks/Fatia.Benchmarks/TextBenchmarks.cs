using BenchmarkDotNet.Attributes;
using Fatia.Lexical;

namespace Fatia.Benchmarks;

[MemoryDiagnoser, MedianColumn]
public class TextBenchmarks
{
    private const int DocumentCount = 1_000;
    private const string Paragraph = "Quartz forms under varied conditions. Slate splits into thin layers.\n\n";
    private static readonly ChunkOptions Options = new(512) { Overlap = 64 };
    private readonly RecursiveChunker chunker = new();
    private string source = null!;
    private (string Id, Dictionary<string, string> Fields)[] documents = null!;
    private LexicalIndex index = null!;

    [GlobalSetup]
    public void Setup()
    {
        source = string.Concat(Enumerable.Repeat(Paragraph, 2_000));
        documents = Enumerable.Range(0, DocumentCount).Select(i =>
            (FormattableString.Invariant($"d-{i:D4}"),
                new Dictionary<string, string> { ["body"] = FormattableString.Invariant($"{Paragraph}topic{i % 32}") }))
            .ToArray();
        index = BuildLexicalIndex();
    }

    [Benchmark]
    public IReadOnlyList<Chunk> SplitText() => chunker.Split(source, Options);

    [Benchmark]
    public LexicalIndex BuildLexicalIndex()
    {
        var result = new LexicalIndex(new TextAnalyzer(AnalysisLanguage.English));
        foreach (var (id, fields) in documents)
        {
            result.Add(id, fields);
        }

        return result;
    }

    [Benchmark]
    public IReadOnlyList<LexicalHit> LexicalQuery() => index.Search("topic7");
}
