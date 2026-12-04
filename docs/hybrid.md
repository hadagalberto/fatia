# Hybrid retrieval

`HybridRetriever` takes a `LexicalIndex` and an `ExactVectorIndex` with shared, case-sensitive document IDs. Use `HybridRetriever.WithHnsw` for approximate vector retrieval. Supply the query text and its vector separately. `HybridOptions` controls the independent lexical and vector candidate depths, the fusion method, and the size of the prefix available to a reranker.

Each hit records the raw BM25 and vector scores and their one-based ranks when available, the fused score, and the optional reranker score. An L2 vector score remains a distance in the returned hit. Fused ties use ascending ordinal IDs.

| Fusion | Contribution from each source |
| --- | --- |
| Reciprocal rank fusion | Weight divided by the sum of the rank constant and the one-based rank. The default constant is 60. `HybridRetriever` uses weights `2 × lexicalWeight` and `2 × (1 − lexicalWeight)`, giving both sources weight 1 by default. [Cormack, Clarke and Büttcher](https://doi.org/10.1145/1571941.1572114) |
| Min-max combination | Subtract the source minimum and divide by its range, then multiply by the source weight. |
| Z-score combination | Subtract the source mean and divide by its population standard deviation, then multiply by the source weight. |

The convex methods use weights `lexicalWeight` and `1 − lexicalWeight`. Their statistics come from each source's returned candidates, with L2 distances negated before normalization. Empty lists, constant-score lists, and missing scores contribute zero. In z-score fusion, a missing score can therefore rank above a below-average score. A zero-weight source contributes no standalone candidates. Call `Fusion` directly for best-first lists with distinct IDs and finite input scores, including when a different retriever produced them. [Bruch, Gai and Ingber](https://doi.org/10.1145/3596512)

~~~csharp
using System;
using System.Collections.Generic;
using Fatia.Hybrid;
using Fatia.Lexical;
using Fatia.Vectors;

var lexical = new LexicalIndex();
lexical.Add("both", new Dictionary<string, string> { ["body"] = "quartz" });
lexical.Add("lexical", new Dictionary<string, string> { ["body"] = "quartz crystal" });

var vectors = new ExactVectorIndex(2);
vectors.Add("both", [1, 0]);
vectors.Add("vector", [0, 1]);

var retriever = new HybridRetriever(lexical, vectors);
foreach (var hit in await retriever.SearchAsync("quartz", new float[] { 1, 0 }))
{
    Console.WriteLine($"{hit.Id} {hit.LexicalRank ?? 0} {hit.VectorRank ?? 0}");
}
~~~

~~~text
both 1 1
lexical 2 0
vector 0 2
~~~

An `IReranker` receives the text and the first `RerankLimit` fused candidates. It returns one finite score for each of those IDs. Higher scores come first within the prefix, and ties preserve fused order. The rest of the candidates retain their fused order below that prefix. The final limit applies after reranking. An application can use the IDs to look up the text for a cross-encoder.

## Known limitations

Candidate depth constrains recall and changes the normalization statistics. The reranker can only score the candidates it receives. The two indexes take independent search snapshots, so applications needing a single committed view should coordinate writes across them. Cancellation is checked between retrieval stages and passed to the reranker. The synchronous index searches finish their current stage before cancellation takes effect.
