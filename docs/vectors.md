# Vector retrieval

`Fatia.Vectors` provides exhaustive float32 search and approximate HNSW search in memory. Both take nonempty, case-sensitive string IDs and fixed-dimension vectors with finite coordinates. IDs must be well-formed UTF-16. Each live ID is unique. The indexes copy input coordinates on insertion.

## Exact search

Cosine ranks by the cosine of the angle between vectors and requires nonzero norms. Dot ranks by inner product. L2 ranks by increasing Euclidean distance. Equal computed scores are ordered by ordinal ID. Scores are returned as doubles. The float32 paths use SIMD scoring with double accumulation at the limits of single-precision arithmetic. Dot scoring also uses compensated double accumulation when the SIMD result is small relative to the product of the vector norms. Float32 queries against int8 vectors use compensated accumulation for dot scores. Exact search visits every indexed vector and keeps at most `limit` candidates per worker. Pass `maxDegreeOfParallelism` greater than one to split the scan across workers. [TensorPrimitives](https://learn.microsoft.com/en-us/dotnet/api/system.numerics.tensors.tensorprimitives)

Here both distances can be calculated by hand. The origin is 1 unit from the query and `ridge` is 2 units away.

~~~csharp
using System;
using Fatia.Vectors;

var index = new ExactVectorIndex(2, VectorMetric.L2);
index.Add("origin", [0, 0]);
index.Add("ridge", [3, 0]);
foreach (var hit in index.Search([1, 0], limit: 2, maxDegreeOfParallelism: 2))
{
    Console.WriteLine($"{hit.Id} {hit.Score}");
}
~~~

~~~text
origin 1
ridge 2
~~~

## Approximate search

HNSW uses a seeded hierarchy with greedy upper-layer traversal, best-first search in the bottom layer, and diversity-aware neighbor selection. The implementation follows [Malkov and Yashunin, Algorithms 1–5](https://arxiv.org/abs/1603.09320).

| Setting | Default | Effect |
| --- | ---: | --- |
| `M` | 16 | Target links per inserted node. Existing nodes are capped at `2M` links at layer 0 and `M` above it. Accepted values are 2–128. |
| `EfConstruction` | 100 | Candidate count during insertion. At least `M`. |
| `EfSearch` | 64 | Candidate count during queries. Each call can override it. The effective width is at least the requested result count. |
| `Seed` | 42 | Starting state for the hierarchy. The same seed, input order, options, and floating-point execution environment reproduce the graph. |
| `UseInt8` | false | Store signed 8-bit codes with one double scale per vector. |

Pass `allowedIds` to restrict which live IDs can appear in results. Search can traverse deleted and excluded nodes, but they never occupy result slots. `Delete` leaves a tombstone and frees the ID for reinsertion. `Compact` rebuilds from live vectors in insertion order using the configured seed and releases tombstones. Mutations, queries, and snapshot capture on the same graph are serialized.

The example deletes the query's closest point. The allowlist leaves the live point `ridge`, which is 1 unit away.

~~~csharp
using System;
using System.IO;
using Fatia.Vectors;

var index = new HnswIndex(2, VectorMetric.L2, new HnswOptions(seed: 7, useInt8: true));
index.Add("origin", [0, 0]);
index.Add("ridge", [1, 0]);
index.Add("summit", [2, 0]);
index.Delete("origin");

using var image = new MemoryStream();
index.Save(image);
image.Position = 0;
var loaded = HnswIndex.Load(image);
foreach (var hit in loaded.Search([0, 0], allowedIds: ["origin", "ridge"]))
{
    Console.WriteLine($"{hit.Id} {hit.Score}");
}
~~~

~~~text
ridge 1
~~~

## Quantisation and recall

The int8 scale is the maximum absolute coordinate divided by 127. Each coordinate divided by this scale is rounded to the nearest integer, with ties to even, producing codes in `[-127, 127]`. All-zero vectors have scale zero. Compressed pairs are compared during graph construction. Search uses float32 query coordinates against compressed stored vectors. Coordinate payloads use `dimensions + 8` bytes per node in int8 mode and `4 * dimensions` in float32 mode.

The default test run checks mean recall@10 on 960 synthetic vectors in 12 clusters, with 72 independent queries and 24 dimensions. It checks the exact SIMD ranking against a scalar full sort. Graph settings are `M=8`, `EfConstruction=64`, and seed 135. The data seed is 857. Each value below counts overlap with the exact top 10 out of 720 possible hits.

| `efSearch` | Float32 | Int8 |
| ---: | ---: | ---: |
| 10 | 707/720 (98.19%) | 695/720 (96.53%) |
| 16 | 715/720 (99.31%) | 700/720 (97.22%) |
| 32 | 720/720 (100%) | 703/720 (97.64%) |
| 64 | 720/720 (100%) | 703/720 (97.64%) |

CI requires at least 97% float32 recall and 94% int8 recall at width 32. The allowed drop from float32 to int8 is three percentage points. These measurements were taken on Windows x64 and contain no timing assertions.

![Recall@10 rises from 98.19% to 100% for float32 and from 96.53% to 97.64% for int8 as efSearch increases from 10 to 64.](hnsw-recall.svg)

On this corpus, widths above 32 did not recover more neighbors in either graph. The [benchmark report](benchmarks.md#hnsw-recall-and-query-throughput) pairs these points with query throughput on the same workload.

The clustered corpus is easy: float32 recall reaches 100% at width 32. A second test uses 2,000 uniform random vectors in 32 dimensions with the default `M=16` and `EfConstruction=100`, graph seed 7, data seed 2026, and 100 queries at `efSearch=16`. Ground truth is the scalar full sort over the vectors eligible for each search. All values are out of 1,000 possible hits.

| Search | Measured | CI floor |
| --- | ---: | ---: |
| All vectors | 890 (89.0%) | 880 |
| Allowlist of every tenth ID | 1000 (100%) | 990 |
| After deleting every second ID (tombstones) | 953 (95.3%) | 943 |
| After `Compact` | 930 (93.0%) | 920 |

The floors sit one percentage point below the Windows x64 measurements to absorb SIMD rounding differences between CPUs. Every returned ID must also be eligible, so a tombstone or excluded ID in a result fails the test.

## Snapshot format

`Save` and `Load` operate from the stream's current position and leave it open. A v1 snapshot consists of the eight bytes `FATIAHNS`, a little-endian int32 version (1), a little-endian int32 payload length, the payload, and a 32-byte SHA-256 checksum over the header and payload. The payload is limited to 64 MiB. The reader checks for truncation before allocating the payload on seekable streams and buffers only bytes read on nonseekable streams. It rejects trailing bytes, invalid structure, and checksum mismatches.

All multi-byte fields below are little-endian. Integers are int32 unless otherwise stated.

| Order | Payload fields |
| --- | --- |
| Settings | Dimensions, metric byte (0 cosine, 1 dot, 2 L2), encoding byte (0 float32, 1 int8), M, efConstruction, efSearch, seed, uint64 random state, entry node ordinal (-1 for empty), node count. |
| Per node in ordinal order | UTF-8 ID byte count and bytes, tombstone byte (0 or 1), highest layer byte (0–32), vector, and adjacency lists. |
| Vector | Float32 coordinates (unit-normalized for cosine), or float64 scale followed by one signed byte per coordinate. |
| Per layer from 0 to highest | Degree followed by the zero-based ordinals of its outgoing neighbors. |

## Known limitations

- HNSW can miss neighbors. Sparse filters, large numbers of tombstones, and tied traversal scores can make a search visit much of the graph. Compaction holds the index lock for the rebuild.
- SIMD rounding may change scores, near-tie ordering, or float32 graph topology across hardware. Nonuniform coordinate magnitudes can reduce accuracy for dot products and int8 compression.
- A SHA-256 checksum detects corruption. Anyone able to rewrite the snapshot can also recompute its checksum. Authentication, limits on stream read duration, and a bound on total managed heap usage are outside the snapshot format. Deleted vectors remain in snapshots until compaction.
- The pinned `System.Numerics.Tensors` package supplies the SIMD kernels on .NET 10. `Fatia.Vectors` has no native dependency of its own.
