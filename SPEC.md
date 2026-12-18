# Fatia — chunking and hybrid retrieval for RAG in .NET

## Purpose

Retrieval quality in RAG is mostly decided by two unglamorous steps: how documents are cut into chunks and how candidates are retrieved and fused. .NET has vector-store abstractions but no solid, measured library for these steps. `Fatia` provides offset-exact chunkers, a BM25 lexical index with real Portuguese and English analysis, exact and approximate (HNSW) vector search, hybrid fusion, and IR evaluation metrics, all in pure .NET with no native dependencies.

Packages: `Fatia` (chunking + analysis + BM25 + fusion + metrics), `Fatia.Vectors` (exact SIMD search + HNSW), `Fatia.Extensions.AI` (embedding via `IEmbeddingGenerator`, `Microsoft.Extensions.VectorData` adapter), CLI `fatia` (a repository tool run with `dotnet run`, not packaged). The three libraries are published to NuGet only by the release workflow on a `v*` tag (owner decision, 2026-12; this replaces the original "nothing published" rule).

## Chunking

Every chunk carries `(Start, End)` offsets into the original string (UTF-16) and, on request, UTF-8 byte offsets. The property tests verify that `original[Start..End] == chunk.Text`.

Milestone 1 preserves whitespace and emits nonempty, ordered source slices. Chunk size and overlap use the chosen length function. Size may be exceeded by an indivisible grapheme, which is emitted on its own so the source and its grapheme boundaries can be preserved together. Overlap is an upper bound and may shrink to keep a fitting structural block whole. UTF-8 offsets use .NET replacement encoding for malformed UTF-16.

- Length functions: characters, words, or tokens via `Microsoft.ML.Tokenizers` (o200k_base, cl100k_base) with a pluggable `ILengthFunction`. Token counts must match the tokenizer exactly at chunk boundaries.
- Chunkers:
  - recursive separator splitter (configurable separator hierarchy), with size + overlap, never splitting inside a surrogate pair or a Unicode 17.0 extended grapheme cluster;
  - sentence splitter for Portuguese and English with abbreviation lists ("Sr.", "Dra.", "art.", "nº", "e.g.", "Inc."), decimals, ellipses, quotes, list markers; evaluated on a hand-written synthetic corpus with gold boundaries (precision/recall reported in docs, CI gate on a measured baseline that may only go up);
  - Markdown-aware splitter (CommonMark headings, code fences, and lists, plus GFM pipe tables kept whole when they fit; document-level heading path attached as metadata). CommonMark does not define tables; use the GFM extension. Markdig provides parser source spans so the splitter can preserve the source without re-rendering it. Test with relevant published examples from both specifications;
  - code-aware splitter for C#, Python, TypeScript, Java, Go using brace/indentation heuristics (documented as heuristics, with known failure cases listed);
  - semantic splitter: cut where embedding similarity between adjacent sentence windows drops (percentile/stddev/gradient thresholds), with an `IEmbeddingGenerator` and a deterministic fake for tests.
- Chunk metadata: source id, ordinal, heading path, page (if supplied), token count, hash.

All chunk writers use Unicode 17.0 extended grapheme boundaries. The ASCII path uses `StringInfo`. The Unicode path uses `Rune` and embedded Unicode data because the .NET 10 implementation predates newer boundary rules, including Indic conjuncts. The published Unicode conformance cases and a rule-based test oracle check both paths.

Milestone 3 places the async semantic splitter in `Fatia.Extensions.AI` to keep the embedding abstraction dependency out of the core package. It batches windows from consecutive sentences, compares cosine distances, and uses the existing chunk writer to preserve source slices, budgets, and metadata. Topic breaks reset overlap to keep each segment within its topic. The [semantic chunking guide](docs/semantic.md) defines the threshold rules.

Semantic splitting observes cancellation before returning the final chunks because a custom length function can cancel during the last measurement.

## Lexical retrieval

