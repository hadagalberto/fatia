# Fatia

[![NuGet Fatia](https://img.shields.io/nuget/v/Fatia.svg?label=Fatia)](https://www.nuget.org/packages/Fatia)
[![NuGet Fatia.Vectors](https://img.shields.io/nuget/v/Fatia.Vectors.svg?label=Fatia.Vectors)](https://www.nuget.org/packages/Fatia.Vectors)
[![NuGet Fatia.Extensions.AI](https://img.shields.io/nuget/v/Fatia.Extensions.AI.svg?label=Fatia.Extensions.AI)](https://www.nuget.org/packages/Fatia.Extensions.AI)

Fatia is a .NET 10 library for chunking and hybrid retrieval in retrieval-augmented generation (RAG). It preserves source offsets, ranks with Portuguese or English BM25 and vector search, and measures retrieval against relevance judgments.

## Install

The libraries are published on NuGet. Add the packages you need to a .NET 10 project:

- `dotnet add package Fatia` for chunking, BM25, hybrid fusion, and metrics
- `dotnet add package Fatia.Vectors` for exact and HNSW vector search only
- `dotnet add package Fatia.Extensions.AI` for semantic chunking, cached embeddings, and VectorData

`Fatia` depends on `Fatia.Vectors`, and `Fatia.Extensions.AI` depends on both. The `fatia` evaluation CLI is not packaged. Run it from a checkout with `dotnet run --project src/Fatia.Cli -c Release -- eval`. [CLI and CI baseline](docs/evaluation.md#cli-and-ci-baseline)

### Build from source

Build from a checkout with `dotnet build -warnaserror -c Release`. The validation guide shows how to create the NuGet packages locally. [Validation and packaging](docs/validation.md)

## Example

The recursive splitter keeps the space after `alpha`. Its first slice ends at the sixth UTF-16 code unit, so `beta` starts at offset 6. The sample trims each slice only for display.

~~~csharp
using System;
using Fatia;

var chunks = new RecursiveChunker().Split("alpha beta", new ChunkOptions(6));
foreach (var chunk in chunks)
{
    Console.WriteLine($"[{chunk.Start},{chunk.End}) {chunk.Text.TrimEnd()}");
}
~~~

~~~text
[0,6) alpha
[6,10) beta
~~~

## Packages and CLI

| Project | Guides |
| --- | --- |
| `Fatia` | [Chunking and offsets](docs/chunking.md), [language analysis and BM25](docs/lexical.md), [hybrid fusion and reranking](docs/hybrid.md), [retrieval metrics](docs/evaluation.md) |
| `Fatia.Vectors` | [Exact SIMD search, HNSW, and int8 recall curves](docs/vectors.md) |
| `Fatia.Extensions.AI` | [Semantic chunking](docs/semantic.md), [cached embeddings and VectorData](docs/extensions-ai.md) |
| `fatia` | [Evaluate the bundled synthetic corpus](docs/evaluation.md#cli-and-ci-baseline) |

See the [contributor guide](CONTRIBUTING.md) for setup and checks, [benchmark results](docs/benchmarks.md), [known limitations](docs/limitations.md), and [changelog](CHANGELOG.md).

[Leia em português](README.pt-BR.md).

## License

MIT. See [LICENSE](LICENSE).
