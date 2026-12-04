# Fatia

Fatia divide textos em trechos e classifica documentos com busca lexical e vetorial no .NET 10. Use o divisor recursivo para texto simples, o divisor de frases para português e inglês, ou os divisores para Markdown e código-fonte.

~~~csharp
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

O [guia de segmentação](docs/chunking.md) explica os limites e os metadados dos trechos. O [guia de busca lexical](docs/lexical.md) mostra como indexá-los e consultá-los com análise em português ou inglês, pontuação BM25, consultas por frase e prefixo e filtros de metadados.

O [guia de busca vetorial](docs/vectors.md) cobre busca exata com SIMD, HNSW e as medições de recall com int8 em `Fatia.Vectors`. O [guia de segmentação semântica](docs/semantic.md) mostra como dividir documentos por assunto com seu gerador de embeddings em `Fatia.Extensions.AI`.

O [guia de busca híbrida](docs/hybrid.md) combina BM25 e vetores com fusão e reordenação opcional. O [guia de avaliação](docs/evaluation.md) descreve os formatos TREC, as métricas e o comando `fatia eval`. O [guia de Microsoft.Extensions.AI e VectorData](docs/extensions-ai.md) explica o cache de embeddings e as coleções em memória.
