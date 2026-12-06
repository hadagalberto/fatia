# Validation and packaging

Use the .NET 10 SDK. Run `dotnet build -warnaserror -c Release`, `dotnet test -c Release`, `dotnet format --verify-no-changes`, and `dotnet pack -c Release -o artifacts/packages` from the repository root. The same checks run on Linux, Windows, and macOS in CI. NuGet audit covers direct and transitive dependencies and fails the build on NU1901–NU1904. Packages and symbols are written under the gitignored `artifacts` directory.

Coverlet enforces at least 90% line coverage **per assembly** for the three libraries and the CLI. The test run also gates sentence precision and recall and HNSW recall@10. CI runs the hybrid evaluation baseline separately. [Coverlet.MTP integration](https://github.com/coverlet-coverage/coverlet/blob/master/Documentation/Coverlet.MTP.Integration.md), [CI workflow](../.github/workflows/ci.yml)

FsCheck properties use fixed replay seeds and bounded iteration counts. They feed arbitrary text to the TREC readers, queries, and every splitter with character, word, and both token budgets. They also feed arbitrary bytes and checksum-resealed mutations of valid snapshots to both loaders. Only the documented exception types may escape, and every accepted snapshot must support search, mutation, and saving. Set `FATIA_ASSERT_PERFORMANCE=1` to opt into the phrase lookup timing assertion.

Roslyn compiles and executes each C# sample in both READMEs and the guides with nullable analysis and compiler warnings as errors. A fenced sample uses `csharp` followed by its hand-derived `text` output. The evaluation guide's `sh` sample runs the built CLI in a subprocess with a timeout and bounded output. Tests compare complete output with the adjacent `text` block.

Each library has a `PublicAPI.Shipped.txt` baseline for its current signatures. New signatures belong in the respective `PublicAPI.Unshipped.txt`. PublicApiAnalyzers fails on unlisted APIs and declarations that no longer exist. The initial baseline establishes a compatibility reference for this repository's packages.

The Linux x64 CI job builds a Native AOT executable locally and runs it with dynamic code generation unavailable. Its smoke test verifies both tokenizer vocabularies, Markdown offsets, Unicode graphemes, embedded lexical analysis data, lexical and HNSW snapshots, exact and hybrid vector search, evaluation metrics, semantic chunking, cached embeddings, and a VectorData filter. Windows and macOS CI validate managed builds. [Native AOT overview](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)

The **Pack release candidates** workflow runs only when dispatched. The default `dry_run` option builds and packs on the runner. Turn it off to retain the package files and symbols as a GitHub Actions artifact. Both modes end at package creation. [Manual pack workflow](../.github/workflows/pack.yml)
