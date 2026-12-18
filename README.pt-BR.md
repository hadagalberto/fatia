# Fatia

[![NuGet Fatia](https://img.shields.io/nuget/v/Fatia.svg?label=Fatia)](https://www.nuget.org/packages/Fatia)
[![NuGet Fatia.Vectors](https://img.shields.io/nuget/v/Fatia.Vectors.svg?label=Fatia.Vectors)](https://www.nuget.org/packages/Fatia.Vectors)
[![NuGet Fatia.Extensions.AI](https://img.shields.io/nuget/v/Fatia.Extensions.AI.svg?label=Fatia.Extensions.AI)](https://www.nuget.org/packages/Fatia.Extensions.AI)

Fatia é uma biblioteca .NET 10 para segmentação e busca híbrida em aplicações de geração aumentada por recuperação (RAG). Ela preserva as posições no texto original, classifica documentos com BM25 em português ou inglês e busca vetorial, e mede a qualidade da busca com julgamentos de relevância.

## Instalação

As bibliotecas estão publicadas no NuGet. Adicione os pacotes necessários a um projeto .NET 10:

- `dotnet add package Fatia` para segmentação, BM25, fusão híbrida e métricas
- `dotnet add package Fatia.Vectors` apenas para busca vetorial exata e HNSW
- `dotnet add package Fatia.Extensions.AI` para segmentação semântica, cache de embeddings e VectorData

`Fatia` depende de `Fatia.Vectors`, e `Fatia.Extensions.AI` depende dos dois. A CLI de avaliação `fatia` não é empacotada. Execute-a a partir do repositório com `dotnet run --project src/Fatia.Cli -c Release -- eval`. [CLI e baseline de CI](docs/evaluation.md#cli-and-ci-baseline)

### Compilar a partir do código

Compile o código do repositório com `dotnet build -warnaserror -c Release`. O guia de validação explica como gerar os pacotes NuGet localmente. [Validação e empacotamento](docs/validation.md)

## Exemplo

O ponto de exclamação encerra a primeira frase. As duas frases juntas excedem o limite de 11 unidades UTF-16. O exemplo remove o espaço final apenas na exibição.

~~~csharp
using System;
using Fatia;

var splitter = new SentenceChunker(SentenceLanguage.Portuguese);
foreach (var chunk in splitter.Split("Olá! Tudo certo?", new ChunkOptions(11)))
{
    Console.WriteLine(chunk.Text.TrimEnd());
}
~~~

~~~text
Olá!
Tudo certo?
~~~

## Pacotes e CLI

| Projeto | Guias em inglês |
| --- | --- |
| `Fatia` | [Segmentação e posições](docs/chunking.md), [análise de texto e BM25](docs/lexical.md), [fusão e reordenação](docs/hybrid.md), [métricas de busca](docs/evaluation.md) |
| `Fatia.Vectors` | [Busca exata com SIMD, HNSW e curvas de recall com int8](docs/vectors.md) |
| `Fatia.Extensions.AI` | [Segmentação semântica](docs/semantic.md), [cache de embeddings e VectorData](docs/extensions-ai.md) |
| `fatia` | [Avaliação do corpus sintético incluído](docs/evaluation.md#cli-and-ci-baseline) |

Consulte o [guia de contribuição](CONTRIBUTING.md) para configurar o ambiente e rodar as verificações, os [benchmarks](docs/benchmarks.md), as [limitações conhecidas](docs/limitations.md) e o [histórico de mudanças](CHANGELOG.md).

[Read in English](README.md).

## Licença

MIT. Veja [LICENSE](LICENSE).
