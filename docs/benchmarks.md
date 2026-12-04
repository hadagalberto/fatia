# Benchmarks

Run `dotnet run --project benchmarks/Fatia.Benchmarks -c Release` from the repository root to opt in. The runner writes reports under `artifacts/benchmarks`. The benchmark project pins BenchmarkDotNet for warmup, repeated measurements, per-operation allocation data, and reports. It uses an in-process toolchain with a two-minute timeout per case. The normal build compiles the harness. Tests and CI never run the timing workloads or assert a throughput floor. [BenchmarkDotNet 0.15.8](https://www.nuget.org/packages/BenchmarkDotNet/0.15.8)

These are measurements from one Release run on Windows 11 x64 with an AMD Ryzen 9 7900X3D, .NET 10.0.14, and SDK 10.0.403. `ShortRun` used three warmups and three measured iterations per case. The table reports the median of those iteration averages. Hardware, runtime version, and corpus shape can change the results.

## Chunking, lexical retrieval, and graph construction

The chunking workload splits 140,000 bytes of repeated synthetic prose with a 512-code-unit budget and overlap of 64. The lexical index builds from 1,000 synthetic documents using the English analyzer. The BM25 query matches one of 32 document groups and returns the best ten hits from the prebuilt index. Each graph build inserts all 960 vectors into an empty HNSW index. Corpus generation is outside the measurement.

| Operation | Median | Throughput at median |
| --- | ---: | ---: |
| Recursive chunking | 4.92 ms | 28.5 MB/s |
| Lexical index build | 6.62 ms | 151,000 documents/s |
| BM25 query | 5.11 µs | 196,000 queries/s |
| Float32 HNSW build | 36.86 ms | 26,000 vectors/s |
| Int8 HNSW build | 42.01 ms | 22,900 vectors/s |

## HNSW recall and query throughput

The graph uses cosine similarity, `M=8`, `EfConstruction=64`, and graph seed 135. The data generator uses seed 857, twelve clusters, 24 dimensions, and 72 queries with fresh noise. The recall oracle scores every document with scalar double-precision cosine and sorts by score and ID. Recall counts the intersection with that oracle's top ten. Search time measures batches of the same 72 queries and reports the time per query. QPS is the inverse of the measured median time. [Recall curves and CI floors](vectors.md#quantisation-and-recall)

| `efSearch` | Float32 recall@10 | Float32 time | Float32 QPS | Int8 recall@10 | Int8 time | Int8 QPS |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 10 | 707/720 | 11.25 µs | 88,900 | 695/720 | 12.31 µs | 81,200 |
| 16 | 715/720 | 13.72 µs | 72,900 | 700/720 | 13.32 µs | 75,100 |
| 32 | 720/720 | 23.31 µs | 42,900 | 703/720 | 25.91 µs | 38,600 |
| 64 | 720/720 | 39.13 µs | 25,600 | 703/720 | 43.30 µs | 23,100 |

These runs use a small, clustered corpus and single-caller queries without filters or tombstones. They measure in-memory work. They give no evidence about concurrent capacity, tail latency, or end-to-end RAG response time.
