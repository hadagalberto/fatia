using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Fatia.Vectors;
using Microsoft.Extensions.VectorData;

namespace Fatia.Extensions.AI;

/// <summary>An in-memory collection with typed record mapping and exhaustive Fatia vector search.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "The name follows the VectorStoreCollection abstraction this type implements.")]
public sealed class InMemoryVectorStoreCollection<TKey, TRecord> : VectorStoreCollection<TKey, TRecord>
    where TKey : notnull
    where TRecord : class
{
    private readonly Func<TRecord, TKey> keySelector;
    private readonly Func<TRecord, TRecord> cloneRecord;
    private readonly InMemoryVectorField<TRecord>[] fields;
    private readonly Dictionary<string, int> fieldIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<TKey, Entry> entries = [];
    private readonly Lock gate = new();
    private bool exists;
    private bool disposed;

    /// <param name="name">The collection name.</param>
    /// <param name="keySelector">Selects a record's unique key.</param>
    /// <param name="cloneRecord">Creates a fresh copy of the record including independent copies of mutable data properties.</param>
    /// <param name="vectorFields">Maps each vector property by its CLR member name.</param>
    public InMemoryVectorStoreCollection(string name, Func<TRecord, TKey> keySelector,
        Func<TRecord, TRecord> cloneRecord, IEnumerable<InMemoryVectorField<TRecord>> vectorFields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(keySelector);
        ArgumentNullException.ThrowIfNull(cloneRecord);
        ArgumentNullException.ThrowIfNull(vectorFields);
        this.keySelector = keySelector;
        this.cloneRecord = cloneRecord;
        fields = vectorFields.ToArray();
        for (int i = 0; i < fields.Length; i++)
        {
            if (fields[i] is null || !fieldIndex.TryAdd(fields[i].Name, i))
            {
                throw new ArgumentException("Vector fields must be non-null with unique names.", nameof(vectorFields));
            }
        }

        Name = name;
    }

    public override string Name { get; }

    public override Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            CheckState(cancellationToken);
            return Task.FromResult(exists);
        }
    }

    public override Task EnsureCollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            CheckState(cancellationToken);
            exists = true;
        }

        return Task.CompletedTask;
    }

    public override Task EnsureCollectionDeletedAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            CheckState(cancellationToken);
            entries.Clear();
            exists = false;
        }

        return Task.CompletedTask;
    }

