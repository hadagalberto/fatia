using Fatia.Vectors;

namespace Fatia.Tests;

public sealed class HnswTests
{
    [Fact]
    public void FiltersAndTombstonesDoNotRemoveRoutingNodes()
    {
        var index = new HnswIndex(1, VectorMetric.L2, new HnswOptions(2, 12, 2));
        for (int i = 0; i < 60; i++)
        {
            index.Add($"v{i}", [i]);
        }

        // The route from the nearby end of the line uses other IDs. "V2" must
        // not admit "v2", and v59 is tombstoned even if explicitly allowed.
        Assert.True(index.Delete("v59"));
        Assert.False(index.Delete("v59"));
        Assert.Equal(59, index.Count);
        Assert.Equal(1, index.TombstoneCount);
        Assert.Equal(["v55", "v58"],
            index.Search([0], 2, ["V2", "v55", "v58", "v59"]).Select(hit => hit.Id));
        Assert.Empty(index.Search([0], allowedIds: []));
        Assert.Empty(index.Search([0], allowedIds: ["missing"]));

        index.Add("v59", [0.125f]);
        Assert.Equal("v59", Assert.Single(index.Search([0], 1, ["v59"])).Id);
        index.Compact();
        index.Compact();
        Assert.Equal(0, index.TombstoneCount);
        Assert.Equal(60, index.Count);
        var nearest = index.Search([0], 3);
        Assert.Equal(["v0", "v59", "v1"], nearest.Select(hit => hit.Id));
        Assert.Equal([0, 0.125, 1], nearest.Select(hit => hit.Score));
    }

    [Fact]
    public void AllDeletedIndexCanBeReusedBeforeAndAfterCompaction()
    {
        var index = new HnswIndex(1, VectorMetric.L2);
        index.Add("old", [0]);
        Assert.True(index.Delete("old"));
        Assert.Empty(index.Search([0]));
        index.Add("new", [1]);
        Assert.Equal("new", Assert.Single(index.Search([0])).Id);
        Assert.True(index.Delete("new"));
        index.Compact();
        using var source = new MemoryStream(HnswPersistenceTests.Save(index));
        var empty = HnswIndex.Load(source);
        Assert.Empty(empty.Search([0]));
        empty.Add("after", [2]);
        Assert.Equal(2, Assert.Single(empty.Search([0])).Score);
    }

