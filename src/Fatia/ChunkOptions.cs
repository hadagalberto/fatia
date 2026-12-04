namespace Fatia;

/// <summary>Controls the measurement, overlap and source metadata of a split.</summary>
public sealed class ChunkOptions
{
    public ChunkOptions(int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);
        MaxLength = maxLength;
    }

    public int MaxLength { get; }
    public int Overlap { get; init; }
    public ILengthFunction LengthFunction { get; init; } = LengthFunctions.Characters;
    public bool IncludeUtf8Offsets { get; init; }
    public string? SourceId { get; init; }
    public int? Page { get; init; }
}
