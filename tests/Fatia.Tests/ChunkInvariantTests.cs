using System.Globalization;
using System.Text;
using FsCheck.Xunit;

namespace Fatia.Tests;

public sealed class ChunkInvariantTests
{
    private static readonly IChunker[] Chunkers =
    [
        new RecursiveChunker(), new SentenceChunker(SentenceLanguage.Portuguese), new MarkdownChunker(),
        new CodeChunker(CodeLanguage.CSharp), new CodeChunker(CodeLanguage.Python),
    ];

    [Property(MaxTest = 400, Replay = "142857,987654321")]
    public void SourceSlicesAreExact(int[]? selections, byte budget, byte overlap)
    {
        string[] atoms = ["a", " ", "\r", "\n", "# ", "é", "e\u0301", "😀", "👩‍🔬", "🇧🇷", "\uD800", "\uDC00", "。", ". ", "{}", "~~~"];
        string source = string.Concat((selections ?? []).Select(n => atoms[(int)((uint)n % atoms.Length)]));
        int size = 1 + budget % 30;
        var options = new ChunkOptions(size) { Overlap = overlap % size, IncludeUtf8Offsets = true };
        foreach (var chunker in Chunkers)
        {
            AssertCoverage(source, chunker.Split(source, options), size, options.Overlap);
        }
    }

    internal static void AssertCoverage(string source, IReadOnlyList<Chunk> chunks, int size, int overlap)
    {
        // Prefix byte counts are independent of the implementation's incremental offset index.
        // UAX #29 §3.1 defines the extended grapheme boundaries.
        // https://www.unicode.org/reports/tr29/#Grapheme_Cluster_Boundaries
        var boundaries = StringInfo.ParseCombiningCharacters(source).Append(source.Length).ToHashSet();
        int covered = 0;
        int previousStart = -1;
        for (int i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            Assert.Equal(i, chunk.Ordinal);
            Assert.InRange(chunk.Start, previousStart + 1, covered);
            Assert.InRange(chunk.End, covered + 1, source.Length);
            Assert.Contains(chunk.Start, boundaries);
            Assert.Contains(chunk.End, boundaries);
            Assert.Equal(source[chunk.Start..chunk.End], chunk.Text);
            Assert.Equal(Encoding.UTF8.GetByteCount(source.AsSpan(0, chunk.Start)), chunk.Utf8Start);
            Assert.Equal(Encoding.UTF8.GetByteCount(source.AsSpan(0, chunk.End)), chunk.Utf8End);
            Assert.Equal(chunk.Text.Length, chunk.Length);
            if (chunk.Length > size)
            {
                Assert.Single(StringInfo.ParseCombiningCharacters(chunk.Text));
            }

            Assert.InRange(covered - chunk.Start, 0, overlap);
            previousStart = chunk.Start;
            covered = chunk.End;
        }

        Assert.Equal(source.Length, covered);
    }

    [Theory]
    [InlineData("😀")]
    [InlineData("👩‍🔬")]
    [InlineData("e\u0301")]
    [InlineData("🇧🇷")]
    [InlineData("\r\n")]
    public void OversizedGraphemeStaysIntactEvenWithAnUnsafeSeparator(string grapheme)
    {
        // UAX #29 GB3, GB9, GB11 and GB12/13 prohibit these breaks.
        // https://www.unicode.org/reports/tr29/#Grapheme_Cluster_Boundary_Rules
        var chunks = new RecursiveChunker(grapheme[..1]).Split("x" + grapheme + "y", new(1));
        Assert.Equal(["x", grapheme, "y"], chunks.Select(chunk => chunk.Text));
    }

    [Fact]
    public void OverlapUsesTrailingSourceAndAlwaysAdvances()
    {
        // Width five and a two-character carryover give windows [0,5), [3,8), [6,9).
        var chunks = new RecursiveChunker().Split("abcdefghi", new(5) { Overlap = 2 });
        Assert.Equal(["abcde", "defgh", "ghi"], chunks.Select(chunk => chunk.Text));
    }

    [Fact]
    public void SeparatorOrderAndDefensiveCopyControlTheCut()
    {
        var separators = new[] { "/", " " };
        var splitter = new RecursiveChunker(separators);
        separators[0] = "b";
        // The preferred slash ends at 3. The lower-priority space ends at 6.
        Assert.Equal(["aa/", "bb ccc"], splitter.Split("aa/bb ccc", new(7)).Select(chunk => chunk.Text));
        Assert.Equal(["aa/bb ", "ccc"], new RecursiveChunker(" ", "/")
            .Split("aa/bb ccc", new(7)).Select(chunk => chunk.Text));
    }

    [Fact]
    public void MetadataUsesSourceAndSha256OfExactUtf8Text()
    {
        // SHA-256 of ASCII 'abc', NIST SHA examples (FIPS 180-4).
        // https://csrc.nist.gov/projects/cryptographic-standards-and-guidelines/example-values
        var chunk = Assert.Single(new RecursiveChunker().Split("abc", new(3) { SourceId = "fixture", Page = 2 }));
        Assert.Equal("fixture", chunk.SourceId);
        Assert.Equal(2, chunk.Page);
        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", chunk.Hash);
        Assert.Null(chunk.TokenCount);
        Assert.Null(chunk.Utf8Start);
        Assert.Null(chunk.Utf8End);
        Assert.Empty(chunk.HeadingPath);
    }

    [Fact]
    public void InvalidInputsFailExplicitlyAndBlankTextIsPreserved()
    {
        Assert.Throws<ArgumentNullException>(() => new RecursiveChunker(null!));
        Assert.Throws<ArgumentException>(() => new RecursiveChunker(""));
        Assert.Throws<ArgumentException>(() => new RecursiveChunker([null!]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChunkOptions(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SentenceChunker((SentenceLanguage)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CodeChunker((CodeLanguage)99));
        foreach (var chunker in Chunkers)
        {
            Assert.Throws<ArgumentNullException>(() => chunker.Split(null!, new(1)));
            Assert.Throws<ArgumentNullException>(() => chunker.Split("", null!));
            Assert.Throws<ArgumentNullException>(() => chunker.Split("", new(1) { LengthFunction = null! }));
            Assert.Throws<ArgumentOutOfRangeException>(() => chunker.Split("", new(1) { Overlap = 1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => chunker.Split("", new(1) { Overlap = -1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => chunker.Split("", new(1) { Page = 0 }));
            Assert.Empty(chunker.Split("", new(1)));
            Assert.Equal(" \t", Assert.Single(chunker.Split(" \t", new(2))).Text);
        }
    }
}
