using Fatia.TestData;
using Fatia.Vectors;

namespace Fatia.Benchmarks;

internal sealed class VectorWorkload
{
    private readonly (string Id, float[] Vector)[] rows;

    internal VectorWorkload()
    {
        var source = new ClusteredVectors();
        rows = Enumerable.Range(0, ClusteredVectors.Rows)
            .Select(i => (FormattableString.Invariant($"v-{i:D4}"), source.Sample(i))).ToArray();
        Queries = Enumerable.Range(0, ClusteredVectors.Queries).Select(source.Sample).ToArray();
    }

    internal float[][] Queries { get; }

    internal HnswIndex BuildGraph(bool useInt8)
    {
        var graph = new HnswIndex(ClusteredVectors.Dimensions, VectorMetric.Cosine,
            new HnswOptions(ClusteredVectors.M, ClusteredVectors.EfConstruction, 32, ClusteredVectors.GraphSeed, useInt8));
        foreach (var (id, vector) in rows)
        {
            graph.Add(id, vector);
        }

        return graph;
    }

    internal int RecallHits(HnswIndex graph, int width)
    {
        int matches = 0;
        foreach (var query in Queries)
        {
            var exact = rows.OrderByDescending(row => Cosine(query, row.Vector)).ThenBy(row => row.Id, StringComparer.Ordinal)
                .Take(ClusteredVectors.Neighbors).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
            matches += graph.Search(query, ClusteredVectors.Neighbors, efSearch: width).Count(hit => exact.Contains(hit.Id));
        }

        return matches;
    }

    // Compute cosine with scalar double dot products and sort every row as an independent oracle.
    private static double Cosine(float[] left, float[] right)
    {
        double dot = 0, leftSquared = 0, rightSquared = 0;
        for (int i = 0; i < left.Length; i++)
        {
            double x = left[i], y = right[i];
            dot += x * y;
            leftSquared += x * x;
            rightSquared += y * y;
        }

        return dot / Math.Sqrt(leftSquared * rightSquared);
    }
}