- Analyzer pipeline: Unicode normalisation (NFKC), case folding, accent folding (optional), tokenisation (UAX #29 word boundaries, via .NET or a documented approximation), stop words (pt, en), stemming: RSLP for Portuguese (Orengo & Huyck 2001, cite) and Porter2/Snowball English (cite snowballstem.org). Stemmer outputs tested against the published reference vocabularies (snowball's `voc.txt`/`output.txt` for English; RSLP rule examples from the paper / Lucene's implementation).
- Inverted index with BM25 (Robertson/Sparck Jones; parameters k1, b), BM25+ and BM25L variants (cite Lv & Zhai 2011). Field boosts, phrase and prefix queries, filters on metadata, incremental add/delete/update, serialisation to a versioned binary file with checksums (corruption test: flipped bytes are detected, never silently accepted).
- Differential test against Lucene.Net 4.8 `BM25Similarity` on the same analysed corpus: identical top-k ranking and scores within a documented tolerance (Lucene encodes document length lossily; replicate or document the difference).

Milestone 2 uses a Unicode scalar tokenizer tailored to Portuguese and English and preserves token positions through stop-word removal so phrase queries retain their original distances. RSLP receives the case-folded token with its accents because its suffixes and exceptions distinguish accented forms. Optional accent folding applies to the resulting stem and to the surface form used for prefix matching.

Field statistics count live documents with indexed tokens in the field, and scoring uses exact retained-token counts to avoid quantizing lengths. Query terms are distinct, field scores are added with their boosts, and filters use ordinal metadata equality without changing corpus statistics. A phrase stays within a single field and matches relative analyzed positions. A prefix uses the union of postings for its normalized surface forms so each indexed occurrence contributes once.

Gapped phrase matching starts from the least frequent required term within each candidate document. This avoids checking every occurrence of a common first term when a rarer term constrains the possible alignments.

Version 1 snapshots store analyzer settings, boosts, analyzed positions, terms, surfaces, and metadata. Persisting analyzed tokens avoids changing postings during load. SHA-256 covers the header and payload to detect damage, and the encoded payload has a 64 MiB limit. Both snapshot loaders verify the available length on seekable streams and buffer incrementally on nonseekable streams so a header alone cannot trigger a full-sized allocation. The [lexical retrieval guide](docs/lexical.md) specifies the binary layout, differential tolerances, and known limitations.

## Vector retrieval

- Exact search over float32 vectors with `System.Numerics.Tensors.TensorPrimitives` (cosine, dot, L2), top-k with a bounded heap, multi-threaded option.
- HNSW (Malkov & Yashunin 2018, cite): M, efConstruction, efSearch; insert, delete (tombstones + compaction), filtered search; deterministic with a seed. Recall@10 measured against exact search on synthetic clustered data; CI gate on a recall floor at fixed parameters. Serialisation with checksums.
- Optional scalar quantisation (int8) with measured recall impact.

Milestone 3 uses ordinal string IDs to match lexical retrieval. Filtered graph search takes an allowlist and keeps tombstones and excluded nodes available for routing because removing them from traversal can hide eligible neighbors. Compaction rebuilds in live insertion order. Float32 exact search uses per-worker bounded heaps, and int8 HNSW retains float32 queries to preserve query precision. Graph snapshots preserve adjacency and the generator state so loading can resume insertion reproducibly. A versioned little-endian layout with a 64 MiB payload cap and SHA-256 checksum follows the lexical snapshot convention. The [vector guide](docs/vectors.md) documents the format, recall gates, and limitations.

Float32 dot scoring rechecks near cancellation and single-precision range limits with compensated double accumulation so large opposite-sign products do not erase a smaller residual. Dot scoring against stored int8 coordinates uses the same compensated accumulation for float32 queries. The snapshot representation remains version 1.

## Hybrid fusion and reranking hooks

- Reciprocal Rank Fusion (Cormack et al. 2009, cite; k parameter), convex combination with min-max / z-score normalisation, weighted per retriever. `IReranker` interface (cross-encoder plug-in point) with a deterministic fake for tests.
- `HybridRetriever` composing BM25 + vectors + fusion + optional rerank, with per-stage scores returned for explainability.

Milestone 4 lets `HybridRetriever` accept exact and HNSW indexes directly. `Fatia` references `Fatia.Vectors` so callers can compose the typed indexes without writing an adapter. Both sources use ordinal document IDs. Fusion preserves source scores and ranks, and reranking only reorders a configurable prefix of the fused candidates. The [hybrid retrieval guide](docs/hybrid.md) defines weighting, normalization, missing scores, distance direction, and tie behavior.

## Evaluation

- Metrics: Precision@k, Recall@k, MRR, MAP, nDCG@k (graded relevance, both gain conventions), Hit rate. Values verified against trec_eval semantics: expected numbers in tests are computed by hand in comments or taken from published worked examples (cite); a qrels/run reader for TREC formats.
- `fatia eval` CLI: run a retriever config over a synthetic labelled dataset shipped in the repo (generated by a seeded script, synthetic text only) and print the metric table; CI gate on a measured baseline.

Milestone 4 uses all judged queries in the macro average, including queries absent from the run. This makes missing retrieval results visible in the CI gate. The [evaluation guide](docs/evaluation.md) defines the metric and TREC format conventions, the seeded corpus, and the baseline.

TREC rows require well-formed Unicode so replacement characters cannot change identifier identity during evaluation. The CLI decodes judgments strictly and rejects duplicate recognized JSON properties and metric keys so a later value cannot silently change the input or lower a baseline floor. CLI diagnostics escape control and formatting characters and limit each input-derived error to one short line.

The CLI reports invalid options, files, and dataset items on standard error and exits with status 2 before printing a metrics table. This keeps invalid input from being interpreted as a complete report by callers that consume standard output. A valid evaluation whose metrics fall below the baseline still prints its metrics and exits with status 1.

## Microsoft.Extensions.AI / VectorData

- Embedding through `IEmbeddingGenerator<string, Embedding<float>>`, batched, with a cache keyed by content hash.
- An in-memory `VectorStoreCollection` implementation over Fatia.Vectors that passes the conformance behaviours documented for `Microsoft.Extensions.VectorData` (write the tests from the abstraction's documented contract).

Milestone 4 uses explicit typed field mapping and a caller-provided record copier for the collection. This supports multiple vector properties, detached projections, and interpreted filters without runtime schema discovery. The [Microsoft.Extensions.AI and VectorData guide](docs/extensions-ai.md) records the supported operations, dependency versions, and limitations.

VectorData retrieval checks cancellation after copying and projecting a result so a cancellation requested by a record callback prevents delivery.

## Quality bar

- net10.0, nullable, warnings as errors, analyzers, PublicApiAnalyzers, SourceLink, deterministic; no native dependencies; `IsAotCompatible=true` where possible with an AOT smoke test.
- Tests: xunit v3, FsCheck property tests (offset invariants, any input never throws unexpected exception types, index serialise/deserialise round-trip), differential vs Lucene.Net, reference vocabularies for stemmers, coverage ≥ 90 % lines enforced in CI.
- Benchmarks (BenchmarkDotNet, opt-in): chunking MB/s, indexing docs/s, query latency, HNSW build and QPS vs recall; results in docs.
- CI (GitHub Actions) runs on pushes, pull requests, and manual dispatch. Linux, Windows, and macOS run the build, format check, tests, coverage and evaluation gates, and pack to artifacts. Linux also runs the AOT smoke test. Jobs cache NuGet dependencies by platform and project inputs.
- Docs: README (en) + README.pt-BR.md; docs per area (chunkers with examples of output, analyzers/stemmers, BM25 math, HNSW parameters and recall curves, fusion, evaluation), limitations, CONTRIBUTING, CHANGELOG. Tests compile and run every C# example and exercise the documented evaluation CLI examples against the built executable.
- Only synthetic or permissively licensed data (cite licence) in the repo. Packages reach NuGet only through `.github/workflows/release.yml` on a `v*` tag equal to `v<VersionPrefix>`, with NuGet Trusted Publishing and no stored API key; the manual pack workflow stays a dry run by default.

Milestone 5 applies the 90% line coverage floor to each library and the CLI so a combined total cannot hide a weakly tested assembly. PublicApiAnalyzers treats the initial library signatures as the compatibility reference. The Linux x64 smoke job builds and executes a Native AOT application to exercise the tokenizer's data lookup, embedded resources, retrieval, and interpreted VectorData filters. The benchmark project uses an opt-in in-process BenchmarkDotNet job to measure the workloads without benchmark child processes. The manual pack workflow retains Actions artifacts only when explicitly requested. The [validation guide](docs/validation.md) and [benchmark report](docs/benchmarks.md) define the checks and workloads.
