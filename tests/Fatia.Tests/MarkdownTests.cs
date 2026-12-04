using System.Text.Json;

namespace Fatia.Tests;

public sealed class MarkdownTests
{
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

    private static string ReadExample(int example, bool gfm = false)
    {
        string file = gfm ? "gfm-tables.json" : "commonmark.json";
        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)));
        return data.RootElement.EnumerateArray().Single(item => item.GetProperty("example").GetInt32() == example)
            .GetProperty("markdown").GetString()!;
    }
}
