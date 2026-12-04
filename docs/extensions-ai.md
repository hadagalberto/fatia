# Microsoft.Extensions.AI and VectorData

`CachedEmbeddings` wraps a caller-owned `IEmbeddingGenerator<string, Embedding<float>>` for one model and vector dimension. It deduplicates inputs by SHA-256 of their exact UTF-16 code units, batches uncached inputs, and returns vectors in input order. The default batch size is 32 and the default cache holds 1,024 entries, evicting in insertion order. A failed or cancelled generation does not add its entries to the cache. Input text is sent to the configured generator for misses. Treat the generator and its model settings as fixed for the lifetime of the cache. [Embedding generator contract](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.ai.iembeddinggenerator-2.generateasync)

`InMemoryVectorStoreCollection<TKey, TRecord>` implements the typed `VectorStoreCollection` contract. Create the collection before upserting. Supply a key selector, a function that makes independent record copies, and mappings for the vector properties. The collection supports batch upserts and deletes, keyed and filtered retrieval, and exact vector search with Fatia.Vectors. Filtered retrieval supports multi-key ordering and paging. Search supports prefilters, paging, and inclusive score thresholds. Both retrieval and search omit vectors by default and include them when `IncludeVectors` is set. [Microsoft data management guide](https://learn.microsoft.com/en-us/dotnet/ai/vector-stores/manage-data), [Microsoft vector search guide](https://learn.microsoft.com/en-us/dotnet/ai/vector-stores/vector-search), [score threshold contract](https://source.dot.net/Microsoft.Extensions.VectorData.Abstractions/VectorSearchOptions.cs.html)

The query vector in this example has dot products of 1 with `quartz` and 0 with `slate`, so `quartz` ranks first. Vectors are omitted from the returned record.

~~~csharp
using System;
using Fatia.Extensions.AI;
using Fatia.Vectors;
using Microsoft.Extensions.VectorData;

using VectorStoreCollection<int, Fragment> collection = new InMemoryVectorStoreCollection<int, Fragment>(
    "fragments", item => item.Id, item => item with { },
    [new(nameof(Fragment.Vector), 2, item => item.Vector, (item, value) => item.Vector = value, VectorMetric.Dot)]);

await collection.EnsureCollectionExistsAsync();
await collection.UpsertAsync(new Fragment(1, "quartz") { Vector = new float[] { 1, 0 } });
await collection.UpsertAsync(new Fragment(2, "slate") { Vector = new float[] { 0, 1 } });

await foreach (var match in collection.SearchAsync(new float[] { 1, 0 }, top: 1))
{
    Console.WriteLine($"{match.Record.Label} {match.Score:F0} {match.Record.Vector.IsEmpty}");
}

sealed record Fragment(int Id, string Label)
{
    public ReadOnlyMemory<float> Vector { get; set; }
}
~~~

~~~text
quartz 1 True
~~~

Search accepts `float[]`, `Memory<float>`, or `ReadOnlyMemory<float>`. To search by text, supply a `CachedEmbeddings` instance in the vector field mapping. Each vector field has its own dimensions and metric. Specify `VectorProperty` with a direct CLR member when the collection maps more than one vector. Dot and cosine scores sort highest first. Euclidean distances sort lowest first. Cosine scores use the signed [−1, 1] range.

Fatia pins [Microsoft.Extensions.VectorData.Abstractions 11.0.1](https://www.nuget.org/packages/Microsoft.Extensions.VectorData.Abstractions/11.0.1) to implement Microsoft's collection and search contracts on .NET 10. It pins [Microsoft.Extensions.AI.Abstractions 11.0.1](https://www.nuget.org/packages/Microsoft.Extensions.AI.Abstractions/11.0.1) to satisfy VectorData's dependency on that version. The adapter requires no vector database provider.

## Known limitations

- The cache and collection are process-local. Concurrent cache calls can generate the same miss, so a shared generator must support concurrent calls. The cache relies on SHA-256 collision resistance and does not validate the provider's semantic output or its handling of sensitive input.
- Record keys and vector mappings are supplied by the caller. Mutable data properties need deep copies from the record copier. Filters and sort expressions are trusted application code that runs against detached records with vectors omitted. Vector buffers are copied independently of the record copier.
- The collection accepts precomputed float32 vectors at ingestion. Compute them in batches with `CachedEmbeddings` before upserting. Search scans a snapshot of in-memory candidates. This adapter implements the typed collection API and has no persistent store, dynamic dictionaries, or attribute-based schema discovery.
