using System.Text;
using Fatia.Extensions.AI;
using Microsoft.Extensions.AI;

namespace Fatia.Tests;

public sealed class SemanticChunkerTests
{
    [Theory]
    [InlineData(SemanticThreshold.Percentile, 0.5)]
    [InlineData(SemanticThreshold.StandardDeviation, 0.5)]
    [InlineData(SemanticThreshold.Gradient, 0.5)]
    public async Task TopicBreakPreservesOffsetsAndMetadata(SemanticThreshold threshold, double value)
    {
        // A and B have vector (1,0). C and D have (0,1). The gaps are [0,1,0],
        // whose median is 0, mean 1/3, population deviation sqrt(2)/3, and
        // consecutive gradients [1,-1]. Each rule selects only the middle gap.
        const string source = "Ações 😀. Bairro! Códigos? Dados.";
        using var fake = new FakeEmbeddingGenerator(text => text[0] is 'A' or 'B' ? [1, 0] : [0, 1]);
        var chunker = new SemanticChunker(fake, new SemanticChunkerOptions(threshold: threshold,
            thresholdValue: value, windowRadius: 0, batchSize: 2), SentenceLanguage.Portuguese);
        var chunks = await chunker.SplitAsync(source, new ChunkOptions(200)
        {
            IncludeUtf8Offsets = true,
            SourceId = "synthetic",
            Page = 3,
            Overlap = 5,
        }, TestContext.Current.CancellationToken);
        Assert.Equal(["Ações 😀. Bairro! ", "Códigos? Dados."], chunks.Select(chunk => chunk.Text));
        Assert.Equal([2, 2], fake.Batches.Select(batch => batch.Length));
        for (int i = 0; i < chunks.Count; i++)
        {
            Chunk chunk = chunks[i];
            Assert.Equal(i, chunk.Ordinal);
            Assert.Equal("synthetic", chunk.SourceId);
            Assert.Equal(3, chunk.Page);
            Assert.Equal(source[chunk.Start..chunk.End], chunk.Text);
            Assert.Equal(Encoding.UTF8.GetByteCount(source.AsSpan(0, chunk.Start)), chunk.Utf8Start);
            Assert.Equal(Encoding.UTF8.GetByteCount(source.AsSpan(0, chunk.End)), chunk.Utf8End);
        }
    }

    [Fact]
    public async Task EmbedsClippedSentenceWindowsAndFallsBackToSizeBudget()
    {
        const string source = "Alpha. Beta. Gamma.";
        using var fake = new FakeEmbeddingGenerator(_ => [1, 0]);
        var chunker = new SemanticChunker(fake, new SemanticChunkerOptions(windowRadius: 1, batchSize: 10));
        var chunks = await chunker.SplitAsync(source, new ChunkOptions(7), TestContext.Current.CancellationToken);
        Assert.Equal(["Alpha. Beta. ", source, "Beta. Gamma."], Assert.Single(fake.Batches));
        Assert.Equal(["Alpha. ", "Beta. ", "Gamma."], chunks.Select(chunk => chunk.Text));

        Assert.Empty(await chunker.SplitAsync("", new ChunkOptions(7), TestContext.Current.CancellationToken));
        Assert.Equal("👩‍💻", Assert.Single(await chunker.SplitAsync("👩‍💻", new ChunkOptions(1),
            TestContext.Current.CancellationToken)).Text);
        Assert.Single(fake.Batches);
    }

    [Fact]
    public async Task PopulationDeviationAndPercentileHandleConstantScores()
    {
        using var fake = new FakeEmbeddingGenerator(_ => [float.Epsilon, 0]);
        foreach (SemanticThreshold threshold in Enum.GetValues<SemanticThreshold>())
        {
            var chunker = new SemanticChunker(fake, new SemanticChunkerOptions(threshold));
            Assert.Equal("One. Two. Three.", Assert.Single(await chunker.SplitAsync("One. Two. Three.",
                new ChunkOptions(99), TestContext.Current.CancellationToken)).Text);
        }
    }

