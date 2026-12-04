namespace Fatia.Vectors;

/// <summary>Controls HNSW graph construction, search breadth and storage.</summary>
public sealed class HnswOptions
{
    public HnswOptions(int m = 16, int efConstruction = 100, int efSearch = 64, int seed = 42, bool useInt8 = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(m, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(m, 128);
        ArgumentOutOfRangeException.ThrowIfLessThan(efConstruction, m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(efSearch);
        M = m;
        EfConstruction = efConstruction;
        EfSearch = efSearch;
        Seed = seed;
        UseInt8 = useInt8;
    }

    public int M { get; }
    public int EfConstruction { get; }
    public int EfSearch { get; }
    public int Seed { get; }
    public bool UseInt8 { get; }
}
