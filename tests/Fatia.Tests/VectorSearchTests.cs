using Fatia.Vectors;

namespace Fatia.Tests;

public sealed class VectorSearchTests
{
    [Theory]
    [InlineData(VectorMetric.Cosine, "a", "b", 1, 0.8)]
    [InlineData(VectorMetric.Dot, "a", "b", 6, 4)]
    [InlineData(VectorMetric.L2, "b", "a", 2.2360679775, 3)]
    public void BothIndexesRankAndScoreKnownVectors(VectorMetric metric, string first, string second,
        double firstScore, double secondScore)
    {
        // With q=(0,1), dot scores are 6 and 4 and cosine scores are 1 and 4/5.
        // With q=(0,3) and B=(2,4), L2 distances are 3 and sqrt(2²+1²).
        float[] query = metric == VectorMetric.L2 ? [0, 3] : [0, 1];
        float[] b = metric == VectorMetric.L2 ? [2, 4] : [3, 4];
        var exact = new ExactVectorIndex(2, metric);
        var graph = new HnswIndex(2, metric);
        exact.Add("a", [0, 6]);
        graph.Add("a", [0, 6]);
        exact.Add("b", b);
        graph.Add("b", b);
        Array.Clear(b);
        foreach (var hits in new[] { exact.Search(query, 2), graph.Search(query, 2) })
        {
            Assert.Collection(hits,
                hit => AssertHit(hit, first, firstScore),
                hit => AssertHit(hit, second, secondScore));
        }
    }

    [Theory]
    [InlineData(VectorMetric.Cosine)]
    [InlineData(VectorMetric.Dot)]
    [InlineData(VectorMetric.L2)]
    public void ParallelHeapMatchesIndependentScalarFullSort(VectorMetric metric)
    {
        float[] query = Enumerable.Range(0, 37).Select(i => (float)((i % 5) - 2)).ToArray();
        var index = new ExactVectorIndex(query.Length, metric);
        var expected = new List<(string Id, double Score)>();
        for (int i = 80; i >= 0; i--)
        {
            string id = $"v-{i:D3}";
            float[] vector = Enumerable.Range(0, query.Length)
                .Select(j => (float)(((i * j) + (i / 2) + j) % 17) - 8).ToArray();
            vector[^1] = 9;
            expected.Add((id, ScalarScore(query, vector, metric)));
            index.Add(id, vector);
        }

        Assert.Equal(81, index.Count);
        var ranked = expected.OrderBy(hit => metric == VectorMetric.L2 ? hit.Score : -hit.Score)
            .ThenBy(hit => hit.Id, StringComparer.Ordinal).Take(9).ToArray();
        foreach (int workers in new[] { 1, 2, 4, 100 })
        {
            var hits = index.Search(query, 9, workers);
            Assert.Equal(ranked.Length, hits.Count);
            for (int i = 0; i < hits.Count; i++)
            {
                // Here squared L2 sums are small integers, exactly representable
                // in binary32. Only the final square root rounds to float.
                double score = metric == VectorMetric.L2 ? (float)ranked[i].Score : ranked[i].Score;
                AssertHit(hits[i], ranked[i].Id, score);
            }
        }
    }

