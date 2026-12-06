using System.Runtime.InteropServices;
using Fatia.Extensions.AI;
using Fatia.Vectors;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;

namespace Fatia.Tests;

public sealed class VectorDataTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CollectionLifecycleAndCrudFollowTheAbstraction()
    {
        // https://learn.microsoft.com/en-us/dotnet/ai/vector-stores/manage-data
        using VectorStoreCollection<int, Item> collection = MakeCollection();
        Assert.Equal("items", collection.Name);
        Assert.False(await collection.CollectionExistsAsync(Token));
        Assert.Null(await collection.GetAsync(1, cancellationToken: Token));
        await collection.DeleteAsync(1, Token);
        await Assert.ThrowsAsync<VectorStoreException>(() => collection.UpsertAsync(New(1, "no collection", [1, 2]), Token));
        await collection.EnsureCollectionExistsAsync(Token);
        await collection.UpsertAsync([New(1, "first", [1, 2]), New(2, "second", [3, 4])], Token);
        await collection.EnsureCollectionExistsAsync(Token);
        await collection.UpsertAsync(New(1, "replacement", [5, 6]), Token);
        var first = await collection.GetAsync(1, cancellationToken: Token);
        Assert.Equal("replacement", first!.Label);
        Assert.True(first.Vector.IsEmpty);
        var batch = await Drain(collection.GetAsync([2, 99, 1, 1], new() { IncludeVectors = true }, Token));
        Assert.Equal([1, 2], batch.Select(item => item.Id).Order());
        Assert.Equal([5f, 6f], batch.Single(item => item.Id == 1).Vector.ToArray());
        await collection.DeleteAsync([2, 99, 2], Token);
        Assert.Null(await collection.GetAsync(2, cancellationToken: Token));
        await collection.EnsureCollectionDeletedAsync(Token);
        await collection.EnsureCollectionDeletedAsync(Token);
        Assert.False(await collection.CollectionExistsAsync(Token));
        await collection.EnsureCollectionExistsAsync(Token);
        Assert.Null(await collection.GetAsync(1, cancellationToken: Token));
    }

    [Fact]
    public async Task FilteredRetrievalOrdersThenPagesAndCanIncludeVectors()
    {
        // https://learn.microsoft.com/en-us/dotnet/ai/vector-stores/manage-data#retrieve-records-by-filter
        using var collection = MakeCollection();
        await collection.EnsureCollectionExistsAsync(Token);
        await collection.UpsertAsync([
            New(1, "warm", [1, 1]), New(2, "warm", [2, 2]), New(3, "cold", [3, 3]), New(4, "mild", [4, 4]),
        ], Token);
        var results = await Drain(collection.GetAsync(r => r.Label == "warm" || r.Label == "mild", 2,
            new() { Skip = 1, IncludeVectors = true, OrderBy = order => order.Ascending(r => r.Label).Descending(r => r.Id) },
            Token));
        Assert.Equal([2, 1], results.Select(item => item.Id));
        Assert.Equal([2f, 2f], results[0].Vector.ToArray());
        Assert.True(Assert.Single(await Drain(collection.GetAsync(r => r.Id == 1, 1,
            cancellationToken: Token))).Vector.IsEmpty);
    }

    [Fact]
    public async Task FilteredRetrievalUsesTheOrderDefinitionReturnedByTheCallback()
    {
        // OrderBy is a function returning an OrderByDefinition. A caller can return a reusable
        // definition instead of modifying the supplied one. ID 2 comes first in descending ID order.
        // https://source.dot.net/Microsoft.Extensions.VectorData.Abstractions/FilteredRecordRetrievalOptions.cs.html
        using var collection = MakeCollection();
        await collection.EnsureCollectionExistsAsync(Token);
        await collection.UpsertAsync([New(1, "first", [1, 0]), New(2, "second", [1, 0])], Token);
        var sort = new FilteredRecordRetrievalOptions<Item>.OrderByDefinition().Descending(row => row.Id);
        var results = await Drain(collection.GetAsync(row => row.Id > 0, 1, new() { OrderBy = _ => sort }, Token));
        Assert.Equal(2, Assert.Single(results).Id);
    }

    [Theory]
    [InlineData(VectorMetric.Dot, 2, 2)]
    [InlineData(VectorMetric.L2, 3, 3)]
    [InlineData(VectorMetric.Cosine, 1, 1)]
    public async Task SearchFiltersBeforeTopAndSkipAndAppliesInclusiveScoreThreshold(VectorMetric metric,
        double threshold, double expectedScore)
    {
        // https://learn.microsoft.com/en-us/dotnet/ai/vector-stores/vector-search
        // https://source.dot.net/Microsoft.Extensions.VectorData.Abstractions/VectorSearchOptions.cs.html
        // Query is (1,0). In dot order 4,2,0 follow the excluded score 6.
        // In L2 order 1,3,sqrt(10) follow the excluded distance 0. For cosine
        // the first two allowed points are collinear (score 1), the last is orthogonal.
        using var collection = MakeCollection(metric);
        await collection.EnsureCollectionExistsAsync(Token);
        await collection.UpsertAsync([
            New(1, "keep", [4, 0]), New(2, "keep", [2, 0]), New(3, "keep", [0, 3]),
            New(4, "exclude", [metric == VectorMetric.L2 ? 1 : 6, 0]),
        ], Token);
        var results = await Drain(collection.SearchAsync(new float[] { 1, 0 }, 5, new()
        {
            Filter = item => item.Label == "keep",
            Skip = 1,
            ScoreThreshold = threshold,
        }, Token));
        var result = Assert.Single(results);
        Assert.Equal(expectedScore, result.Score!.Value, 6);
        Assert.Equal(metric == VectorMetric.L2 ? 1 : 2, result.Record.Id);
        Assert.True(result.Record.Vector.IsEmpty);
    }

    [Fact]
    public async Task ExplicitVectorPropertySelectsTheFieldAndTextUsesTheConfiguredCache()
    {
        // https://learn.microsoft.com/en-us/dotnet/ai/vector-stores/vector-search#specify-the-vector-property
        using var generator = new TestEmbeddingGenerator(_ => [1, 0]);
        var cache = new CachedEmbeddings(generator, 2);
        using var collection = new InMemoryVectorStoreCollection<int, Item>("items", r => r.Id, r => r with { },
            [
                new(nameof(Item.Vector), 2, r => r.Vector, (r, v) => r.Vector = v),
                new(nameof(Item.Alternate), 2, r => r.Alternate, (r, v) => r.Alternate = v, embeddings: cache),
            ]);
        await collection.EnsureCollectionExistsAsync(Token);
        var a = New(1, "one", [1, 0]);
        a.Alternate = new float[] { 0, 1 };
        var b = New(2, "two", [0, 1]);
        b.Alternate = new float[] { 1, 0 };
        await collection.UpsertAsync([a, b], Token);
        for (int i = 0; i < 2; i++)
        {
            var result = Assert.Single(await Drain(collection.SearchAsync("synthetic query", 1, new()
            {
                VectorProperty = r => r.Alternate,
                IncludeVectors = true,
            }, Token)));
            Assert.Equal(2, result.Record.Id);
            Assert.Equal(1, result.Score);
            Assert.Equal([0f, 1f], result.Record.Vector.ToArray());
            Assert.Equal([1f, 0f], result.Record.Alternate.ToArray());
        }

        Assert.Equal("synthetic query", Assert.Single(Assert.Single(generator.Batches)));
        Assert.Equal(1, Assert.Single(await Drain(collection.SearchAsync((ReadOnlyMemory<float>)new float[] { 1, 0 },
            1, new() { VectorProperty = r => r.Vector }, Token))).Record.Id);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Drain(collection.SearchAsync(new float[] { 1, 0 }, 1, cancellationToken: Token)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Drain(collection.SearchAsync(new float[] { 1, 0 }, 1, new() { VectorProperty = r => r.Label }, Token)));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            Drain(collection.SearchAsync("needs a generator", 1, new() { VectorProperty = r => r.Vector }, Token)));
    }

    [Fact]
    public async Task InvalidBatchCannotPartlyUpdateAndCallersCannotMutateStoredRecords()
    {
        using var collection = MakeCollection();
        await collection.EnsureCollectionExistsAsync(Token);
        float[] input = [1, 2];
        var record = New(1, "original", input);
        await collection.UpsertAsync(record, Token);
        input[0] = 99;
        record.Label = "tampered";

        await Assert.ThrowsAsync<ArgumentException>(() => collection.UpsertAsync(
            [New(1, "replacement", [8, 9]), New(2, "invalid", [float.NaN, 0])], Token));
        Assert.Null(await collection.GetAsync(2, cancellationToken: Token));
        var result = (await collection.GetAsync(1, new() { IncludeVectors = true }, Token))!;
        Assert.Equal("original", result.Label);
        Assert.Equal([1f, 2f], result.Vector.ToArray());
        result.Label = "another mutation";
        Assert.True(MemoryMarshal.TryGetArray(result.Vector, out var storage));
        storage.Array![storage.Offset] = 77;

        // Expressions run on detached records too. A mutating predicate cannot change the stored payload.
        var filtered = await Drain(collection.SearchAsync(new float[] { 1, 0 }, 1,
            new() { Filter = item => MutatingFilter(item) }, Token));
        Assert.Equal(1, Assert.Single(filtered).Record.Id);
        result = (await collection.GetAsync(1, new() { IncludeVectors = true }, Token))!;
        Assert.Equal([1f, 2f], result.Vector.ToArray());
        Assert.Equal("original", result.Label);

        await Assert.ThrowsAsync<ArgumentException>(() => Drain(collection.SearchAsync(new float[] { 1 }, 1, cancellationToken: Token)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Drain(collection.SearchAsync(new float[] { 1, 1 }, 0, cancellationToken: Token)));
    }

    [Fact]
    public async Task CancelledAndDisposedCollectionsRejectWork()
    {
        using var collection = MakeCollection();
        await collection.EnsureCollectionExistsAsync(Token);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => collection.UpsertAsync(New(1, "cancelled", [1, 0]), cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Drain(collection.SearchAsync(new float[] { 1, 0 }, 1, cancellationToken: cancelled.Token)));
        Assert.Null(await collection.GetAsync(1, cancellationToken: Token));
        Assert.Same(collection, collection.GetService(typeof(VectorStoreCollection<int, Item>)));
        var metadata = Assert.IsType<VectorStoreCollectionMetadata>(collection.GetService(typeof(VectorStoreCollectionMetadata)));
        Assert.Equal("items", metadata.CollectionName);
        Assert.Null(collection.GetService(typeof(string)));
        Assert.Null(collection.GetService(typeof(VectorStoreCollection<int, Item>), "unknown"));
        collection.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => collection.CollectionExistsAsync(Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellingWhileTheLastRecordIsExcludedCancelsEnumeration(bool search)
    {
        // The VectorData GetAsync and SearchAsync contracts monitor the caller's
        // token for cancellation. This filter cancels deterministically during
        // the final evaluation, without producing any results to iterate over.
        // https://learn.microsoft.com/dotnet/api/microsoft.extensions.vectordata.vectorstorecollection-2
        using var collection = MakeCollection();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await collection.EnsureCollectionExistsAsync(Token);
        await collection.UpsertAsync(New(1, "excluded", [1, 0]), Token);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (search)
            {
                await using var results = collection.SearchAsync(new float[] { 1, 0 }, 1,
                    new() { Filter = _ => CancelAndExclude(cancellation) }, cancellation.Token)
                    .GetAsyncEnumerator(cancellation.Token);
                Assert.False(await results.MoveNextAsync());
            }
            else
            {
                await using var results = collection.GetAsync(_ => CancelAndExclude(cancellation), 1,
                    cancellationToken: cancellation.Token).GetAsyncEnumerator(cancellation.Token);
                Assert.False(await results.MoveNextAsync());
            }
        });
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    private static bool CancelAndExclude(CancellationTokenSource cancellation)
    {
        cancellation.Cancel();
        return false;
    }

    [Theory]
    [InlineData("key")]
    [InlineData("keys")]
    [InlineData("filter")]
    [InlineData("search")]
    public async Task CancellationDuringProjectionDoesNotPublishARecord(string operation)
    {
        // The final vector projection invokes application code before publishing a result.
        // A cancellation requested inside that callback must be observed before delivery.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var collection = new InMemoryVectorStoreCollection<int, Item>("items", r => r.Id, r => r with { },
            [new(nameof(Item.Vector), 2, r => r.Vector, (r, vector) =>
            {
                r.Vector = vector;
                if (!vector.IsEmpty)
                {
                    cancellation.Cancel();
                }
            }, VectorMetric.Dot)]);
        await collection.EnsureCollectionExistsAsync(Token);
        await collection.UpsertAsync(New(1, "match", [1, 0]), Token);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            switch (operation)
            {
                case "key":
                    await collection.GetAsync(1, new() { IncludeVectors = true }, cancellation.Token);
                    break;
                case "keys":
                    await AssertNoDelivery(collection.GetAsync([1], new() { IncludeVectors = true }, cancellation.Token));
                    break;
                case "filter":
                    await AssertNoDelivery(collection.GetAsync(r => r.Id == 1, 1, new() { IncludeVectors = true }, cancellation.Token));
                    break;
                default:
                    await AssertNoDelivery(collection.SearchAsync(new float[] { 1, 0 }, 1,
                        new() { IncludeVectors = true }, cancellation.Token));
                    break;
            }
        });
        Assert.Equal(cancellation.Token, error.CancellationToken);

        async Task AssertNoDelivery<T>(IAsyncEnumerable<T> sequence)
        {
            await using var results = sequence.GetAsyncEnumerator(cancellation.Token);
            Assert.False(await results.MoveNextAsync());
        }
    }

    [Fact]
    public async Task ParallelBatchesAndEnumerationUseConsistentSnapshots()
    {
        using var collection = MakeCollection();
        await collection.EnsureCollectionExistsAsync(Token);
        await Parallel.ForEachAsync(Enumerable.Range(1, 12), Token, async (i, token) =>
            await collection.UpsertAsync(New(i, "record", [i, 0]), token));

        await using var results = collection.SearchAsync(new float[] { 1, 0 }, 12, cancellationToken: Token)
            .GetAsyncEnumerator(Token);
        Assert.True(await results.MoveNextAsync());
        Assert.Equal(12, results.Current.Record.Id);
        await collection.EnsureCollectionDeletedAsync(Token);
        for (int id = 11; id > 0; id--)
        {
            Assert.True(await results.MoveNextAsync());
            Assert.Equal(id, results.Current.Record.Id);
        }

        Assert.False(await results.MoveNextAsync());
    }

    private static bool MutatingFilter(Item item)
    {
        item.Label = "filter mutation";
        return true;
    }

    private static InMemoryVectorStoreCollection<int, Item> MakeCollection(VectorMetric metric = VectorMetric.Dot) =>
        new("items", r => r.Id, r => r with { }, [new(nameof(Item.Vector), 2, r => r.Vector, (r, v) => r.Vector = v, metric)]);

    private static Item New(int id, string label, float[] vector) => new(id, label) { Vector = vector };

    private static async Task<List<T>> Drain<T>(IAsyncEnumerable<T> source)
    {
        var results = new List<T>();
        await foreach (var item in source.WithCancellation(Token))
        {
            results.Add(item);
        }

        return results;
    }

    private sealed record Item(int Id, string InitialLabel)
    {
        public string Label { get; set; } = InitialLabel;
        public ReadOnlyMemory<float> Vector { get; set; }
        public ReadOnlyMemory<float> Alternate { get; set; }
    }
}

internal sealed class TestEmbeddingGenerator(Func<string, float[]?> embed) : IEmbeddingGenerator<string, Embedding<float>>
{
    internal List<string[]> Batches { get; } = [];
    internal CancellationToken ObservedToken { get; private set; }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ObservedToken = cancellationToken;
        var input = values.ToArray();
        Batches.Add(input);
        var output = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string text in input)
        {
            if (embed(text) is float[] vector)
            {
                output.Add(new Embedding<float>(vector));
            }
        }

        return Task.FromResult(output);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
