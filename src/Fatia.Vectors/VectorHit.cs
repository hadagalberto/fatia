namespace Fatia.Vectors;

/// <summary>A matching ID with its similarity or Euclidean distance.</summary>
public sealed class VectorHit
{
    internal VectorHit(string id, double score)
    {
        Id = id;
        Score = score;
    }

    public string Id { get; }
    public double Score { get; }
}
