using System.Globalization;
using BenchmarkDotNet.Attributes;
using Fatia.TestData;
using Fatia.Vectors;

namespace Fatia.Benchmarks;

[MemoryDiagnoser, MedianColumn]
public class HnswSearchBenchmarks
{
    private HnswIndex graph = null!;
    private VectorWorkload workload = null!;

    [Params(false, true)]
    public bool UseInt8 { get; set; }

    public static int[] SearchWidths => ClusteredVectors.SearchWidths.ToArray();

    [ParamsSource(nameof(SearchWidths))]
    public int EfSearch { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        workload = new VectorWorkload();
        graph = workload.BuildGraph(UseInt8);
        int matches = workload.RecallHits(graph, EfSearch);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Recall@10 for int8={UseInt8}, efSearch={EfSearch}: {matches}/{ClusteredVectors.Queries * ClusteredVectors.Neighbors}"));
    }

    [Benchmark(OperationsPerInvoke = ClusteredVectors.Queries)]
    public int SearchGraph()
    {
        int hits = 0;
        foreach (var query in workload.Queries)
        {
            hits += graph.Search(query, ClusteredVectors.Neighbors, efSearch: EfSearch).Count;
        }

        return hits;
    }
}
