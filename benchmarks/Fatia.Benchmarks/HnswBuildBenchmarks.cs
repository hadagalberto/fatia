using BenchmarkDotNet.Attributes;
using Fatia.Vectors;

namespace Fatia.Benchmarks;

[MemoryDiagnoser, MedianColumn]
public class HnswBuildBenchmarks
{
    private VectorWorkload workload = null!;

    [Params(false, true)]
    public bool UseInt8 { get; set; }

    [GlobalSetup]
    public void Setup() => workload = new VectorWorkload();

    [Benchmark]
    public HnswIndex BuildGraph() => workload.BuildGraph(UseInt8);
}