    [Fact]
    public void InvalidInputsDoNotChangeIndexes()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExactVectorIndex(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HnswIndex(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExactVectorIndex(2, (VectorMetric)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HnswIndex(2, (VectorMetric)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HnswOptions(m: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HnswOptions(m: 129));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HnswOptions(m: 8, efConstruction: 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HnswOptions(efSearch: 0));

        var exact = new ExactVectorIndex(2);
        var graph = new HnswIndex(2);
        Assert.Empty(exact.Search([1, 0]));
        Assert.Empty(graph.Search([1, 0]));
        exact.Add("ok", [1, 0]);
        graph.Add("ok", [1, 0]);
        Assert.Throws<ArgumentException>(() => exact.Add("ok", [0, 1]));
        Assert.Throws<ArgumentException>(() => graph.Add("ok", [0, 1]));
        Assert.Throws<ArgumentException>(() => exact.Add("", [1, 0]));
        Assert.Throws<ArgumentException>(() => graph.Add("\ud800", [1, 0]));
        foreach (float[] invalid in new float[][] { [1], [0, 0], [1, float.NaN], [float.PositiveInfinity, 0] })
        {
            Assert.Throws<ArgumentException>(() => exact.Add("bad", invalid));
            Assert.Throws<ArgumentException>(() => graph.Add("bad", invalid));
            Assert.Throws<ArgumentException>(() => exact.Search(invalid));
            Assert.Throws<ArgumentException>(() => graph.Search(invalid));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => exact.Search([1, 0], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => exact.Search([1, 0], maxDegreeOfParallelism: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => graph.Search([1, 0], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => graph.Search([1, 0], efSearch: -1));
        Assert.Throws<ArgumentException>(() => graph.Delete(""));
        Assert.Equal(1, exact.Count);
        Assert.Equal(1, graph.Count);
        AssertHit(Assert.Single(exact.Search([1, 0])), "ok", 1);
        AssertHit(Assert.Single(graph.Search([1, 0])), "ok", 1);
    }

    [Theory]
    [InlineData(VectorMetric.Dot)]
    [InlineData(VectorMetric.L2)]
    [InlineData(VectorMetric.Cosine)]
    public void ExtremeCoordinatesAndSignedScores(VectorMetric metric)
    {
        var exact = new ExactVectorIndex(2, metric);
        var graph = new HnswIndex(2, metric, new HnswOptions(useInt8: true));
        foreach (float value in new[] { float.Epsilon, float.MaxValue })
        {
            string id = value == float.Epsilon ? "tiny" : "huge";
            exact.Add(id, [value, 0]);
            graph.Add(id, [value, 0]);
            // A single nonzero coordinate is exactly 127 times its own scale.
            double expected = ScalarScore([-value, 0], [value, 0], metric);
            foreach (var hits in new[] { exact.Search([-value, 0]), graph.Search([-value, 0]) })
            {
                double actual = Assert.Single(hits, hit => hit.Id == id).Score;
                Assert.InRange(actual / expected, 1 - 1e-12, 1 + 1e-12);
            }
        }
    }

    [Theory]
    [InlineData(VectorMetric.Dot)]
    [InlineData(VectorMetric.L2)]
    public void ZeroVectorsAreValidForDotAndL2(VectorMetric metric)
    {
        var exact = new ExactVectorIndex(2, metric);
        var graph = new HnswIndex(2, metric, new HnswOptions(useInt8: true));
        exact.Add("zero", [0, 0]);
        graph.Add("zero", [0, 0]);
        foreach (var hits in new[] { exact.Search([3, 4]), graph.Search([3, 4]) })
        {
            AssertHit(Assert.Single(hits), "zero", metric == VectorMetric.Dot ? 0 : 5);
        }
    }

    [Fact]
    public void Int8QuantizesStoredCoordinatesWithTiesToEvenAndKeepsQueryPrecision()
    {
        // Scale 127/127 = 1 maps (127,10.5,-11.5) to (127,10,-12).
        // The remaining 0.5 and 0.5 query deltas give L2 sqrt(0.5).
        // For query (0,1,1) the two nonzero inner product terms sum to -2.
        var options = new HnswOptions(useInt8: true);
        var dot = new HnswIndex(3, VectorMetric.Dot, options);
        var l2 = new HnswIndex(3, VectorMetric.L2, options);
        dot.Add("point", [127, 10.5f, -11.5f]);
        l2.Add("point", [127, 10.5f, -11.5f]);
        AssertHit(Assert.Single(dot.Search([0, 1, 1])), "point", -2);
        AssertHit(Assert.Single(l2.Search([127, 10.5f, -11.5f])), "point", Math.Sqrt(0.5));
    }

    internal static double ScalarScore(float[] query, float[] vector, VectorMetric metric)
    {
        // Direct definitions with scalar double accumulation. L2 is the Euclidean
        // length of the difference. Cosine divides the dot by the product of norms.
        double dot = 0, querySquares = 0, vectorSquares = 0, differenceSquares = 0;
        for (int i = 0; i < query.Length; i++)
        {
            double left = query[i], right = vector[i];
            dot += left * right;
            querySquares += left * left;
            vectorSquares += right * right;
            differenceSquares += (left - right) * (left - right);
        }

        return metric switch
        {
            VectorMetric.Dot => dot,
            VectorMetric.L2 => Math.Sqrt(differenceSquares),
            _ => dot / (Math.Sqrt(querySquares) * Math.Sqrt(vectorSquares)),
        };
    }

    private static void AssertHit(VectorHit actual, string id, double score)
    {
        Assert.Equal(id, actual.Id);
        Assert.Equal(score, actual.Score, 6);
    }
}
