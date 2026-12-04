namespace Fatia.Extensions.AI;

/// <summary>Controls how adjacent sentence windows are compared.</summary>
public sealed class SemanticChunkerOptions
{
    public SemanticChunkerOptions(SemanticThreshold threshold = SemanticThreshold.Percentile,
        double thresholdValue = 0.9, int windowRadius = 1, int batchSize = 32)
    {
        if (!Enum.IsDefined(threshold))
        {
            throw new ArgumentOutOfRangeException(nameof(threshold));
        }

        if (!double.IsFinite(thresholdValue) || thresholdValue < 0 ||
            (threshold != SemanticThreshold.StandardDeviation && thresholdValue > 1))
        {
            throw new ArgumentOutOfRangeException(nameof(thresholdValue));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(windowRadius);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        Threshold = threshold;
        ThresholdValue = thresholdValue;
        WindowRadius = windowRadius;
        BatchSize = batchSize;
    }

    public SemanticThreshold Threshold { get; }
    public double ThresholdValue { get; }
    public int WindowRadius { get; }
    public int BatchSize { get; }
}