    [Fact]
    public void TiesUseOrdinalId()
    {
        var index = new HnswIndex(1, VectorMetric.L2, new HnswOptions(efSearch: 2));
        index.Add("z", [1]);
        index.Add("b", [-1]);
        index.Add("A", [1]);
        Assert.Equal(["A", "b"], index.Search([0], 2).Select(hit => hit.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SeededGraphRoundTripPreservesTopologyAndContinuesInsertion(bool useInt8)
    {
        var left = Build(197, useInt8);
        byte[] bytes = HnswPersistenceTests.Save(left);
        Assert.Equal(bytes, HnswPersistenceTests.Save(Build(197, useInt8)));
        // Compare the node records only, excluding the 54-byte header/settings
        // prefix and the 32-byte checksum. The seed must affect the topology.
        Assert.False(bytes.AsSpan(54..^32)
            .SequenceEqual(HnswPersistenceTests.Save(Build(135, useInt8)).AsSpan(54..^32)));

        using var source = new MemoryStream(bytes);
        var loaded = HnswIndex.Load(source);
        Assert.True(source.CanRead);
        Assert.Equal(VectorMetric.L2, loaded.Metric);
        Assert.Equal(2, loaded.Dimensions);
        Assert.Equal(197, loaded.Options.Seed);
        Assert.Equal(4, loaded.Options.M);
        Assert.Equal(16, loaded.Options.EfConstruction);
        Assert.Equal(5, loaded.Options.EfSearch);
        Assert.Equal(useInt8, loaded.Options.UseInt8);
        Assert.Equal(1, loaded.TombstoneCount);
        Assert.Equal(39, loaded.Count);
        // At (0,0), allowing only live v3 and deleted v0 leaves v3.
        Assert.Equal("v3", Assert.Single(loaded.Search([0, 0], 3, ["v0", "v3"])).Id);
        left.Add("after", [0, 0]);
        loaded.Add("after", [0, 0]);
        var nearest = Assert.Single(loaded.Search([0, 0], 1));
        Assert.Equal(0, nearest.Score);
        Assert.Equal("after", nearest.Id);
        Assert.Equal(HnswPersistenceTests.Save(left), HnswPersistenceTests.Save(loaded));
        left.Compact();
        loaded.Compact();
        Assert.Equal(HnswPersistenceTests.Save(left), HnswPersistenceTests.Save(loaded));
    }

    [Fact]
    public void SyntheticClusterRecall()
    {
        const int dimensions = 24, clusters = 12, perCluster = 80, queries = 72, k = 10;
        var random = new Random(857);
        var centers = Enumerable.Range(0, clusters)
            .Select(_ => Enumerable.Range(0, dimensions).Select(_ => (float)((random.NextDouble() * 4) - 2)).ToArray())
            .ToArray();
        var exact = new ExactVectorIndex(dimensions, VectorMetric.Cosine);
        var full = new HnswIndex(dimensions, VectorMetric.Cosine, new HnswOptions(8, 64, 32, 135));
        var compressed = new HnswIndex(dimensions, VectorMetric.Cosine, new HnswOptions(8, 64, 32, 135, useInt8: true));
        var corpus = new List<(string Id, float[] Vector)>();
        // Interleave clusters. Fresh queries use the same centers with new noise.
        // Ground truth is the scalar full sort, checked against the exact index.
        for (int i = 0; i < clusters * perCluster; i++)
        {
            string id = $"v-{i:D4}";
            float[] vector = Sample(i % clusters);
            corpus.Add((id, vector));
            exact.Add(id, vector);
            full.Add(id, vector);
            compressed.Add(id, vector);
        }

        int[] widths = [10, 16, 32, 64];
        int[] fullMatches = new int[widths.Length], compressedMatches = new int[widths.Length];
        for (int i = 0; i < queries; i++)
        {
            float[] query = Sample(i % clusters);
            var expected = corpus.OrderByDescending(row => VectorSearchTests.ScalarScore(query, row.Vector, VectorMetric.Cosine))
                .ThenBy(row => row.Id, StringComparer.Ordinal).Take(k).Select(row => row.Id).ToArray();
            Assert.Equal(expected, exact.Search(query, k).Select(hit => hit.Id));
            for (int width = 0; width < widths.Length; width++)
            {
                fullMatches[width] += full.Search(query, k, efSearch: widths[width]).Count(hit => expected.Contains(hit.Id));
                compressedMatches[width] += compressed.Search(query, k, efSearch: widths[width]).Count(hit => expected.Contains(hit.Id));
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Recall out of {queries * k} at efSearch 10/16/32/64: float {string.Join("/", fullMatches)}, int8 {string.Join("/", compressedMatches)}");
        Assert.True(fullMatches[2] >= 0.97 * queries * k, $"Float hits: {fullMatches[2]}");
        Assert.True(compressedMatches[2] >= 0.94 * queries * k, $"Int8 hits: {compressedMatches[2]}");
        Assert.True(fullMatches[2] - compressedMatches[2] <= 0.03 * queries * k);
        Assert.True(HnswPersistenceTests.Save(compressed).Length < HnswPersistenceTests.Save(full).Length * 0.8);

        float[] Sample(int cluster) => centers[cluster].Select(center => center + (float)(random.NextDouble() - 0.5)).ToArray();
    }

    private static HnswIndex Build(int seed, bool useInt8)
    {
        var index = new HnswIndex(2, VectorMetric.L2, new HnswOptions(4, 16, 5, seed, useInt8));
        for (int i = 0; i < 40; i++)
        {
            index.Add($"v{i}", [i, (i * 11) % 29]);
        }

        index.Delete("v0");
        return index;
    }
}
