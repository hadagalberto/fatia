# Contributing to Fatia

Use Git and the .NET 10 SDK. From the repository root, run `dotnet --version` to confirm the SDK resolves with the version settings in `global.json`. The solution builds on Linux, Windows, and macOS. The build restores NuGet dependencies. The tests use local fixtures and in-process fakes and require no service or credentials.

## Build and validate

Run these commands from the repository root in order.

1. Run `dotnet build -warnaserror -c Release` to build the solution and run compiler, API compatibility, and code-style analyzers.
2. Run `dotnet format --verify-no-changes --no-restore` to check formatting.
3. Run `dotnet test -c Release --no-build` to run the xUnit suite. It includes executable documentation examples, property tests, and sentence and vector recall gates.
4. Run `dotnet run --project src/Fatia.Cli -c Release --no-build -- eval --baseline data/evaluation/baseline.json` to check hybrid retrieval against the bundled synthetic baseline.

See the validation guide for the per-assembly coverage gate, Linux Native AOT smoke job, opt-in timing checks, and local packaging. [Validation and packaging](docs/validation.md)

## Project layout

| Path | Contents |
| --- | --- |
| `src/Fatia` | Chunkers, text analysis, BM25, hybrid retrieval, and evaluation metrics |
| `src/Fatia.Vectors` | Exact vector search, HNSW, quantization, and vector snapshots |
| `src/Fatia.Extensions.AI` | Semantic chunking, cached embeddings, and the VectorData adapter |
| `src/Fatia.Cli` | Evaluation command and input validation |
| `tests/Fatia.Tests` | xUnit tests, fixtures, reference comparisons, and documentation tests |
| `tests/Fatia.AotSmoke` | Native AOT smoke application |
| `benchmarks/Fatia.Benchmarks` | Opt-in BenchmarkDotNet workloads |
| `data/evaluation` and `scripts` | Synthetic evaluation corpus, baseline, and data generator |
| `docs` | User guides, validation, benchmarks, and known limitations |

Start from `SPEC.md` for scope and design and `AGENTS.md` for test and repository rules. Add regression tests with independently derived expectations, use synthetic inputs, and keep line endings LF. Update the guide when an example or option changes and record user-facing changes under **Unreleased** in the changelog. Packages reach NuGet only through the release workflow when the owner pushes a `v*` tag. Do not push packages by hand. [Specification](SPEC.md), [repository rules](AGENTS.md), [changelog](CHANGELOG.md)
