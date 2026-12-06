using System.Text.Json;
using System.Text.RegularExpressions;

namespace Fatia.Tests;

public sealed class MarkdownTests
{
    [Fact]
    public void SourceSlicesPreserveUntrustedMarkupVerbatim()
    {
        // This is a splitter. CommonMark §4.6 treats the script as raw HTML
        // and §6.3 preserves the raw link target in the source.
        // https://spec.commonmark.org/0.31.2/#html-blocks
        const string source = "<script>synthetic()</script>\r\n\r\n[example](javascript:synthetic)";
        var chunks = new MarkdownChunker().Split(source, new ChunkOptions(16) { IncludeUtf8Offsets = true });
        ChunkInvariantTests.AssertCoverage(source, chunks, 16, 0);
        Assert.Equal(source, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    // CommonMark 0.31.2 §4.2–4.3, §4.5, §5.2–5.3, and GFM §4.10.
    // https://spec.commonmark.org/0.31.2/ and https://github.github.com/gfm/#tables-extension-
    [Theory]
    [InlineData(62, "foo|foo|foo|foo|foo|foo")]
    [InlineData(63, "")]
    [InlineData(64, "")]
    [InlineData(80, "Foo *bar*|Foo *bar*")]
    [InlineData(81, "Foo *bar\nbaz*")]
    public void HeadingPathsFollowSpecExamples(int example, string expected)
    {
        string source = ReadExample(example);
        var chunks = new MarkdownChunker().Split(source, new(500));
        Assert.Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries), chunks[^1].HeadingPath);
        Assert.Equal(source, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Theory]
    [InlineData(120)]
    [InlineData(124)]
    [InlineData(127)]
    [InlineData(287)]
    [InlineData(198, true)]
    [InlineData(200, true)]
    public void PublishedFencesListsAndTablesStayWholeAtTheSizeLimit(int example, bool gfm = false)
    {
        string block = ReadExample(example, gfm).TrimEnd('\n');
        const string prefix = "# Outer\n\nPreface.\n\n";
        string source = prefix + block;
        var chunks = new MarkdownChunker().Split(source, new(block.Length) { Overlap = 3, IncludeUtf8Offsets = true });
        var kept = Assert.Single(chunks, chunk => chunk.Text == block);
        Assert.Equal(prefix.Length, kept.Start);
        Assert.Equal(["Outer"], kept.HeadingPath);
        ChunkInvariantTests.AssertCoverage(source, chunks, block.Length, 3);
    }

    [Fact]
    public void HeadingScopeResetsOnSiblingsAndIgnoresNestedOrFencedHeadings()
    {
        // A short fence cannot close a longer one; an indented heading belongs to its list.
        // CommonMark §4.5, §5.2 and §5.3, https://spec.commonmark.org/0.31.2/
        const string source = "intro\r\n\r\n# Root ###\r\n\r\n### Child\r\n\r\n" +
            "````md\r\n```\r\n# Fake\r\n````\r\n\r\n- # Inside\r\n\r\n## Sibling\r\n\r\nbody";
        var chunks = new MarkdownChunker().Split(source, new(200) { Overlap = 10, IncludeUtf8Offsets = true });
        Assert.Collection(chunks,
            chunk => Assert.Empty(chunk.HeadingPath),
            chunk => Assert.Equal(["Root"], chunk.HeadingPath),
            chunk =>
            {
                Assert.Equal(["Root", "Child"], chunk.HeadingPath);
                Assert.Contains("# Fake", chunk.Text, StringComparison.Ordinal);
                Assert.Contains("# Inside", chunk.Text, StringComparison.Ordinal);
            },
            chunk => Assert.Equal(["Root", "Sibling"], chunk.HeadingPath));
        ChunkInvariantTests.AssertCoverage(source, chunks, 200, 10);
    }

    [Fact]
    public void OversizedBlockRetainsPathAndSourceOffsets()
    {
        const string source = "# 🐈\n\n~~~\nabcdefghijklmn\n~~~\n";
        var chunks = new MarkdownChunker().Split(source, new(7) { IncludeUtf8Offsets = true });
        Assert.All(chunks, chunk => Assert.Equal(["🐈"], chunk.HeadingPath));
        ChunkInvariantTests.AssertCoverage(source, chunks, 7, 0);
    }

    [Fact]
    public void GfmTableStopsBeforeABlockQuoteAndFalseTableStaysAParagraph()
    {
        string table = ReadExample(201, true);
        string expected = table[..table.IndexOf('>')].TrimEnd('\n');
        var splitter = new MarkdownChunker();
        Assert.Equal(expected, splitter.Split(table, new(expected.Length))[0].Text);
        string falseTable = ReadExample(203, true);
        // GFM example 203 has mismatched header and delimiter widths; it is a paragraph.
        Assert.Equal(falseTable, Assert.Single(splitter.Split(falseTable, new(100))).Text);
    }

    [Fact]
    public void ExcessiveNestingFallsBackToBoundedSourceSlices()
    {
        var source = string.Concat(Enumerable.Repeat("> ", 512)) + "# nested";
        var chunks = new MarkdownChunker().Split(source, new(40) { IncludeUtf8Offsets = true });
        Assert.All(chunks, chunk => Assert.Empty(chunk.HeadingPath));
        ChunkInvariantTests.AssertCoverage(source, chunks, 40, 0);
    }

    [Fact]
    public void EveryCommonMarkExampleKeepsSourceSlicesAndTopLevelHeadings()
    {
        // All 652 CommonMark 0.31.2 examples. The specification's HTML is the oracle for which
        // lines are document-level headings: <h1>-<h6> outside <blockquote> and <li>.
        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "commonmark.json")));
        int examples = 0, headings = 0;
        foreach (var item in data.RootElement.EnumerateArray())
        {
            string source = item.GetProperty("markdown").GetString()!;
            string html = item.GetProperty("html").GetString()!;
            int example = item.GetProperty("example").GetInt32();
            var splitter = new MarkdownChunker();
            ChunkInvariantTests.AssertCoverage(source, splitter.Split(source, new(12) { Overlap = 4, IncludeUtf8Offsets = true }), 12, 4);

            var expected = TopLevelHeadings(html);
            var sections = new List<IReadOnlyList<string>>();
            foreach (var chunk in splitter.Split(source, new(1_000_000)))
            {
                if (chunk.HeadingPath.Count > 0 && (sections.Count == 0 || !ReferenceEquals(sections[^1], chunk.HeadingPath)))
                {
                    sections.Add(chunk.HeadingPath);
                }
            }

            // Each document-level heading starts one section. Its path depth follows the heading levels.
            var depths = new List<int>();
            var open = new List<int>();
            foreach (var (level, _) in expected)
            {
                open.RemoveAll(previous => previous >= level);
                open.Add(level);
                depths.Add(open.Count);
            }

            Assert.True(depths.SequenceEqual(sections.Select(path => path.Count)),
                $"Example {example}: expected heading depths [{string.Join(',', depths)}], got [{string.Join(',', sections.Select(path => path.Count))}].");
            for (int i = 0; i < expected.Count; i++)
            {
                // Raw labels keep inline markup and escapes, so compare only plain-text headings.
                string text = expected[i].Text;
                if (!text.Contains('<', StringComparison.Ordinal) && !text.Contains('&', StringComparison.Ordinal) &&
                    !source.Contains('\\', StringComparison.Ordinal))
                {
                    Assert.True(text == sections[i][^1], $"Example {example}: label '{sections[i][^1]}', HTML '{text}'.");
                }
            }

            examples++;
            headings += expected.Count;
        }

        Assert.Equal(652, examples);
        Assert.True(headings > 50, $"Only {headings} document-level headings were checked.");
    }

    private static List<(int Level, string Text)> TopLevelHeadings(string html)
    {
        var headings = new List<(int, string)>();
        int depth = 0;
        foreach (Match tag in Regex.Matches(html, @"<(/?)(blockquote|li|h[1-6])\b[^>]*>", RegexOptions.CultureInvariant))
        {
            bool closing = tag.Groups[1].Length > 0;
            string name = tag.Groups[2].Value;
            if (name is "blockquote" or "li")
            {
                depth += closing ? -1 : 1;
            }
            else if (!closing && depth == 0)
            {
                int contentStart = tag.Index + tag.Length;
                int contentEnd = html.IndexOf("</" + name + ">", contentStart, StringComparison.Ordinal);
                headings.Add((name[1] - '0', html[contentStart..contentEnd]));
            }
        }

        return headings;
    }

    private static string ReadExample(int example, bool gfm = false)
    {
        string file = gfm ? "gfm-tables.json" : "commonmark.json";
        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)));
        return data.RootElement.EnumerateArray().Single(item => item.GetProperty("example").GetInt32() == example)
            .GetProperty("markdown").GetString()!;
    }
}
