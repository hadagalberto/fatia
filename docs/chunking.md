# Chunking

Every splitter returns ordered source slices with inclusive UTF-16 `Start` and exclusive `End`. Request UTF-8 offsets with `IncludeUtf8Offsets`. All offsets are zero-based. `Ordinal` is zero-based, and the optional `Page` is one-based. `SourceId` and `Page` come from the caller. `Hash` is the uppercase SHA-256 digest of the chunk's UTF-8 bytes, for content identification. For isolated surrogate code units, UTF-16 slicing preserves the original value and UTF-8 byte offsets and hashes use .NET's replacement encoding. Different malformed strings can encode to the same bytes.

`MaxLength` must be positive. `Overlap` defaults to zero and must be smaller than `MaxLength`. Both use the same length function, which defaults to `LengthFunctions.Characters`. The splitter can shorten overlap to preserve a fitting block or to make progress. Every chunk advances the end offset. An extended grapheme that exceeds the entire budget is emitted on its own. Empty input returns an empty list, and whitespace is preserved in all slices.

- `LengthFunctions.Characters` counts UTF-16 code units.
- `LengthFunctions.Words` counts runs of non-whitespace characters. Punctuation does not divide a run.
- `LengthFunctions.Tokens("o200k_base")` and `LengthFunctions.Tokens("cl100k_base")` use Microsoft.ML.Tokenizers with the packaged vocabularies. Each final slice is counted as standalone input, and its count appears in `Length` and `TokenCount`. [Microsoft tokenizer guide](https://learn.microsoft.com/en-us/dotnet/ai/how-to/use-tokenizers)
- An `ILengthFunction` must return deterministic, nonnegative lengths. A metric can decrease as input grows, as BPE sometimes does. Every chosen slice is checked independently. The search may return a shorter fitting slice than an exhaustive search would.

## Recursive

The constructor accepts separators in decreasing priority. Each separator stays on the left when a cut is made. The default order is blank lines (CRLF, LF, CR), individual line breaks (CRLF, LF, CR), spaces, and tabs. The splitter falls back to extended graphemes whenever the separators offer no fitting cut.

All splitters use Unicode 17.0 extended grapheme boundaries, including Indic conjuncts. The grapheme implementation uses .NET `StringInfo` for ASCII and Fatia's embedded Unicode property data for other text. Tests use all 766 published conformance cases and check randomized slices against the boundary rules. [Unicode text segmentation](https://www.unicode.org/reports/tr29/tr29-47.html), [Unicode conformance tests](https://www.unicode.org/Public/17.0.0/ucd/auxiliary/GraphemeBreakTest.txt)

## Sentence boundaries

The sentence splitter groups whole sentences when they fit and falls back to the recursive splitter for longer ones. `GetSentenceEndOffsets` exposes the same boundary detector. It attaches inter-sentence whitespace to the preceding sentence and includes the final source offset.

A period ends a sentence unless the next word starts in lowercase, an alphabetic word is followed by a number (`Fig. 3`, `vol. 2`, `No. 7`), the word is a listed title or abbreviation (`Dr.`, `St.`, `Sra.`, `Av.`, `e.g.`), the word is an uppercase dotted initialism (`U.S.A.`), or the number starts a numbered list item. Question and exclamation marks end a sentence unless trailing closing punctuation is followed by a lowercase word. Ellipses end a sentence when the text after the separating whitespace begins with a non-lowercase character. These checks skip leading quotation marks and opening parentheses. A blank line or the start of a new list item after a line break can also mark a boundary.

The CI gate compares internal source offsets with three hand-annotated synthetic corpora. Document ends are excluded from both precision (correct predictions divided by predicted boundaries) and recall (correct predictions divided by annotated boundaries). The development corpus was written alongside the splitter and must stay at 100%. The regression corpus was written during the December 2026 review. The original splitter was probed on part of it, and the current rules were developed against all of it, so its scores are not an unbiased estimate. The held-out corpus was written after those rules and committed before the splitter was run on it. Its numbers come from that single run. The regression and held-out counts are floors that may only improve, and neither corpus is edited to match the output.

| Corpus | Language | Excerpts | Internal boundaries | Precision | Recall |
| --- | --- | ---: | ---: | ---: | ---: |
| Development | English | 14 | 17 | 17/17 (100%) | 17/17 (100%) |
| Development | Portuguese | 12 | 15 | 15/15 (100%) | 15/15 (100%) |
| Regression | English | 41 | 42 | 42/43 (97.7%) | 42/42 (100%) |
| Regression | Portuguese | 40 | 41 | 41/42 (97.6%) | 41/41 (100%) |
| Held-out | English | 16 | 16 | 15/18 (83.3%) | 15/16 (93.8%) |
| Held-out | Portuguese | 16 | 17 | 17/19 (89.5%) | 17/17 (100%) |

Before the rules for lowercase continuations and numbered references were added, the regression precision was 41/51 (80.4%) for English and 41/55 (74.5%) for Portuguese, with English recall at 41/42. Most remaining false boundaries follow single-letter initials (`A. Lincoln`, `J. R. Tolkien`, `S. Paulo`, `R. Augusta`) or abbreviations missing from the lists (`Mt.`, `Cia.`). Treating every capital letter and period as an initial would instead miss sentence ends such as `Plan A.` and `Anexo I.`, so the splitter does not. Because a word followed by a number is treated as a reference, a sentence that starts with a digit after an alphabetic word is merged with the previous one (`two dogs. 3 cats`).

The corpora exercise honorifics, abbreviations, initials, units, decimals, lists, ellipses, quotes, and paragraph breaks. The results describe these corpora. Ambiguous abbreviations, initials, sentences that start in lowercase, missing whitespace after punctuation, and unconventional line breaks can produce false or missed boundaries.

## Markdown

The splitter uses Markdig source spans for CommonMark blocks and GFM pipe tables. Fences, lists and tables remain whole when they fit. The path uses the raw labels of active document-level ATX and Setext headings, including inline markup. Link reference definitions that precede a Setext heading's text belong to its section but not to its label. Each new heading starts a section with no overlap from the previous one. Headings inside block quotes or lists belong to their containers. A block that exceeds the budget can produce slices that need surrounding context to render. Inputs that exceed Markdig's nesting limit fall back to recursive splitting with an empty heading path. Tests run all 652 CommonMark 0.31.2 examples, checking exact source slices and comparing document-level headings and plain labels with the specification's HTML. [CommonMark §§4.2–4.5, 5.2–5.3](https://spec.commonmark.org/0.31.2/) · [GFM §4.10](https://github.github.com/gfm/#tables-extension-)

~~~csharp
using System;
using Fatia;

var chunks = new MarkdownChunker().Split("# Setup\n\nUse a fresh key.\n\n## Next\n\nCheck access.\n", new(60));
foreach (var chunk in chunks)
{
    Console.WriteLine(string.Join(" / ", chunk.HeadingPath));
}
~~~

~~~text
Setup
Setup / Next
~~~

## Source code

C#, TypeScript, Java, and Go use closing braces and top-level statement endings as preferred boundaries. The scanner recognizes ordinary strings, comments, C# verbatim strings, TypeScript template delimiters, and Go raw strings. Go also uses implicit semicolons at line ends, including the end of a parenthesized declaration group. Python favors top-level indentation changes and keeps decorators with their declaration. It tracks bracket continuations, explicit line continuations, comments, and triple-quoted strings. [Go semicolon insertion](https://go.dev/ref/spec#Semicolons)

Each C# declaration below is 11 UTF-16 code units with its line break, so each fits in a chunk on its own.

~~~csharp
using System;
using Fatia;

var chunks = new CodeChunker(CodeLanguage.CSharp).Split("int a = 1;\nint b = 2;\n", new ChunkOptions(11));
foreach (var chunk in chunks)
{
    Console.WriteLine($"[{chunk.Start},{chunk.End}) {chunk.Text.TrimEnd()}");
}
~~~

~~~text
[0,11) int a = 1;
[11,22) int b = 2;
~~~

Known failure cases include C# raw strings, nested interpolation expressions, and preprocessor branches, TypeScript regex literals and nested template interpolation, and Java text blocks. A split between a closing brace and an `else` or `catch` on a later line can separate parts of a statement. Deeply nested declarations, oversized definitions, Python indentation errors, and incomplete or lexically unusual input can fall back to ordinary line or grapheme cuts. A chunk may be syntactically incomplete.

## Dependencies and validation

Markdig supplies source spans and GFM table parsing so the chunker can preserve source directly. [Markdig 1.6.0](https://www.nuget.org/packages/Markdig/1.6.0)

The Linux Native AOT smoke test loads both packaged vocabularies and checks token budgets, heading metadata, and offsets on a Markdown sample. Chunking preserves untrusted source verbatim. Sanitization, authenticity, and resource limits for arbitrary input and custom metrics are outside its scope. [Validation guide](validation.md)
