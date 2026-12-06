# Retrieval evaluation

`RetrievalMetrics.Evaluate` takes graded judgments, best-first document IDs per query, and a positive cutoff. The result is the macro average over all judged query IDs. Missing runs and queries with zero positive judgments contribute zero. Run-only query IDs are ignored. This averaging uses trec_eval's complete-query convention. The metrics use grade 1 as the relevance threshold, with unjudged results occupying rank and contributing zero gain. [NIST trec_eval](https://github.com/usnistgov/trec_eval)

| Metric | Per-query calculation |
| --- | --- |
| Precision@k | Number of relevant results through rank k divided by k, even for a short run. |
| Recall@k | Number of relevant results through rank k divided by the number of relevant judgments. |
| MRR | Reciprocal of the rank of the first relevant result in the supplied run. |
| MAP | Sum of precision at every relevant result in the supplied run divided by the number of relevant judgments. |
| nDCG@k | Sum of gains discounted by `log2(rank + 1)`, divided by the corresponding ideal sum over all judgments. Linear gain uses the grade. Exponential gain uses `2^grade − 1` for positive grades. [Burges et al.](https://doi.org/10.1145/1102351.1102363) |
| Hit rate@k | One if any relevant result appears through rank k, otherwise zero. |

`TrecReader.ReadQrels` accepts four columns, `query-id iteration document-id relevance`. `TrecReader.ReadRun` accepts six, `query-id iteration document-id rank score run-id`. Columns are separated by whitespace. Blank lines and lines starting with `#` after whitespace are allowed. Rows with NUL characters, unpaired surrogates, or the wrong column count fail with a line number. IDs are case-sensitive and duplicates for the same query fail. Relevance grades accept the full signed 32-bit range, and run scores are finite invariant-culture numbers. The reader orders runs by descending score and breaks ties by descending UTF-8 document ID, matching trec_eval's sort even when the submitted rank column differs. [TREC formats](https://github.com/usnistgov/trec_eval/blob/main/formats.c), [trec_eval ranking](https://github.com/usnistgov/trec_eval/blob/main/form_res_rels.c)

~~~csharp
using System;
using System.IO;
using Fatia.Evaluation;

using var judgments = new StringReader("q 0 quartz 2\nq 0 slate 1\n");
using var run = new StringReader("q Q0 clay 1 3 synthetic\nq Q0 quartz 2 2 synthetic\n");
var metrics = RetrievalMetrics.Evaluate(TrecReader.ReadQrels(judgments), TrecReader.ReadRun(run), 2);
Console.WriteLine(FormattableString.Invariant($"P@2 {metrics.Precision:F2}"));
Console.WriteLine(FormattableString.Invariant($"R@2 {metrics.Recall:F2}"));
Console.WriteLine(FormattableString.Invariant($"MRR {metrics.Mrr:F2}"));
Console.WriteLine(FormattableString.Invariant($"MAP {metrics.Map:F2}"));
~~~

~~~text
P@2 0.50
R@2 0.50
MRR 0.50
MAP 0.25
~~~

## CLI and CI baseline

From the repository root, run the bundled corpus through BM25, exact dot-product search, and weighted RRF.

~~~sh
dotnet run --project src/Fatia.Cli -c Release -- eval
~~~

~~~text
Queries: 8
Metric               Value
P@3               0.666667
R@3               1.000000
MRR               1.000000
MAP               1.000000
nDCG@3 (linear)   1.000000
nDCG@3 (exp)      1.000000
Hit rate@3        1.000000
~~~

Show the accepted options with the evaluation help command.

~~~sh
dotnet run --project src/Fatia.Cli -c Release -- eval --help
~~~

~~~text
Usage: fatia eval [--dataset FILE] [--qrels FILE] [--fusion rrf|min-max|z-score]
                  [--lexical-weight 0..1] [--depth N] [--k N] [--baseline FILE]
~~~

Each option takes one value and can be supplied once. `--dataset` and `--qrels` override the files bundled with the CLI. Relative paths are resolved from the working directory. `--fusion` defaults to `rrf`, and `--lexical-weight` defaults to 0.5. `--depth` applies to both retrieval stages, and `--k` sets the cutoff for cutoff-based metrics. Both accept positive 32-bit integers and default to 3. The CLI evaluates the full fused candidate pool for MRR and MAP.

The dataset JSON contains a positive integer `dimensions` and nonempty `documents` and `queries` arrays. Each item has a nonblank `id` and `text` and a `vector` with exactly `dimensions` finite float32 coordinates. IDs are case-sensitive and unique within each array. The qrels must cover the same query IDs and refer to documents in the dataset.

The CLI accepts qrels encoded as UTF-8, or as UTF-16 or UTF-32 with a byte order mark. Invalid encoded data and duplicate recognized JSON properties or baseline metric keys produce input errors. Diagnostics escape control and formatting characters and limit input-derived errors to 1,024 UTF-16 code units before the line ending. [RFC 8259 §4](https://www.rfc-editor.org/rfc/rfc8259.html#section-4)

CI uses `--baseline data/evaluation/baseline.json` with the default retriever. The baseline JSON specifies the same `cutoff` as `--k` and a `floors` object with a value in [0, 1] for each of the seven metric names in the report. The bundled baseline uses cutoff 3. [Baseline file](../data/evaluation/baseline.json)

- Status 0 means evaluation succeeded and any supplied baseline passed.
- Status 1 means at least one metric fell below its floor by more than 10⁻¹². The report remains on standard output, and standard error identifies the failed metrics.
- Status 2 means the command or its inputs were invalid. Standard error gives the reason. File read and parse errors identify the option and file, and malformed TREC rows include their line number. Standard output is empty.

The corpus and qrels are synthetic and come from the repository's PowerShell generator with seed 20261204. Each query has two relevant documents, one lexical distractor and one vector distractor. The positives occur at ranks two and three in both sources, so RRF puts both ahead of either distractor. The more relevant positive comes first, giving a precision of 2/3 with ideal recall and graded ranking at the cutoff. A single source ranks its distractor first and lowers MRR and MAP. The fixture measures those behaviors on constructed inputs. Performance on production corpora remains unmeasured. [Synthetic data generator](../scripts/generate-eval.ps1)
