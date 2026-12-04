namespace Fatia.TestData;

internal sealed class ClusteredVectors
{
    internal const int Dimensions = 24;
    internal const int Clusters = 12;
    internal const int Rows = Clusters * 80;
    internal const int Queries = 72;
    internal const int Neighbors = 10;
    internal const int M = 8;
    internal const int EfConstruction = 64;
    internal const int GraphSeed = 135;
    internal static ReadOnlySpan<int> SearchWidths => [10, 16, 32, 64];

    private readonly Random random = new(857);
    private readonly float[][] centers;

    internal ClusteredVectors() => centers = Enumerable.Range(0, Clusters)
        .Select(_ => Enumerable.Range(0, Dimensions).Select(_ => (float)((random.NextDouble() * 4) - 2)).ToArray())
        .ToArray();

    internal float[] Sample(int index) => centers[index % Clusters]
        .Select(center => center + (float)(random.NextDouble() - 0.5)).ToArray();
}
