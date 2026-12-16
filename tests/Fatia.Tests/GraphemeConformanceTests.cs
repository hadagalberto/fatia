using System.Globalization;
using System.Text;

namespace Fatia.Tests;

public sealed class GraphemeConformanceTests
{
    [Fact]
    public void RecursiveChunkingMatchesPublishedGraphemeBoundaries()
    {
        // Unicode UAX #29's independent default grapheme break vectors.
        // https://www.unicode.org/Public/17.0.0/ucd/auxiliary/GraphemeBreakTest.txt
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "GraphemeBreakTest-17.0.0.txt");
        var splitter = new RecursiveChunker();
        int cases = 0;
        foreach (string line in File.ReadLines(path))
        {
            string data = line.Split('#', 2)[0];
            if (string.IsNullOrWhiteSpace(data))
            {
                continue;
            }

            var source = new StringBuilder();
            var boundaries = new List<int>();
            foreach (string value in data.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (value == "÷")
                {
                    boundaries.Add(source.Length);
                }
                else if (value != "×")
                {
                    source.Append(char.ConvertFromUtf32(int.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                }
            }

            string text = source.ToString();
            Assert.Equal(boundaries, GraphemeOracle.Boundaries(text));
            var chunks = splitter.Split(text, new ChunkOptions(1));
            Assert.Equal(boundaries.Skip(1), chunks.Select(chunk => chunk.End));
            Assert.Equal(boundaries.Take(boundaries.Count - 1), chunks.Select(chunk => chunk.Start));
            cases++;
        }

        Assert.Equal(766, cases);
    }

    [Theory]
    [InlineData("\u0915\u094d\u0924")]
    [InlineData("\u0915\u094d\u200d\u0924")]
    public void CustomSeparatorsCannotBisectIndicConjuncts(string conjunct)
    {
        // UAX #29 revision 47 GB9c forbids a break between the linker (virama,
        // with optional ZWJ) and the following consonant. A vowel resets the rule.
        // https://www.unicode.org/reports/tr29/tr29-47.html#GB9c
        const string prefix = "x ";
        const string suffix = "\u0905\u0924";
        string source = prefix + conjunct + suffix;
        var chunks = new RecursiveChunker("\u0915", "\u094d").Split(source, new ChunkOptions(2));
        Assert.Equal([prefix, conjunct, suffix], chunks.Select(chunk => chunk.Text));
    }
}
