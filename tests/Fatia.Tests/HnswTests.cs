using System.Globalization;
using Fatia.TestData;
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
        const int queries = ClusteredVectors.Queries, k = ClusteredVectors.Neighbors;
        var data = new ClusteredVectors();
        var exact = new ExactVectorIndex(ClusteredVectors.Dimensions, VectorMetric.Cosine);
        var full = new HnswIndex(ClusteredVectors.Dimensions, VectorMetric.Cosine,
            new HnswOptions(ClusteredVectors.M, ClusteredVectors.EfConstruction, 32, ClusteredVectors.GraphSeed));
        var compressed = new HnswIndex(ClusteredVectors.Dimensions, VectorMetric.Cosine,
            new HnswOptions(ClusteredVectors.M, ClusteredVectors.EfConstruction, 32, ClusteredVectors.GraphSeed, useInt8: true));
        var corpus = new List<(string Id, float[] Vector)>();
        // Interleave clusters. Fresh queries use the same centers with new noise.
        // Ground truth is the scalar full sort, checked against the exact index.
        for (int i = 0; i < ClusteredVectors.Rows; i++)
        {
            string id = $"v-{i:D4}";
            float[] vector = data.Sample(i);
            corpus.Add((id, vector));
            exact.Add(id, vector);
            full.Add(id, vector);
            compressed.Add(id, vector);
        }

        var widths = ClusteredVectors.SearchWidths;
        int[] fullMatches = new int[widths.Length], compressedMatches = new int[widths.Length];
        for (int i = 0; i < queries; i++)
        {
            float[] query = data.Sample(i);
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
    }

    [Fact]
    public void UniformDataRecallHoldsWithFiltersTombstonesAndCompaction()
    {
        // Uniform vectors in 32 dimensions have no cluster structure to exploit, unlike the
        // clustered fixture. Ground truth is a scalar double-precision full sort over the
        // vectors that are eligible for each search (Malkov & Yashunin evaluate recall the same way).
        const int rows = 2_000, dimensions = 32, queries = 100, k = 10, Width = 16;
        var random = new Random(2026);
        float[] Next() => Enumerable.Range(0, dimensions).Select(_ => (float)((random.NextDouble() * 2) - 1)).ToArray();
        var corpus = Enumerable.Range(0, rows).Select(i => (Id: $"u{i:D4}", Vector: Next())).ToArray();
        var probes = Enumerable.Range(0, queries).Select(_ => Next()).ToArray();
        var index = new HnswIndex(dimensions, VectorMetric.Cosine, new HnswOptions(seed: 7));
        foreach (var (id, vector) in corpus)
        {
            index.Add(id, vector);
        }

        int Recall(Func<float[], IEnumerable<string>> search, Func<string, bool> eligible)
        {
            int found = 0;
            foreach (float[] query in probes)
            {
                var expected = corpus.Where(row => eligible(row.Id))
                    .OrderByDescending(row => VectorSearchTests.ScalarScore(query, row.Vector, VectorMetric.Cosine))
                    .ThenBy(row => row.Id, StringComparer.Ordinal).Take(k).Select(row => row.Id).ToHashSet();
                var hits = search(query).ToArray();
                Assert.All(hits, id => Assert.True(eligible(id), $"{id} is not eligible."));
                found += hits.Count(expected.Contains);
            }

            return found;
        }

        int unfiltered = Recall(query => index.Search(query, k, efSearch: Width).Select(hit => hit.Id), _ => true);
        var allowed = corpus.Where((_, i) => i % 10 == 3).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        int filtered = Recall(query => index.Search(query, k, allowed, Width).Select(hit => hit.Id), allowed.Contains);
        foreach (var (id, _) in corpus.Where((_, i) => i % 2 == 0))
        {
            Assert.True(index.Delete(id));
        }

        bool Live(string id) => int.Parse(id.AsSpan(1), CultureInfo.InvariantCulture) % 2 == 1;
        int tombstoned = Recall(query => index.Search(query, k, efSearch: Width).Select(hit => hit.Id), Live);
        index.Compact();
        Assert.Equal(0, index.TombstoneCount);
        int compacted = Recall(query => index.Search(query, k, efSearch: Width).Select(hit => hit.Id), Live);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Uniform recall@10 out of {queries * k}: all {unfiltered}, 10% allowlist {filtered}, half deleted {tombstoned}, compacted {compacted}");

        // Floors sit about one percentage point below the measured values to absorb SIMD
        // rounding differences between CPUs. They may be raised, never lowered.
        Assert.True(unfiltered >= UniformFloors.All, $"Recall {unfiltered}");
        Assert.True(filtered >= UniformFloors.Filtered, $"Filtered recall {filtered}");
        Assert.True(tombstoned >= UniformFloors.Tombstoned, $"Tombstoned recall {tombstoned}");
        Assert.True(compacted >= UniformFloors.Compacted, $"Compacted recall {compacted}");
    }

    private static class UniformFloors
    {
        // Measured on x64: 890, 1000, 953 and 930 out of 1000.
        internal const int All = 880;
        internal const int Filtered = 990;
        internal const int Tombstoned = 943;
        internal const int Compacted = 920;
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
