namespace Fatia.Hybrid;

public interface IReranker
{
    /// <summary>Returns one finite score per supplied candidate. Higher scores rank first.</summary>
    ValueTask<IReadOnlyList<ScoredDocument>> RerankAsync(string query, IReadOnlyList<HybridHit> candidates,
        CancellationToken cancellationToken = default);
}
