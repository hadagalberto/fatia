# Fatia

Fatia splits source text into chunks and ranks documents with lexical and vector search in .NET 10. Use the recursive splitter for plain text, the sentence splitter for Portuguese and English, or the structure-aware splitters for Markdown and source code.

~~~csharp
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

Use the [chunking guide](docs/chunking.md) for length budgets and source metadata. The [lexical retrieval guide](docs/lexical.md) shows how to index and search chunks with Portuguese or English analysis, BM25 scoring, phrase and prefix queries, and metadata filters.

The [vector retrieval guide](docs/vectors.md) covers exact SIMD search, HNSW, and int8 recall measurements in `Fatia.Vectors`. The [semantic chunking guide](docs/semantic.md) shows how to split documents by topic using your embedding generator with `Fatia.Extensions.AI`.

The [hybrid retrieval guide](docs/hybrid.md) combines BM25 and vectors with fusion and optional reranking. The [evaluation guide](docs/evaluation.md) covers TREC inputs, metrics, and the `fatia eval` CLI. The [Microsoft.Extensions.AI and VectorData guide](docs/extensions-ai.md) covers cached embeddings and in-memory collections.

[Leia em português](README.pt-BR.md).
