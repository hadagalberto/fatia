using Fatia.Hybrid;
using Fatia.Lexical;
using Fatia.Vectors;

namespace Fatia.Tests;

public sealed class HybridTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void WeightedRrfUsesOneBasedRanksAndOrdinalFusedTies()
    {
        // Cormack et al., section 1: https://cormack.uwaterloo.ca/cormack/cormacksigir09-rrf.pdf
        // With k=1 and weights 2 and 1, b gets 2/3+1/2; a gets 2/2; c gets 1/3.
        var hits = Fusion.ReciprocalRank([new("a", 100), new("b", 9)], [new("b", 0.9), new("c", 0.1)],
            rankConstant: 1, lexicalWeight: 2, vectorWeight: 1);
        Assert.Equal(["b", "a", "c"], hits.Select(hit => hit.Id));
        Assert.Equal(7d / 6, hits[0].FusedScore, 14);
        Assert.Equal(1, hits[1].FusedScore);
        Assert.Equal(1d / 3, hits[2].FusedScore, 14);
        Assert.Equal(2, hits[0].LexicalRank);
        Assert.Equal(1, hits[0].VectorRank);
        Assert.Equal(9d, hits[0].LexicalScore);
        Assert.Equal(0.9, hits[0].VectorScore);
        Assert.Null(hits[2].LexicalRank);
        Assert.Null(hits[1].VectorScore);

        Assert.Equal(["a", "z"], Fusion.ReciprocalRank([new("z", 1)], [new("a", 1)]).Select(hit => hit.Id));
        Assert.Equal(1d / 61, Assert.Single(Fusion.ReciprocalRank([new("a", 1)], [])).FusedScore);
        Assert.Equal("a", Assert.Single(Fusion.ReciprocalRank([new("a", 1)], [new("z", 1)], vectorWeight: 0)).Id);
    }

    [Theory]
    [InlineData(FusionMethod.MinMax)]
    [InlineData(FusionMethod.ZScore)]
    public void ConvexCombinationNormalizesEachSourceAndHandlesMissingScores(FusionMethod method)
    {
        // Bruch et al. https://arxiv.org/abs/2210.11934
        // Min-max maps each pair to [1,0]. Population z-score maps to [1,-1].
        // The vector input is L2 distance (lower first), so its best value must normalize to 1.
        var hits = Fusion.ConvexCombination([new("a", 6), new("b", 2)], [new("b", 10), new("c", 30)],
            normalization: method, lexicalWeight: 0.25, vectorScoresAreDistances: true);
        Assert.Equal(["b", "a", "c"], hits.Select(hit => hit.Id));
        Assert.Equal(method == FusionMethod.MinMax ? 0.75 : 0.5, hits[0].FusedScore);
        Assert.Equal(0.25, hits[1].FusedScore);
        Assert.Equal(method == FusionMethod.MinMax ? 0 : -0.75, hits[2].FusedScore);
        Assert.Equal(10d, hits[0].VectorScore);

        // The endpoints normalize just as [1,-1]. Direct subtraction would overflow.
        hits = Fusion.ConvexCombination([new("high", double.MaxValue), new("low", -double.MaxValue)],
            [new("high", 3), new("low", 3)], method);
        Assert.Equal(0.5, hits[0].FusedScore);
        Assert.Equal(method == FusionMethod.MinMax ? 0 : -0.5, hits[1].FusedScore);
        Assert.Equal(0, Assert.Single(Fusion.ConvexCombination([], [new("x", 9)], method)).FusedScore);
        Assert.Empty(Fusion.ConvexCombination([], [], method));
    }

    [Fact]
    public void InvalidScoresAndConfigurationsCannotPoisonFusion()
    {
        Assert.Throws<ArgumentException>(() => Fusion.ReciprocalRank([new("a", 2), new("a", 1)], []));
        Assert.Throws<ArgumentException>(() => Fusion.ConvexCombination([], [new("a", double.NaN)]));
        Assert.Throws<ArgumentException>(() => Fusion.ConvexCombination([new("", 3)], []));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fusion.ReciprocalRank([], [], rankConstant: -1));
        Assert.Throws<ArgumentException>(() => Fusion.ReciprocalRank([], [], lexicalWeight: 0, vectorWeight: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fusion.ReciprocalRank([], [], lexicalWeight: double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fusion.ConvexCombination([], [], lexicalWeight: 1.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fusion.ConvexCombination([], [], FusionMethod.ReciprocalRank));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HybridOptions(lexicalLimit: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HybridOptions(vectorLimit: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HybridOptions(rerankLimit: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HybridOptions(method: (FusionMethod)99));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetrievesFromBothIndexesAndReranksOnlyTheConfiguredPrefix(bool useGraph)
    {
        var lexical = MakeLexical();
        // Query (0,0) gives L2 distances 0, 1, 2. BM25 ranks 'both' then 'lexical'
        // because the matching term occurs equally often but the first field is shorter.
        var exact = new ExactVectorIndex(2, VectorMetric.L2);
        var graph = new HnswIndex(2, VectorMetric.L2);
        foreach (var (id, vector) in new (string, float[])[] { ("vector", [0, 0]), ("both", [1, 0]), ("other", [2, 0]) })
        {
            exact.Add(id, vector);
            graph.Add(id, vector);
        }

        var reranker = new FakeReranker(hits => [new(hits[1].Id, 8), new(hits[0].Id, -2)]);
        var retriever = useGraph ? HybridRetriever.WithHnsw(lexical, graph, reranker) : new HybridRetriever(lexical, exact, reranker);
        var hits = await retriever.SearchAsync("quartz", new float[] { 0, 0 }, limit: 3,
            options: new HybridOptions(lexicalLimit: 2, vectorLimit: 2, rerankLimit: 2), cancellationToken: Token);
        Assert.Equal(["vector", "both", "lexical"], hits.Select(hit => hit.Id));
        Assert.Equal("quartz", reranker.Query);
        Assert.Equal(Token, reranker.Token);
        Assert.Equal([8d, -2d, null], hits.Select(hit => hit.RerankerScore));
        Assert.Equal(1d / 61, hits[0].FusedScore, 14);
        Assert.Equal(1d / 61 + 1d / 62, hits[1].FusedScore, 14);
        Assert.Equal(1d / 62, hits[2].FusedScore, 14);
        Assert.Equal(1d, hits[1].VectorScore);
        Assert.Equal(1, hits[1].LexicalRank);
        Assert.Equal(2, hits[1].VectorRank);
        // With N=2, df=2, document length 1 and average length 2:
        // IDF=ln(1.2); saturation=(1.2+1)/(1+1.2*(0.25+0.75/2)).
        Assert.Equal(Math.Log(1.2) * 2.2 / 1.75, hits[1].LexicalScore!.Value, 13);

        hits = await retriever.SearchAsync("quartz", new float[] { 0, 0 }, limit: 2,
            options: new HybridOptions(FusionMethod.MinMax, lexicalLimit: 2, vectorLimit: 2, rerankLimit: 2),
            cancellationToken: Token);
        Assert.All(hits, hit => Assert.Equal(0.5, hit.FusedScore));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    [InlineData("non-finite")]
    public async Task RerankerCannotInjectOrRemoveCandidates(string problem)
    {
        var reranker = new FakeReranker(hits => problem switch
        {
            "missing" => [new(hits[0].Id, 2)],
            "duplicate" => [new(hits[0].Id, 2), new(hits[0].Id, 1)],
            "foreign" => [new(hits[0].Id, 2), new("injected", 3)],
            _ => [new(hits[0].Id, 2), new(hits[1].Id, double.NaN)],
        });
        var retriever = new HybridRetriever(MakeLexical(), new ExactVectorIndex(1), reranker);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            retriever.SearchAsync("quartz", new float[] { 1 }, cancellationToken: Token));
    }

    [Fact]
    public async Task EmptyCandidatesAndCancellationDoNotCallReranker()
    {
        var retriever = new HybridRetriever(MakeLexical(), new ExactVectorIndex(1),
            new FakeReranker(_ => throw new InvalidOperationException()));
        Assert.Empty(await retriever.SearchAsync("unmatched", new float[] { 1 }, cancellationToken: Token));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            retriever.SearchAsync("quartz", new float[] { 1 }, cancellationToken: cancellation.Token));
    }

    private static LexicalIndex MakeLexical()
    {
        var index = new LexicalIndex();
        index.Add("both", new Dictionary<string, string> { ["body"] = "quartz" });
        index.Add("lexical", new Dictionary<string, string> { ["body"] = "blue quartz stone" });
        return index;
    }

    private sealed class FakeReranker(Func<IReadOnlyList<HybridHit>, IReadOnlyList<ScoredDocument>> score) : IReranker
    {
        internal string? Query { get; private set; }
        internal CancellationToken Token { get; private set; }

        public ValueTask<IReadOnlyList<ScoredDocument>> RerankAsync(string query,
            IReadOnlyList<HybridHit> candidates, CancellationToken cancellationToken = default)
        {
            Query = query;
            Token = cancellationToken;
            return ValueTask.FromResult(score(candidates));
        }
    }
}
