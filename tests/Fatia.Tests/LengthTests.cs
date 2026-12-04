using Microsoft.ML.Tokenizers;

namespace Fatia.Tests;

public sealed class LengthTests
{
    [Theory]
    [InlineData("", 0, 0)]
    [InlineData(" \t\r\n", 4, 0)]
    [InlineData("😀", 2, 1)]
    [InlineData("dois\u00a0passos\u2003e\tmeio", 18, 4)]
    [InlineData("zero-width\u200bspace", 16, 1)]
    public void BuiltInLengthConventions(string text, int chars, int words)
    {
        // UTF-16 widths are code-unit counts. Words are runs between Unicode White_Space characters.
        Assert.Equal(chars, LengthFunctions.Characters.GetLength(text));
        Assert.Equal(words, LengthFunctions.Words.GetLength(text));
    }

    [Theory]
    [InlineData("o200k_base")]
    [InlineData("cl100k_base")]
    public void TokenBudgetsAndMetadataUseTheExactFinalSlice(string encoding)
    {
        // EncodeToIds is the reference for token counts, including BPE merges at slice edges.
        // https://learn.microsoft.com/en-us/dotnet/ai/how-to/use-tokenizers
        var reference = TiktokenTokenizer.CreateForEncoding(encoding);
        var length = LengthFunctions.Tokens(encoding);
        Assert.Equal(0, length.GetLength(""));
        Assert.Equal(2, length.GetLength("hello world")); // One token each for "hello" and " world".
        const string source = "Olá! 👋🏽 Próximo passo.\r\nhello world, 123456; supermercado 🐈.";
        foreach (IChunker splitter in new IChunker[]
        {
            new RecursiveChunker(), new MarkdownChunker(), new SentenceChunker(SentenceLanguage.Portuguese),
            new CodeChunker(CodeLanguage.Go),
        })
        {
            var chunks = splitter.Split(source, new(8) { LengthFunction = length, Overlap = 2 });
            int covered = 0;
            foreach (var chunk in chunks)
            {
                int tokenCount = reference.EncodeToIds(source[chunk.Start..chunk.End]).Count;
                Assert.Equal(tokenCount, chunk.Length);
                Assert.Equal(tokenCount, chunk.TokenCount);
                Assert.InRange(tokenCount, 1, 8);
                Assert.InRange(chunk.Start, 0, covered);
                Assert.InRange(chunk.End, covered + 1, source.Length);
                Assert.InRange(reference.EncodeToIds(source[chunk.Start..covered]).Count, 0, 2);
                covered = chunk.End;
            }

            Assert.Equal(source.Length, covered);
        }
    }

    [Fact]
    public void WordBudgetAndOverlapUseWordsInsteadOfCodeUnits()
    {
        // The longest one-word suffix is " three ". Including the preceding 'o'
        // would introduce a second word.
        var chunks = new RecursiveChunker().Split("one two three four five", new(3)
        {
            LengthFunction = LengthFunctions.Words,
            Overlap = 1,
        });
        Assert.Equal(["one two three ", " three four five"], chunks.Select(chunk => chunk.Text));
        Assert.All(chunks, chunk => Assert.Equal(3, chunk.Length));
    }

    [Fact]
    public void CustomMetricCanBeNonAdditiveAndNonMonotone()
    {
        // "ab" costs more than "abc". Even when probes miss a feasible prefix,
        // every emitted chunk must have an exact measured cost and advance.
        var splitter = new RecursiveChunker();
        var chunks = splitter.Split("abcabc", new(2) { LengthFunction = new DiscountLength(), Overlap = 1 });
        Assert.Equal(6, chunks[^1].End);
        Assert.All(chunks, chunk => Assert.Equal(chunk.Text == "abc" ? 1 : chunk.Text.Length, chunk.Length));
        Assert.All(chunks, chunk => Assert.InRange(chunk.Length, 1, 2));
        Assert.Throws<InvalidOperationException>(() =>
            splitter.Split("x", new(1) { LengthFunction = new NegativeLength() }));
        Assert.Throws<ArgumentException>(() => LengthFunctions.Tokens("unknown"));
        Assert.Throws<ArgumentNullException>(() => LengthFunctions.Tokens(null!));
    }

    [Fact]
    public void PreferredSeparatorCannotOverrideTheMeasuredBudget()
    {
        // The metric discounts "abcde" to length two. Cutting at its "d"
        // would cost four, since only the full five-character prefix is discounted.
        var chunks = new RecursiveChunker("d").Split("abcdef",
            new(3) { LengthFunction = new DiscountLength() });
        Assert.Equal(["abcde", "f"], chunks.Select(chunk => chunk.Text));
        Assert.Equal([2, 1], chunks.Select(chunk => chunk.Length));
    }

    private sealed class DiscountLength : ILengthFunction
    {
        public int GetLength(ReadOnlySpan<char> text) =>
            text.SequenceEqual("abc") ? 1 : text.SequenceEqual("abcde") ? 2 : text.Length;
    }

    private sealed class NegativeLength : ILengthFunction
    {
        public int GetLength(ReadOnlySpan<char> text) => -1;
    }
}
