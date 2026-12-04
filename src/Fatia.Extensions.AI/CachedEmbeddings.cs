using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Extensions.AI;

namespace Fatia.Extensions.AI;

/// <summary>Generates ordered float32 embeddings with a bounded, process-local content cache.</summary>
public sealed class CachedEmbeddings
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> generator;
    private readonly int batchSize;
    private readonly int capacity;
    private readonly Lock gate = new();
    private readonly Dictionary<string, float[]> cache = new(StringComparer.Ordinal);
    private readonly Queue<string> insertionOrder = new();

    public CachedEmbeddings(IEmbeddingGenerator<string, Embedding<float>> generator, int dimensions,
        int batchSize = 32, int capacity = 1024)
    {
        ArgumentNullException.ThrowIfNull(generator);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        this.generator = generator;
        this.batchSize = batchSize;
        this.capacity = capacity;
        Dimensions = dimensions;
    }

    public int Dimensions { get; }

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateAsync(IReadOnlyList<string> inputs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        cancellationToken.ThrowIfCancellationRequested();
        var keys = new string[inputs.Count];
        var unique = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < keys.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string text = inputs[i] ?? throw new ArgumentException("Embedding inputs cannot contain null.", nameof(inputs));
            // Hash the exact UTF-16 code units, including unpaired surrogates.
            string key = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));
            keys[i] = key;
            unique.TryAdd(key, text);
        }

        var values = new Dictionary<string, float[]>(unique.Count, StringComparer.Ordinal);
        var misses = new List<KeyValuePair<string, string>>();
        lock (gate)
        {
            foreach (var input in unique)
            {
                if (cache.TryGetValue(input.Key, out var vector))
                {
                    values.Add(input.Key, vector);
                }
                else
                {
                    misses.Add(input);
                }
            }
        }

        foreach (var batch in misses.Chunk(batchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] texts = Array.ConvertAll(batch, input => input.Value);
            var embeddings = await generator.GenerateAsync(texts, cancellationToken: cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (embeddings is null || embeddings.Count != batch.Length)
            {
                throw new InvalidOperationException("The generator must return one embedding per input.");
            }

            for (int i = 0; i < batch.Length; i++)
            {
                var embedding = embeddings[i];
                if (embedding is null || embedding.Vector.Length != Dimensions)
                {
                    throw new InvalidOperationException("The generator returned a missing embedding or incorrect dimensions.");
                }

                var vector = embedding.Vector.ToArray();
                if (!Array.TrueForAll(vector, float.IsFinite))
                {
                    throw new InvalidOperationException("The generator returned a non-finite embedding.");
                }

                values.Add(batch[i].Key, vector);
            }
        }

        var result = new ReadOnlyMemory<float>[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result[i] = (float[])values[keys[i]].Clone();
        }

        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var miss in misses)
            {
                if (cache.TryAdd(miss.Key, values[miss.Key]))
                {
                    insertionOrder.Enqueue(miss.Key);
                    if (cache.Count > capacity)
                    {
                        cache.Remove(insertionOrder.Dequeue());
                    }
                }
            }
        }

        return result;
    }
}
