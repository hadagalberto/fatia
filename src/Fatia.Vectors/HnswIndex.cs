namespace Fatia.Vectors;

/// <summary>Incremental in-memory HNSW index with optional int8 vector storage.</summary>
public sealed partial class HnswIndex
{
    private const int MaximumLevel = 32;
    private readonly Lock gate = new();
    private List<Node> nodes = [];
    private Dictionary<string, int> live = new(StringComparer.Ordinal);
    private int entryPoint = -1;
    private ulong randomState;

    public HnswIndex(int dimensions, VectorMetric metric = VectorMetric.Cosine, HnswOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);
        if (!Enum.IsDefined(metric))
        {
            throw new ArgumentOutOfRangeException(nameof(metric));
        }

        Dimensions = dimensions;
        Metric = metric;
        Options = options ?? new HnswOptions();
        randomState = unchecked((uint)Options.Seed);
    }

    public int Dimensions { get; }
    public VectorMetric Metric { get; }
    public HnswOptions Options { get; }

    public int Count
    {
        get
        {
            lock (gate)
            {
                return live.Count;
            }
        }
    }

    public int TombstoneCount
    {
        get
        {
            lock (gate)
            {
                return nodes.Count - live.Count;
            }
        }
    }

    public void Add(string id, ReadOnlySpan<float> vector)
    {
        VectorData.ValidateId(id);
        var data = VectorData.Prepare(vector, Dimensions, Metric, Options.UseInt8);
        lock (gate)
        {
            if (live.ContainsKey(id))
            {
                throw new ArgumentException("The vector ID already exists.", nameof(id));
            }

            Insert(id, data);
        }
    }

    public bool Delete(string id)
    {
        VectorData.ValidateId(id);
        lock (gate)
        {
            if (!live.Remove(id, out int ordinal))
            {
                return false;
            }

            nodes[ordinal].Deleted = true;
            return true;
        }
    }

    /// <summary>Rebuilds the graph from live vectors in insertion order and releases tombstones.</summary>
    public void Compact()
    {
        lock (gate)
        {
            if (nodes.Count == live.Count)
            {
                return;
            }

            var rebuilt = new HnswIndex(Dimensions, Metric, Options);
            foreach (var node in nodes)
            {
                if (!node.Deleted)
                {
                    rebuilt.Insert(node.Id, node.Vector);
                }
            }

            nodes = rebuilt.nodes;
            live = rebuilt.live;
            entryPoint = rebuilt.entryPoint;
            randomState = rebuilt.randomState;
        }
    }

    /// <summary>Searches the graph and optionally restricts results to an ordinal allowlist of live IDs.</summary>
    public IReadOnlyList<VectorHit> Search(ReadOnlySpan<float> query, int limit = 10,
        IEnumerable<string>? allowedIds = null, int? efSearch = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        int width = efSearch ?? Options.EfSearch;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width, nameof(efSearch));
        var vector = VectorData.Prepare(query, Dimensions, Metric);
        var allowed = allowedIds is null ? null : new HashSet<string>(allowedIds, StringComparer.Ordinal);
        lock (gate)
        {
            if (live.Count == 0 || (allowed is not null && !allowed.Any(live.ContainsKey)))
            {
                return [];
            }

            Neighbor entry = Descend(vector, 0);
            var found = SearchLayer(vector, [entry], Math.Max(width, limit), 0, liveOnly: true, allowed);
            int count = Math.Min(found.Length, limit);
            var hits = new VectorHit[count];
            for (int i = 0; i < count; i++)
            {
                hits[i] = found[i].ToHit(Metric);
            }

            return hits;
        }
    }

    // Algorithms 1–5 in Malkov & Yashunin, https://arxiv.org/abs/1603.09320.
    private void Insert(string id, VectorData vector)
    {
        int ordinal = nodes.Count;
        int level = NextLevel();
        var node = new Node(id, vector, level);
        if (entryPoint >= 0)
        {
            int top = nodes[entryPoint].Level;
            Neighbor[] entries = [Descend(vector, level)];
            nodes.Add(node);
            for (int layer = Math.Min(level, top); layer >= 0; layer--)
            {
                entries = SearchLayer(vector, entries, Options.EfConstruction, layer);
                foreach (int selected in SelectNeighbors(entries, Options.M))
                {
                    node.Links[layer].Add(selected);
                    var neighbor = nodes[selected];
                    var links = neighbor.Links[layer];
                    links.Add(ordinal);
                    int capacity = LayerCapacity(layer);
                    if (links.Count > capacity)
                    {
                        var candidates = new Neighbor[links.Count];
                        for (int i = 0; i < candidates.Length; i++)
                        {
                            candidates[i] = Score(neighbor.Vector, links[i]);
                        }

                        Array.Sort(candidates, Neighbor.BestFirst);
                        neighbor.Links[layer] = SelectNeighbors(candidates, capacity);
                    }
                }
            }
        }
        else
        {
            nodes.Add(node);
        }

        live.Add(id, ordinal);
        if (entryPoint < 0 || level > nodes[entryPoint].Level)
        {
            entryPoint = ordinal;
        }
    }

    private Neighbor Descend(VectorData vector, int stopLevel)
    {
        var best = Score(vector, entryPoint);
        for (int layer = nodes[entryPoint].Level; layer > stopLevel; layer--)
        {
            int previous;
            do
            {
                previous = best.Ordinal;
                foreach (int ordinal in nodes[previous].Links[layer])
                {
                    var candidate = Score(vector, ordinal);
                    if (Neighbor.Compare(candidate, best) < 0)
                    {
                        best = candidate;
                    }
                }
            }
            while (best.Ordinal != previous);
        }

        return best;
    }

    private Neighbor[] SearchLayer(VectorData vector, ReadOnlySpan<Neighbor> entries, int width, int layer,
        bool liveOnly = false, HashSet<string>? allowed = null)
    {
        var visited = new HashSet<int>();
        var frontier = new PriorityQueue<Neighbor, Neighbor>(Neighbor.BestFirst);
        var best = new NeighborHeap(width);
        foreach (var entry in entries)
        {
            visited.Add(entry.Ordinal);
            Enqueue(entry);
        }

        while (frontier.TryDequeue(out var current, out _))
        {
            if (!best.CoversDistance(current.Cost))
            {
                break;
            }

            foreach (int ordinal in nodes[current.Ordinal].Links[layer])
            {
                if (visited.Add(ordinal))
                {
                    var candidate = Score(vector, ordinal);
                    if (best.CoversDistance(candidate.Cost))
                    {
                        Enqueue(candidate);
                    }
                }
            }
        }

        return best.DrainBestFirst();

        void Enqueue(Neighbor candidate)
        {
            frontier.Enqueue(candidate, candidate);
            if (!liveOnly || (!nodes[candidate.Ordinal].Deleted && (allowed is null || allowed.Contains(candidate.Id))))
            {
                best.Add(candidate);
            }
        }
    }

    private List<int> SelectNeighbors(Neighbor[] candidates, int capacity)
    {
        var selected = new List<int>(Math.Min(capacity, candidates.Length));
        var rejected = new List<int>();
        foreach (var candidate in candidates)
        {
            var vector = nodes[candidate.Ordinal].Vector;
            bool diverse = true;
            foreach (int ordinal in selected)
            {
                if (vector.Cost(nodes[ordinal].Vector, Metric) < candidate.Cost)
                {
                    diverse = false;
                    break;
                }
            }

            if (diverse)
            {
                selected.Add(candidate.Ordinal);
                if (selected.Count == capacity)
                {
                    return selected;
                }
            }
            else
            {
                rejected.Add(candidate.Ordinal);
            }
        }

        selected.AddRange(rejected.Take(capacity - selected.Count));
        return selected;
    }

    private Neighbor Score(VectorData query, int ordinal)
    {
        var node = nodes[ordinal];
        return new Neighbor(node.Id, query.Cost(node.Vector, Metric), ordinal);
    }

    private int LayerCapacity(int layer) => layer == 0 ? 2 * Options.M : Options.M;

    private int NextLevel()
    {
        // Geometric distribution with promotion probability 1/M. Integer
        // comparisons avoid platform-dependent log rounding at level boundaries.
        ulong cutoff = ulong.MaxValue / (uint)Options.M;
        int level = 0;
        while (level < MaximumLevel && NextRandom() < cutoff)
        {
            level++;
        }

        return level;
    }

    private ulong NextRandom()
    {
        // SplitMix64, https://prng.di.unimi.it/splitmix64.c
        unchecked
        {
            ulong value = randomState += 0x9e3779b97f4a7c15UL;
            value = (value ^ (value >> 30)) * 0xbf58476d1ce4e5b9UL;
            value = (value ^ (value >> 27)) * 0x94d049bb133111ebUL;
            return value ^ (value >> 31);
        }
    }

    private sealed class Node
    {
        internal Node(string id, VectorData vector, int level)
        {
            Id = id;
            Vector = vector;
            Links = new List<int>[level + 1];
            for (int i = 0; i < Links.Length; i++)
            {
                Links[i] = [];
            }
        }

        internal string Id { get; }
        internal VectorData Vector { get; }
        internal List<int>[] Links { get; }
        internal int Level => Links.Length - 1;
        internal bool Deleted { get; set; }
    }
}
