using Fatia.Vectors;

namespace Fatia.Extensions.AI;

/// <summary>Maps a named float32 vector property on a typed collection record.</summary>
public sealed class InMemoryVectorField<TRecord> where TRecord : class
{
    public InMemoryVectorField(string name, int dimensions, Func<TRecord, ReadOnlyMemory<float>> getVector,
        Action<TRecord, ReadOnlyMemory<float>> setVector, VectorMetric metric = VectorMetric.Cosine,
        CachedEmbeddings? embeddings = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);
        ArgumentNullException.ThrowIfNull(getVector);
        ArgumentNullException.ThrowIfNull(setVector);
        if (!Enum.IsDefined(metric))
        {
            throw new ArgumentOutOfRangeException(nameof(metric));
        }

        if (embeddings is not null && dimensions != embeddings.Dimensions)
        {
            throw new ArgumentException("The embedding and field dimensions must agree.", nameof(embeddings));
        }

        Name = name;
        Dimensions = dimensions;
        GetVector = getVector;
        SetVector = setVector;
        Metric = metric;
        Embeddings = embeddings;
    }

    public string Name { get; }
    public int Dimensions { get; }
    public VectorMetric Metric { get; }
    internal Func<TRecord, ReadOnlyMemory<float>> GetVector { get; }
    internal Action<TRecord, ReadOnlyMemory<float>> SetVector { get; }
    internal CachedEmbeddings? Embeddings { get; }
}
