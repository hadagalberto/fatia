# Changelog

## [Unreleased]

## [0.1.0] — 2026-12-18

First release published on NuGet: `Fatia`, `Fatia.Vectors`, and `Fatia.Extensions.AI`. The `fatia` evaluation CLI stays a repository tool and is not packaged.

- Added the `release.yml` workflow. On a `v*` tag equal to `v<VersionPrefix>` with a dated changelog section, it builds, tests, runs the evaluation baseline, packs, and checks the three packages and their symbol packages. It then pushes them with NuGet Trusted Publishing (GitHub OIDC, no stored API key) from the `nuget` environment, which only `v*` tags can deploy to. A 409 from nuget.org passes only when that version can be downloaded from nuget.org, so a reserved ID does not pass as "already exists".
- Set the package version to 0.1.0 and added the project URL to the package metadata.
- The READMEs install from NuGet and show NuGet badges. SPEC, AGENTS, and the validation guide replace the "nothing is published" rule with publishing only through the release workflow, on the owner's decision.

- Identify invalid evaluation options, input files, dataset rows, and judgment IDs in CLI errors. Reserve standard output for valid evaluations, including runs that miss a baseline floor.
- Added a contributor guide, corrected the chunking and packaging docs, and verified evaluation help and executable exit statuses in tests.
- Added regression coverage for dotted sentence initialisms, lexical snapshot payload validation, overflowing boosted scores, and invalid metadata updates.
- Fixed evaluation input validation for duplicate dataset properties, duplicate baseline floors, and malformed Unicode in TREC rows. Escape control characters and bound evaluation error output.
- Reduced gapped phrase lookup work when a rare term constrains the match. Recovered dot-product scores lost to cancellation between large products.
- Observe cancellation during final semantic chunking and VectorData record projection before returning results.
- Fixed Unicode 17.0 grapheme boundaries, Go declaration chunking, and semantic cuts caused by floating-point rounding.
- Reduced allocation when rejecting truncated snapshots or malformed TREC rows, rejected NUL in TREC files, and made contiguous phrase matching linear in the candidate text.
- Fixed cancellation during VectorData filtering and added manual dispatch and NuGet caching to CI.

- Added UTF-16 and optional UTF-8 source offsets, grapheme-safe overlap, and chunk metadata.
- Added recursive, Portuguese and English sentence, CommonMark with GFM tables, and source-code splitters.
- Added character, word, custom, cl100k_base, and o200k_base length budgets.
- Added Linux, Windows, and macOS CI for build, format, tests, coverage, and packing.
- Added Portuguese RSLP and English Porter2 analysis with Unicode normalization, case and accent folding, and stop-word filtering.
- Added an incrementally updated inverted index with BM25, BM25+, BM25L, boosted fields, phrase and prefix queries, and metadata filters.
- Added versioned SHA-256-checked lexical snapshots, stemmer reference vocabularies, and score comparisons against Lucene.Net 4.8.
- Added exact SIMD vector retrieval with parallel top-k and seeded HNSW with filtering, tombstones, compaction, and SHA-256-checked snapshots.
- Added int8 scalar quantisation with synthetic recall@10 gates and async semantic chunking with Microsoft.Extensions.AI embeddings.
- Added weighted RRF and min-max or z-score fusion, hybrid retrieval over BM25 and exact or HNSW vectors, and optional reranking with per-stage scores.
- Added TREC evaluation metrics, a seeded synthetic dataset, and the `fatia eval` CLI with a baseline gate in CI.
- Added batched cached embeddings and a typed in-memory Microsoft.Extensions.VectorData collection.
- Added Linux Native AOT smoke validation for tokenizer vocabularies, retrieval, snapshots, and the VectorData adapter.
- Established API baselines and enforced 90% line coverage for each library and the CLI.
- Added opt-in benchmarks, HNSW recall curves, a worked BM25 example, and documentation tests that run the built CLI.
- Added a manually dispatched dry-run package workflow.
- Fixed C# chunking for multiline verbatim interpolated strings written with `@$`.
- Fixed filtered VectorData retrieval to honor the order definition returned by the caller.
- Fixed sentence boundaries after abbreviations followed by a lowercase word or a number (`p.m. today`, `Ph.D. in`, `Fig. 3`) and added common titles; gated on a regression corpus and on a separate held-out corpus scored once.
- Strengthened the Lucene.Net BM25 differential to every match of 60 queries over a seeded 300-document corpus for four `(k1, b)` pairs, using exact-length norms and a 10⁻⁵ relative tolerance.
- Added HNSW recall@10 gates on uniform random vectors for unfiltered, allowlisted, tombstoned, and compacted search at default graph settings.
- Fixed Setext heading labels that included preceding link reference definitions (CommonMark example 215); Markdown tests now cover all 652 CommonMark 0.31.2 examples.
- Added property tests that arbitrary and resealed snapshot bytes, TREC text, queries, and splitter inputs raise only documented exception types.
- Seed-driven property tests now draw seeds from the whole `int` range instead of FsCheck's sized range of about [-100, 100].
