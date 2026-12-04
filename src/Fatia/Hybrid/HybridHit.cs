namespace Fatia.Hybrid;

/// <summary>A hit with raw input scores, one-based input ranks, and its fusion and reranking scores.</summary>
public sealed class HybridHit
{
    internal HybridHit(string id, double? lexicalScore, int? lexicalRank,
        double? vectorScore, int? vectorRank, double fusedScore, double? rerankerScore = null)
    {
        Id = id;
        LexicalScore = lexicalScore;
        LexicalRank = lexicalRank;
        VectorScore = vectorScore;
        VectorRank = vectorRank;
        FusedScore = fusedScore;
        RerankerScore = rerankerScore;
    }

    public string Id { get; }
    public double? LexicalScore { get; }
    public int? LexicalRank { get; }
    public double? VectorScore { get; }
    public int? VectorRank { get; }
    public double FusedScore { get; }
    public double? RerankerScore { get; }

    internal HybridHit WithRerankerScore(double score) =>
        new(Id, LexicalScore, LexicalRank, VectorScore, VectorRank, FusedScore, score);
}
