namespace Fatia.Extensions.AI;

/// <summary>Threshold applied to cosine distances between adjacent sentence windows.</summary>
public enum SemanticThreshold
{
    Percentile,
    StandardDeviation,
    Gradient,
}