    [Theory]
    [InlineData(SemanticThreshold.Percentile)]
    [InlineData(SemanticThreshold.StandardDeviation)]
    [InlineData(SemanticThreshold.Gradient)]
    public async Task PositiveRescalingCannotCreateATopicBreak(SemanticThreshold threshold)
    {
        // Every vector points in direction (1,1). Normalizing removes the scale,
        // giving cosine 1 and distances and distance gradients all equal to zero.
        const string source = "First. Second. Third. Fourth.";
        using var fake = new FakeEmbeddingGenerator(text => text[0] == 'F' ? [3, 3] : [1, 1]);
        var chunker = new SemanticChunker(fake, new SemanticChunkerOptions(threshold, thresholdValue: 0.5,
            windowRadius: 0, batchSize: 2));
        var chunks = await chunker.SplitAsync(source, new ChunkOptions(source.Length), TestContext.Current.CancellationToken);
        Assert.Equal(source, Assert.Single(chunks).Text);
    }

    [Fact]
    public async Task CancellationReachesGeneratorAndPrecancelledRequestsDoNotEmbed()
    {
        using var cancellation = new CancellationTokenSource();
        using var fake = new FakeEmbeddingGenerator(_ => { cancellation.Cancel(); return [1, 0]; });
        var chunker = new SemanticChunker(fake, new SemanticChunkerOptions(batchSize: 1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await chunker.SplitAsync("First. Second.", new ChunkOptions(10), cancellation.Token));
        Assert.Equal(cancellation.Token, fake.ObservedToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await chunker.SplitAsync("", new ChunkOptions(10), cancellation.Token));
        Assert.Single(fake.Batches);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("zero")]
    [InlineData("nan")]
    [InlineData("dimension change")]
    public async Task RejectsBrokenGeneratorResponses(string failure)
    {
        using var fake = new FakeEmbeddingGenerator(text =>
            text.StartsWith("First", StringComparison.Ordinal) ? [1, 0] : failure switch
            {
                "missing" => null,
                "empty" => [],
                "zero" => [0, 0],
                "nan" => [float.NaN, 1],
                _ => [1, 2, 3],
            });
        var chunker = new SemanticChunker(fake, new SemanticChunkerOptions(windowRadius: 0, batchSize: 1));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await chunker.SplitAsync("First. Second.", new ChunkOptions(20), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InvalidOptionsFailBeforeEmbedding()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemanticChunkerOptions((SemanticThreshold)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemanticChunkerOptions(thresholdValue: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemanticChunkerOptions(thresholdValue: 1.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemanticChunkerOptions(thresholdValue: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemanticChunkerOptions(windowRadius: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemanticChunkerOptions(batchSize: 0));
        Assert.Throws<ArgumentNullException>(() => new SemanticChunker(null!));
        using var fake = new FakeEmbeddingGenerator(_ => [1, 0]);
        var chunker = new SemanticChunker(fake);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await chunker.SplitAsync("A word. Another.", new ChunkOptions(1) { Overlap = 1 },
                TestContext.Current.CancellationToken));
        Assert.Empty(fake.Batches);
    }

    // GenerateAsync preserves input order and receives the caller's token per
    // https://learn.microsoft.com/dotnet/api/microsoft.extensions.ai.iembeddinggenerator-2.generateasync
    [Fact]
    public async Task CancellationDuringTheFinalChunkPreventsReturningIt()
    {
        // A single sentence never calls the provider. The custom metric cancels during
        // chunking, so SplitAsync must observe cancellation before returning the result.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var fake = new FakeEmbeddingGenerator(_ => [1, 0]);
        var chunker = new SemanticChunker(fake);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chunker.SplitAsync("Quartz.",
            new ChunkOptions(20) { LengthFunction = new CancellingLength(cancellation) }, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Empty(fake.Batches);
    }

    private sealed class CancellingLength(CancellationTokenSource cancellation) : ILengthFunction
    {
        public int GetLength(ReadOnlySpan<char> text)
        {
            cancellation.Cancel();
            return text.Length;
        }
    }

    private sealed class FakeEmbeddingGenerator(Func<string, float[]?> embed) : IEmbeddingGenerator<string, Embedding<float>>
    {
        internal List<string[]> Batches { get; } = [];
        internal CancellationToken ObservedToken { get; private set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            ObservedToken = cancellationToken;
            string[] inputs = values.ToArray();
            Batches.Add(inputs);
            var batch = new GeneratedEmbeddings<Embedding<float>>();
            foreach (string input in inputs)
            {
                if (embed(input) is float[] vector)
                {
                    batch.Add(new Embedding<float>(vector));
                }
            }

            return Task.FromResult(batch);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
