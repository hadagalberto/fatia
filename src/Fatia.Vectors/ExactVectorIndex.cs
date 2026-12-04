namespace Fatia.Vectors;

/// <summary>In-memory exhaustive float32 vector search with a bounded top-k heap.</summary>
public sealed class ExactVectorIndex
{
    private readonly Lock gate = new();
    private readonly List<(string Id, VectorData Vector)> entries = [];
    private readonly HashSet<string> identifiers = new(StringComparer.Ordinal);

    public ExactVectorIndex(int dimensions, VectorMetric metric = VectorMetric.Cosine)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);
        if (!Enum.IsDefined(metric))
        {
            throw new ArgumentOutOfRangeException(nameof(metric));
        }

        Dimensions = dimensions;
        Metric = metric;
    }

    public int Dimensions { get; }
    public VectorMetric Metric { get; }
    public int Count
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    public void Add(string id, ReadOnlySpan<float> vector)
    {
        VectorData.ValidateId(id);
        var data = VectorData.Prepare(vector, Dimensions, Metric);
        lock (gate)
        {
            if (!identifiers.Add(id))
            {
                throw new ArgumentException("The vector ID already exists.", nameof(id));
            }

            entries.Add((id, data));
        }
    }

    public IReadOnlyList<VectorHit> Search(ReadOnlySpan<float> query, int limit = 10, int maxDegreeOfParallelism = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDegreeOfParallelism);
        var vector = VectorData.Prepare(query, Dimensions, Metric);
        lock (gate)
        {
            int workers = Math.Min(maxDegreeOfParallelism, entries.Count);
            if (workers <= 1)
            {
                return Array.ConvertAll(SearchRange(0, entries.Count), hit => hit.ToHit(Metric));
            }

            var local = new Neighbor[workers][];
            Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, worker =>
            {
                int start = (int)((long)entries.Count * worker / workers);
                int end = (int)((long)entries.Count * (worker + 1) / workers);
                local[worker] = SearchRange(start, end);
            });

            var top = new NeighborHeap(limit);
            foreach (var partition in local)
            {
                foreach (var candidate in partition)
                {
                    top.Add(candidate);
                }
            }

            return Array.ConvertAll(top.DrainBestFirst(), hit => hit.ToHit(Metric));
        }

        Neighbor[] SearchRange(int start, int end)
        {
            var top = new NeighborHeap(limit);
            for (int i = start; i < end; i++)
            {
                var (id, entry) = entries[i];
                top.Add(new Neighbor(id, vector.Cost(entry, Metric)));
            }

            return top.DrainBestFirst();
        }
    }
}
