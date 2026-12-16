# Fixture provenance

## Unicode

- `GraphemeBreakTest-17.0.0.txt` contains all cases from the Unicode 17.0.0 conformance fixture. The copy removes trailing whitespace from two comment lines and has SHA-256 `88ead7e1c192b5d9767eb4c54cb62e177ab82afd972efc247e04599fab66b719`. The fixture marks expected boundaries with ÷ and nonboundaries with ×. [Published fixture](https://www.unicode.org/Public/17.0.0/ucd/auxiliary/GraphemeBreakTest.txt), [Unicode Consortium mirror](https://github.com/unicode-org/unicodetools/blob/main/unicodetools/data/ucd/17.0.0/auxiliary/GraphemeBreakTest.txt), [Unicode License v3](../../../src/Fatia/AnalysisData/Unicode-LICENSE.txt)

## Markdown

- `commonmark.json` is the complete, unmodified [CommonMark 0.31.2 specification example file](https://spec.commonmark.org/0.31.2/spec.json) with all 652 examples (SHA-256 `d431b29d97b6f73e69d547109cf5081578fac931e72afe95639ebe766c1b2a20`). Copyright John MacFarlane. The [specification](https://spec.commonmark.org/0.31.2/) uses [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/).
- [GitHub Flavored Markdown 0.29-gfm §4.10](https://github.github.com/gfm/#tables-extension-) examples 198, 200, 201, and 203. Copyright GitHub, Inc. The specification uses [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/). The examples were extracted into JSON with the web page's display markup removed.

The Markdown inputs and corresponding specification HTML are retained together. The HTML records the expected block structure, and the tests check the corresponding source slices.

## Stemming vocabularies

- `stemming/english-voc.txt` and `stemming/english-output.txt` contain all 42,649 input/output pairs published by Snowball. Both were downloaded with Node from commit `019921c3a41c2b70063ee3feb215a00c8e594597`. The directory includes Snowball's BSD-3-Clause copying notice. [Input](https://raw.githubusercontent.com/snowballstem/snowball-data/019921c3a41c2b70063ee3feb215a00c8e594597/english/voc.txt), [output](https://raw.githubusercontent.com/snowballstem/snowball-data/019921c3a41c2b70063ee3feb215a00c8e594597/english/output.txt), [license](https://raw.githubusercontent.com/snowballstem/snowball-data/019921c3a41c2b70063ee3feb215a00c8e594597/COPYING)
- `stemming/ptrslptestdata.zip` contains all 32,016 RSLP pairs exercised by Apache Lucene 9.12.3. The original ZIP was downloaded with Node. Lucene distributes it under Apache-2.0, with the license and notice under `src/Fatia/AnalysisData`. [Vocabulary ZIP](https://raw.githubusercontent.com/apache/lucene/releases/lucene/9.12.3/lucene/analysis/common/src/test/org/apache/lucene/analysis/pt/ptrslptestdata.zip), [Lucene reference test](https://github.com/apache/lucene/blob/releases/lucene/9.12.3/lucene/analysis/common/src/test/org/apache/lucene/analysis/pt/TestPortugueseStemFilter.java)
