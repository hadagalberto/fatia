using System.Runtime.InteropServices;
using Fatia.Extensions.AI;

namespace Fatia.Tests;

public sealed class CachedEmbeddingsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BatchesOnlyUniqueMissesAndReturnsVectorsInInputOrder()
    {
        // The fake embeds length and first UTF-16 code unit. The expected vectors follow directly.
        using var generator = new TestEmbeddingGenerator(text => [text.Length, text[0]]);
        var cache = new CachedEmbeddings(generator, 2, batchSize: 2);
        var vectors = await cache.GenerateAsync(["amber", "blue", "amber", "cyan"], Token);
        Assert.Equal([5f, 'a'], vectors[0].ToArray());
        Assert.Equal([4f, 'b'], vectors[1].ToArray());
        Assert.Equal([5f, 'a'], vectors[2].ToArray());
        Assert.Equal([4f, 'c'], vectors[3].ToArray());
        Assert.Equal(["amber", "blue"], generator.Batches[0]);
        Assert.Equal(["cyan"], generator.Batches[1]);
        Assert.Equal(Token, generator.ObservedToken);
        var cached = await cache.GenerateAsync(["blue"], Token);
        Assert.Equal([4f, 'b'], Assert.Single(cached).ToArray());
        Assert.Empty(await cache.GenerateAsync([], Token));
        Assert.Equal(2, generator.Batches.Count);
    }

    [Fact]
    public async Task ExactUtf16ContentHasIndependentEntriesAndCopiesIsolateTheCache()
    {
        // A replacement encoding would map both lone surrogate halves and U+FFFD to the same byte string.
        float[] shared = [7];
        using var generator = new TestEmbeddingGenerator(text => text == "mutable" ? shared : [text[0]]);
        var cache = new CachedEmbeddings(generator, 1);
        var vectors = await cache.GenerateAsync(["\ud800", "\ud801", "\ufffd", "mutable", "mutable"], Token);
        Assert.Equal([(float)0xd800, (float)0xd801, (float)0xfffd],
            new[] { vectors[0].Span[0], vectors[1].Span[0], vectors[2].Span[0] });
        Assert.True(MemoryMarshal.TryGetArray(vectors[3], out var segment));
        segment.Array![segment.Offset] = 77;
        shared[0] = 99;
        Assert.Equal(7, vectors[4].Span[0]);
        Assert.Equal(7, Assert.Single(await cache.GenerateAsync(["mutable"], Token)).Span[0]);
        Assert.Equal(4, Assert.Single(generator.Batches).Length);
    }

    [Fact]
    public async Task EvictsOldestEntriesAtCapacity()
    {
        using var generator = new TestEmbeddingGenerator(text => [text[0]]);
        var cache = new CachedEmbeddings(generator, 1, capacity: 2);
        var vectors = await cache.GenerateAsync(["a", "b", "c"], Token);
        Assert.Equal((float)'a', vectors[0].Span[0]);
        await cache.GenerateAsync(["b", "c"], Token);
        await cache.GenerateAsync(["a"], Token);
        Assert.Equal(2, generator.Batches.Count);
        Assert.Equal("a", Assert.Single(generator.Batches[1]));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("dimension")]
    [InlineData("non-finite")]
    public async Task FailedBatchesDoNotPopulateTheCacheAndCanBeRetried(string failure)
    {
        bool fail = true;
        using var generator = new TestEmbeddingGenerator(text => !fail || text == "valid" ? [1, 0] : failure switch
        {
            "missing" => null,
            "dimension" => [1],
            _ => [float.PositiveInfinity, 0],
        });
        var cache = new CachedEmbeddings(generator, 2, batchSize: 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GenerateAsync(["valid", "broken"], Token));
        fail = false;
        Assert.Equal(2, (await cache.GenerateAsync(["valid", "broken"], Token)).Count);
        Assert.Equal(["valid", "broken", "valid", "broken"], generator.Batches.SelectMany(batch => batch));
    }

    [Fact]
    public async Task CancellationAndInvalidInputsDoNotPopulateTheCache()
    {
        using var cancelled = new CancellationTokenSource();
        bool cancel = true;
        using var generator = new TestEmbeddingGenerator(_ =>
        {
            if (cancel)
            {
                cancelled.Cancel();
            }

            return [1];
        });
        var cache = new CachedEmbeddings(generator, 1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GenerateAsync(["text"], cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GenerateAsync([], cancelled.Token));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.GenerateAsync(["text", null!], Token));
        cancel = false;
        Assert.Equal(1, Assert.Single(await cache.GenerateAsync(["text"], Token)).Span[0]);
        Assert.Equal(2, generator.Batches.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => new CachedEmbeddings(generator, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CachedEmbeddings(generator, 1, batchSize: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CachedEmbeddings(generator, 1, capacity: 0));
    }
}
