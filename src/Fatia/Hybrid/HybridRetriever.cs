using Fatia.Lexical;
using Fatia.Vectors;

namespace Fatia.Hybrid;

/// <summary>Composes a lexical index and a vector index sharing the same document IDs.</summary>
public sealed class HybridRetriever
{
    private static readonly HybridOptions DefaultOptions = new();

    private readonly LexicalIndex lexical;
    private readonly IReranker? reranker;
    private readonly VectorMetric metric;
    private readonly Func<ReadOnlyMemory<float>, int, IReadOnlyList<VectorHit>> searchVectors;

    public HybridRetriever(LexicalIndex lexical, ExactVectorIndex vectors, IReranker? reranker = null)
    {
        ArgumentNullException.ThrowIfNull(lexical);
        ArgumentNullException.ThrowIfNull(vectors);
        this.lexical = lexical;
        this.reranker = reranker;
        metric = vectors.Metric;
        searchVectors = (query, limit) => vectors.Search(query.Span, limit);
    }

    private HybridRetriever(LexicalIndex lexical, VectorMetric metric,
        Func<ReadOnlyMemory<float>, int, IReadOnlyList<VectorHit>> searchVectors, IReranker? reranker)
    {
        ArgumentNullException.ThrowIfNull(lexical);
        this.lexical = lexical;
        this.reranker = reranker;
        this.metric = metric;
        this.searchVectors = searchVectors;
    }

    public static HybridRetriever WithHnsw(LexicalIndex lexical, HnswIndex vectors, IReranker? reranker = null)
    {
        ArgumentNullException.ThrowIfNull(vectors);
        return new HybridRetriever(lexical, vectors.Metric, (query, limit) => vectors.Search(query.Span, limit), reranker);
    }

    public async Task<IReadOnlyList<HybridHit>> SearchAsync(string query, ReadOnlyMemory<float> queryVector,
        int limit = 10, HybridOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= DefaultOptions;

        ScoredDocument[] lexicalHits = lexical.Search(query, options.LexicalLimit)
            .Select(hit => new ScoredDocument(hit.Id, hit.Score)).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        ScoredDocument[] vectorHits = searchVectors(queryVector, options.VectorLimit)
            .Select(hit => new ScoredDocument(hit.Id, hit.Score)).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<HybridHit> fused = options.Method == FusionMethod.ReciprocalRank
            ? Fusion.ReciprocalRank(lexicalHits, vectorHits, options.RankConstant,
                2 * options.LexicalWeight, 2 * (1 - options.LexicalWeight))
            : Fusion.ConvexCombination(lexicalHits, vectorHits, options.Method, options.LexicalWeight,
                vectorScoresAreDistances: metric == VectorMetric.L2);
        if (reranker is null || fused.Count == 0)
        {
            return fused.Take(limit).ToArray();
        }

        var candidates = fused.Take(options.RerankLimit).ToArray();
        var scores = await reranker.RerankAsync(query, Array.AsReadOnly(candidates), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (scores is null || scores.Count != candidates.Length)
        {
            throw new InvalidOperationException("The reranker must return one score for each supplied candidate.");
        }

        var byId = new Dictionary<string, double>(scores.Count, StringComparer.Ordinal);
        foreach (var score in scores)
        {
            if (string.IsNullOrEmpty(score.Id) || !double.IsFinite(score.Score) || !byId.TryAdd(score.Id, score.Score))
            {
                throw new InvalidOperationException("The reranker must return finite scores and distinct candidate IDs.");
            }
        }

        var reranked = candidates.Select(hit => byId.TryGetValue(hit.Id, out double score)
            ? hit.WithRerankerScore(score)
            : throw new InvalidOperationException("The reranker returned an unknown candidate ID."));
        return reranked.OrderByDescending(hit => hit.RerankerScore).Concat(fused.Skip(candidates.Length))
            .Take(limit).ToArray();
    }
}
