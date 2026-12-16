# Lexical retrieval

`LexicalIndex` uses a `TextAnalyzer` for indexing and querying. Choose Portuguese for RSLP, English for Porter2, or the default `None` for language-neutral normalization and tokenization. A document can be a single chunk. Use its identifier as the index key and include any title or heading as a separate field.

~~~csharp
using System;
using System.Collections.Generic;
using System.IO;
using Fatia.Lexical;

var index = new LexicalIndex(
    new TextAnalyzer(AnalysisLanguage.Portuguese),
    new Dictionary<string, double> { ["titulo"] = 2 });

index.Add("horta-1",
    new Dictionary<string, string> { ["titulo"] = "Hortas urbanas", ["texto"] = "Cultivo de alecrim em vasos." },
    new Dictionary<string, string> { ["tema"] = "cultivo" });
index.Add("horta-2",
    new Dictionary<string, string> { ["titulo"] = "Hortas escolares", ["texto"] = "Plantio de sálvia." },
    new Dictionary<string, string> { ["tema"] = "escola" });

using var snapshot = new MemoryStream();
index.Save(snapshot);
snapshot.Position = 0;
var restored = LexicalIndex.Load(snapshot);

var hits = restored.Search("horta urbana", match: LexicalMatch.Phrase, field: "titulo",
    filter: new Dictionary<string, string> { ["tema"] = "cultivo" },
    scoring: new Bm25Options(Bm25Variant.Bm25Plus));
foreach (var hit in hits)
{
    Console.WriteLine(hit.Id);
}
~~~

~~~text
horta-1
~~~

The plural and singular forms share stems and occur at adjacent positions in the first title. The second title differs on the adjective and fails the metadata filter.

## Analysis

The pipeline applies NFKC, the Unicode 17.0 default full case folding table (entries C and F), and canonical recomposition. The tokenizer starts a word at a Unicode letter or number and keeps subsequent letters, numbers, combining marks, and connector punctuation. Straight and curly apostrophes between word characters are treated as a straight apostrophe. Other punctuation, symbols, malformed UTF-16, and Unicode noncharacters separate tokens. This approximates UAX #29 for Portuguese and English. It splits decimal punctuation and uses no dictionary segmentation for scripts such as Thai. [Unicode Normalization Forms](https://www.unicode.org/reports/tr15/), [Unicode Text Segmentation](https://www.unicode.org/reports/tr29/), [Unicode 17.0 case folding data](https://www.unicode.org/Public/17.0.0/ucd/CaseFolding.txt)