#pragma warning disable RS0026 // These overrides retain the optional parameters of VectorStoreCollection.
    public override Task<TRecord?> GetAsync(TKey key, RecordRetrievalOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        Entry? entry;
        lock (gate)
        {
            CheckState(cancellationToken);
            entries.TryGetValue(key, out entry);
        }

        return Task.FromResult(entry is null ? null : Copy(entry, options?.IncludeVectors == true, cancellationToken));
    }

    public override async IAsyncEnumerable<TRecord> GetAsync(IEnumerable<TKey> keys, RecordRetrievalOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        cancellationToken.ThrowIfCancellationRequested();
        var requested = new HashSet<TKey>();
        foreach (TKey key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(key);
            requested.Add(key);
        }

        var snapshot = new List<Entry>(requested.Count);
        bool includeVectors = options?.IncludeVectors == true;
        lock (gate)
        {
            CheckState(cancellationToken);
            foreach (TKey key in requested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entries.TryGetValue(key, out var entry))
                {
                    snapshot.Add(entry);
                }
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
        foreach (var entry in snapshot)
        {
            yield return Copy(entry, includeVectors, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    public override async IAsyncEnumerable<TRecord> GetAsync(Expression<Func<TRecord, bool>> filter, int top,
        FilteredRecordRetrievalOptions<TRecord>? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        var snapshot = Snapshot(cancellationToken);
        var predicate = filter.Compile(preferInterpretation: true);
        int skip = options?.Skip ?? 0;
        bool includeVectors = options?.IncludeVectors == true;
        IEnumerable<Entry> matching = snapshot.Where(entry => predicate(Copy(entry, includeVectors: false, cancellationToken)));

        var sort = options?.OrderBy?.Invoke(new());
        IOrderedEnumerable<Entry>? ordered = null;
        foreach (var rule in sort?.Values ?? [])
        {
            var select = rule.PropertySelector.Compile(preferInterpretation: true);
            Func<Entry, object?> key = entry => select(Copy(entry, includeVectors: false, cancellationToken));
            ordered = ordered is null
                ? (rule.Ascending ? matching.OrderBy(key) : matching.OrderByDescending(key))
                : (rule.Ascending ? ordered.ThenBy(key) : ordered.ThenByDescending(key));
        }

        await Task.CompletedTask.ConfigureAwait(false);
        foreach (var entry in (ordered ?? matching).Skip(skip).Take(top))
        {
            yield return Copy(entry, includeVectors, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    public override Task UpsertAsync(TRecord record, CancellationToken cancellationToken = default) =>
        UpsertAsync([record], cancellationToken);

    public override Task UpsertAsync(IEnumerable<TRecord> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        cancellationToken.ThrowIfCancellationRequested();
        var pending = new List<(TKey Key, Entry Entry)>();
        foreach (TRecord record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(record);
            var key = keySelector(record);
            ArgumentNullException.ThrowIfNull(key);
            var copy = Clone(record);
            var raw = new float[fields.Length][];
            var vectors = new VectorData[fields.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                raw[i] = field.GetVector(record).ToArray();
                vectors[i] = VectorData.Prepare(raw[i], field.Dimensions, field.Metric);
                field.SetVector(copy, default);
            }

            pending.Add((key, new Entry(copy, raw, vectors)));
        }

        lock (gate)
        {
            CheckState(cancellationToken);
            if (!exists)
            {
                throw new VectorStoreException("The collection must exist before records can be upserted.");
            }

            foreach ((TKey key, var entry) in pending)
            {
                entries[key] = entry;
            }
        }

        return Task.CompletedTask;
    }

    public override Task DeleteAsync(TKey key, CancellationToken cancellationToken = default) =>
        DeleteAsync([key], cancellationToken);

    public override Task DeleteAsync(IEnumerable<TKey> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        cancellationToken.ThrowIfCancellationRequested();
        var pending = new List<TKey>();
        foreach (TKey key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(key);
            pending.Add(key);
        }

        lock (gate)
        {
            CheckState(cancellationToken);
            foreach (TKey key in pending)
            {
                entries.Remove(key);
            }
        }

        return Task.CompletedTask;
    }

#pragma warning restore RS0026

    public override async IAsyncEnumerable<VectorSearchResult<TRecord>> SearchAsync<TInput>(TInput searchValue, int top,
        VectorSearchOptions<TRecord>? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(searchValue);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        var snapshot = Snapshot(cancellationToken);
        int index = SelectField(options?.VectorProperty);
        var field = fields[index];
        int skip = options?.Skip ?? 0;
        bool includeVectors = options?.IncludeVectors == true;
        var predicate = options?.Filter?.Compile(preferInterpretation: true);
        double cutoff = options?.ScoreThreshold is double threshold
            ? ToCost(threshold, field.Metric)
            : double.PositiveInfinity;
        if (double.IsNaN(cutoff))
        {
            throw new ArgumentException("The score threshold cannot be NaN.", nameof(options));
        }

        ReadOnlyMemory<float> vector = searchValue switch
        {
            float[] array => array,
            ReadOnlyMemory<float> memory => memory,
            Memory<float> memory => memory,
            string text when field.Embeddings is not null =>
                (await field.Embeddings.GenerateAsync([text], cancellationToken).ConfigureAwait(false))[0],
            _ => throw new NotSupportedException("Search requires a float32 vector or text with a configured embedding generator."),
        };
        var query = VectorData.Prepare(vector.Span, field.Dimensions, field.Metric);
        int keep = (int)Math.Min((long)skip + top, snapshot.Length);
        var best = new NeighborHeap(keep);
        for (int i = 0; i < snapshot.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = snapshot[i];
            if (predicate is not null && !predicate(Copy(entry, includeVectors: false, cancellationToken)))
            {
                continue;
            }

            double cost = query.Cost(entry.Prepared[index], field.Metric);
            if (cost <= cutoff)
            {
                best.Add(new Neighbor(string.Empty, cost, i));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        foreach (var match in best.DrainBestFirst().Skip(skip))
        {
            yield return new VectorSearchResult<TRecord>(Copy(snapshot[match.Ordinal], includeVectors, cancellationToken),
                ToCost(match.Cost, field.Metric));
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceKey is not null)
        {
            return null;
        }

        return serviceType == typeof(VectorStoreCollectionMetadata)
            ? new VectorStoreCollectionMetadata { CollectionName = Name, VectorStoreSystemName = "fatia" }
            : serviceType.IsInstanceOfType(this) ? this : null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (gate)
            {
                disposed = true;
                exists = false;
                entries.Clear();
            }
        }

        base.Dispose(disposing);
    }

    private static double ToCost(double score, VectorMetric metric) => metric == VectorMetric.L2 ? score : -score;

    private void CheckState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private Entry[] Snapshot(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            CheckState(cancellationToken);
            return entries.Values.ToArray();
        }
    }

    private int SelectField(Expression<Func<TRecord, object?>>? selector)
    {
        if (selector is null)
        {
            return fields.Length == 1 ? 0 : throw new ArgumentException("Specify a vector property when there is no single default.");
        }

        Expression body = selector.Body;
        if (body is UnaryExpression { NodeType: ExpressionType.Convert } conversion)
        {
            body = conversion.Operand;
        }

        if (body is not MemberExpression member || member.Expression != selector.Parameters[0]
            || !fieldIndex.TryGetValue(member.Member.Name, out int index))
        {
            throw new ArgumentException("The selector must reference a mapped vector field.", nameof(selector));
        }

        return index;
    }

    private TRecord Clone(TRecord record)
    {
        var copy = cloneRecord(record);
        return copy is not null && !ReferenceEquals(copy, record)
            ? copy
            : throw new InvalidOperationException("The clone delegate must return a fresh record.");
    }

    private TRecord Copy(Entry source, bool includeVectors, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var copy = Clone(source.Data);
        if (includeVectors)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                fields[i].SetVector(copy, (float[])source.Raw[i].Clone());
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return copy;
    }

    private sealed record Entry(TRecord Data, float[][] Raw, VectorData[] Prepared);
}
