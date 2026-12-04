namespace Fatia.Vectors;

// All internal costs increase with distance. The ordinal breaks ties between
// graph slots holding different generations of the same ID.
internal readonly record struct Neighbor(string Id, double Cost, int Ordinal = 0)
{
    internal static IComparer<Neighbor> BestFirst { get; } = Comparer<Neighbor>.Create(Compare);

    internal static int Compare(Neighbor left, Neighbor right)
    {
        int order = left.Cost.CompareTo(right.Cost);
        if (order != 0)
        {
            return order;
        }

        order = StringComparer.Ordinal.Compare(left.Id, right.Id);
        return order != 0 ? order : left.Ordinal.CompareTo(right.Ordinal);
    }

    internal VectorHit ToHit(VectorMetric metric) => new(Id, metric == VectorMetric.L2 ? Cost : -Cost);
}

internal sealed class NeighborHeap(int limit)
{
    private static readonly IComparer<Neighbor> WorstFirst = Comparer<Neighbor>.Create(
        static (left, right) => Neighbor.Compare(right, left));

    private readonly PriorityQueue<Neighbor, Neighbor> queue = new(WorstFirst);

    internal bool CoversDistance(double cost) => queue.Count < limit || cost <= queue.Peek().Cost;

    internal void Add(Neighbor candidate)
    {
        if (queue.Count < limit)
        {
            queue.Enqueue(candidate, candidate);
        }
        else
        {
            queue.EnqueueDequeue(candidate, candidate);
        }
    }

    internal Neighbor[] DrainBestFirst()
    {
        var result = new Neighbor[queue.Count];
        for (int i = result.Length - 1; i >= 0; i--)
        {
            result[i] = queue.Dequeue();
        }

        return result;
    }
}