Accent folding is on by default and removes combining marks after canonical decomposition. `Surface` is the token after normalization and optional accent folding. `Term` is the indexed form after stemming. English stemming consumes the surface form. Portuguese stemming consumes the accented form so RSLP can distinguish suffixes and exceptions, then folds the resulting stem when enabled. As a result, a Portuguese spelling supplied without its accents can take a different stemming path. Disable stemming if accent-equivalent surface matching is required for all terms. [Orengo and Huyck, 2001](https://www.vivianemoreira.org/rslp), [Snowball English (Porter2)](https://snowballstem.org/algorithms/english/stemmer.html)

Stop words use the Lucene 4.8 English list and Snowball's Portuguese list. Stop-word removal compares surface forms before stemming, and the retained positions include any gaps left by removed words. Accent folding, stop-word removal, and stemming can be configured independently. [Lucene.Net EnglishAnalyzer](https://github.com/apache/lucenenet/blob/Lucene.Net_4_8_0_beta00018/src/Lucene.Net.Analysis.Common/Analysis/En/EnglishAnalyzer.cs), [Snowball Portuguese stop words](https://snowballstem.org/algorithms/portuguese/stop.txt)

## Queries and scoring

- `Terms` matches any distinct analyzed term. An empty analyzed query returns no hits.
- `Phrase` requires the analyzed terms in the same field, at the same relative positions as in the query. For example, English `mint and seeds` matches `mint rare seeds` because both have a one-word gap. Phrase hits score using their constituent terms.
- `Prefix` accepts a single token and compares its normalized surface form against the field's sorted vocabulary. Prefix analysis skips stemming and stop-word removal. The frequency is the total count of matching surface forms, and document frequency is the number of documents with any such form.
- The optional field name limits matching and scoring to that field. The metadata filter requires every key/value pair to match with ordinal, case-sensitive equality. Filters leave corpus statistics unchanged. Results are ordered by descending score and then by ordinal document identifier before applying `limit`.
- `Add` rejects duplicate identifiers. `Update` replaces all fields and metadata, and both `Update` and `Delete` return `false` for missing identifiers. Searches, mutations, and snapshot capture see consistent states when used concurrently. Identifiers and keys are nonempty, and identifiers, keys, and metadata values must be well-formed UTF-16.

Each field has its own `N` (live documents with at least one indexed token in that field), `df` (documents containing the term), `dl` (retained tokens in a document field) and `avgdl` (mean `dl` across those `N` documents). Let `c = tf / (1 - b + b × dl / avgdl)` and `S(x) = (k1 + 1) × x / (k1 + x)`. Each matched term contributes IDF times the term weight below. Results sum the field scores multiplied by their boosts. The default field boost is 1, and a boost of 0 excludes the field from search.

| Variant | IDF | Term weight | Default δ |
| --- | --- | --- | --- |
| BM25 | ln((N + 1) / (df + 0.5)) | S(c) | 0 |
| BM25+ | ln((N + 1) / df) | S(c) + δ | 1 |
| BM25L | ln((N + 1) / (df + 0.5)) | S(c + δ) | 0.5 |

`k1` defaults to 1.2 and `b` to 0.75. Only matched terms contribute, and repeated query terms use a single weight. A score outside the finite range of `double` throws `OverflowException`. [Lucene BM25Similarity](https://lucenenet.apache.org/docs/4.8.0-beta00018/api/core/Lucene.Net.Search.Similarities.BM25Similarity.html), [Lv and Zhai, BM25+ equation 13](https://lintool.github.io/robust04-analysis-papers/p7-lv.pdf), [Lv and Zhai, BM25L equations 1 and 4](https://lintool.github.io/robust04-analysis-papers/p1103-lv.pdf)

In this two-document corpus, `quartz` has `df = 1` and `tf = 2` in its only match. With `b = 0`, `c = 2` regardless of field length. At `k1 = 1`, `S(2) = 4/3` and `S(2.5) = 10/7`. Multiplying the table's IDF and term weight gives `(4/3) × ln(2)` for BM25, `(7/3) × ln(3)` for BM25+, and `(10/7) × ln(2)` for BM25L. The document without `quartz` contributes no hit in any variant.

~~~csharp
using System;
using System.Collections.Generic;
using Fatia.Lexical;

var index = new LexicalIndex();
index.Add("a", new Dictionary<string, string> { ["body"] = "quartz quartz" });
index.Add("b", new Dictionary<string, string> { ["body"] = "slate" });
foreach (var variant in new[] { Bm25Variant.Bm25, Bm25Variant.Bm25Plus, Bm25Variant.Bm25L })
{
    foreach (var hit in index.Search("quartz", scoring: new Bm25Options(variant, k1: 1, b: 0)))
    {
        Console.WriteLine(FormattableString.Invariant($"{variant} {hit.Id} {hit.Score:F6}"));
    }
}
~~~

~~~text
Bm25 a 0.924196
Bm25Plus a 2.563429
Bm25L a 0.990210
~~~

The tests pin `Lucene.Net` for its independent BM25 implementation and `Lucene.Net.Analysis.Common` for its whitespace tokenizer. Both are test-only dependencies. Lucene receives the same pre-analyzed terms as Fatia. Lucene 4.8 stores a one-byte approximation of `1 / sqrt(dl)` and uses the reader's `MaxDoc` for collection statistics, so two differential tests separate the scoring formula from that quantization.

- The main differential indexes 300 seeded synthetic documents with Zipf-like term frequencies and lengths from 1 to 200 tokens, for four `(k1, b)` pairs including `b = 0` and `b = 1`. A Lucene `BM25Similarity` subclass replaces only the norm codec so lengths below 256 are stored exactly. Lucene still computes IDF, average length, saturation, and Boolean sums itself. For 60 queries of one to four terms per pair, every matching document must match, every score must agree within a relative error of 10⁻⁵ (Lucene accumulates in float32), and the full rankings must be identical except where two scores are within that tolerance.
- With Lucene's default lossy norms, small corpora check identical top-three rankings, with at most 0.0002% relative score error where all lengths are exactly encodable and at most 9% where they are quantized.

Fatia uses exact lengths and live nonempty fields, so ranking can differ from stock Lucene on corpora with quantized lengths, sparse fields, or unmerged deletes. [Lucene.Net 4.8 BM25 source](https://github.com/apache/lucenenet/blob/Lucene.Net_4_8_0_beta00018/src/Lucene.Net/Search/Similarities/BM25Similarity.cs)

## Binary snapshots

`Save(Stream)` writes one snapshot at the current position and leaves the stream open. `Load(Stream)` reads from the current position through EOF and also leaves it open. The version 1 layout uses little-endian integers, little-endian IEEE 754 doubles, and UTF-8 strings prefixed with their signed 32-bit byte lengths.

1. The header contains the eight ASCII bytes `FATIALEX`, a 32-bit version of 1, and a 32-bit payload byte count.
2. The payload starts with an analyzer language byte (0 for none, 1 for English, 2 for Portuguese) and a flags byte (bits 0, 1, 2 for accent folding, stop-word removal, and stemming). A 32-bit boost count and the corresponding field name and double pairs follow.
3. A 32-bit document count precedes the documents. Each contains its ID, a count and string pairs for metadata, then a count and entries for indexed fields. Each field entry contains its name, a token count, and the tokens in position order. Each token contains a 32-bit position, a term, and a surface form. Counts and positions are signed 32-bit integers. Maps are written in ordinal key order.
4. A 32-byte SHA-256 digest of the header and payload ends the stream.

The loader checks the version and a 64 MiB payload limit before reading the body, verifies the digest before decoding, and throws `InvalidDataException` for corrupted or structurally invalid snapshots. It checks for truncation before allocating the body on seekable streams and buffers only bytes read on nonseekable streams. The snapshot stores analyzed tokens and metadata, so the index can be restored without original source text. Use a fresh stream or a new file for each snapshot. File replacement and crash recovery belong to the caller.

### Known limitations

The digest detects accidental corruption. Snapshot authenticity, confidentiality, and a bound on total decoding memory or processing time for hostile files are outside the format's guarantees. Load snapshots from trusted sources. Metadata filters are search constraints and carry no authorization guarantee. Query analysis uses the .NET runtime's Unicode normalization and category data, so the newest Unicode characters can behave differently across runtime environments. The index holds its postings in memory. Broad prefixes may expand to many terms, and phrase queries with stop-word gaps may check many candidate positions.
