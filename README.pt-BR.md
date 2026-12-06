# Fatia

Fatia é uma biblioteca .NET 10 para segmentação e busca híbrida em aplicações de geração aumentada por recuperação (RAG). Ela preserva as posições no texto original, classifica documentos com BM25 em português ou inglês e busca vetorial, e mede a qualidade da busca com julgamentos de relevância.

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

Compile o código do repositório com `dotnet build -warnaserror -c Release`. O guia de validação explica como gerar os pacotes NuGet localmente. [Validação e empacotamento](docs/validation.md)

Consulte o [guia de contribuição](CONTRIBUTING.md) para configurar o ambiente e rodar as verificações, os [benchmarks](docs/benchmarks.md), as [limitações conhecidas](docs/limitations.md) e o [histórico de mudanças](CHANGELOG.md).

[Read in English](README.md).
