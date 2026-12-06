using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using Fatia.Evaluation;
using Fatia.Lexical;
using Fatia.Vectors;
using FsCheck;
using FsCheck.Xunit;

namespace Fatia.Tests;

// SPEC.md requires that any input never throws an unexpected exception type. These properties feed
// arbitrary or adversarially mutated input to every public parser, loader, query and splitter.
public sealed class RobustnessTests
{
    private static readonly byte[] LexicalImage = CreateLexicalImage();
    private static readonly byte[] FloatGraphImage = CreateGraphImage(useInt8: false);
    private static readonly byte[] Int8GraphImage = CreateGraphImage(useInt8: true);

    [Property(MaxTest = 300, Replay = "47509,11149")]
    public void ResealedSnapshotMutationsFailOnlyWithInvalidDataException(DoNotSize<int> generatedSeed)
    {
        // DoNotSize spans the whole int range. A sized int stays within about [-100, 100].
        int seed = generatedSeed.Item;
        // The checksum is recomputed after mutation so the structural decoder, not the digest, must reject it.
        var random = new Random(seed);
        foreach (var (image, lexical) in new[] { (LexicalImage, true), (FloatGraphImage, false), (Int8GraphImage, false) })
        {
            byte[] bytes = (byte[])image.Clone();
            for (int i = 0, count = 1 + random.Next(4); i < count; i++)
            {
                int position = 16 + random.Next(bytes.Length - 48);
                bytes[position] = random.Next(3) switch
                {
                    0 => (byte)(bytes[position] ^ (1 << random.Next(8))),
                    1 => (byte)random.Next(256),
                    _ => random.Next(2) == 0 ? (byte)0xFF : (byte)0x7F,
                };
            }

            Reseal(bytes);
            try
            {
                if (lexical)
                {
                    var index = LexicalIndex.Load(new MemoryStream(bytes));
                    index.Search("alpha running");
                    index.Search("beta gamma", match: LexicalMatch.Phrase);
                    index.Search("alp", match: LexicalMatch.Prefix);
                    index.Add("added", LexicalIndexTests.Text("alpha"));
                    index.Delete("d1");
                    index.Save(Stream.Null);
                }
                else
                {
                    var graph = HnswIndex.Load(new MemoryStream(bytes));
                    graph.Search([1, 2, 3], 5);
                    graph.Search([1, 2, 3], 3, ["v1", "v2"]);
                    graph.Add("added", [1, 1, 1]);
                    graph.Delete("v5");
                    graph.Compact();
                    graph.Save(Stream.Null);
                }
            }
            catch (InvalidDataException)
            {
                // Rejected as documented.
            }
        }
    }

    [Property(MaxTest = 200, Replay = "47513,11159")]
    public void ArbitraryBytesLoadOrFailWithInvalidDataException(byte[]? body, bool lexical, bool validHeader)
    {
        byte[] bytes = body ?? [];
        if (validHeader)
        {
            // A correct signature, version and length reach the payload and checksum checks.
            bytes = [.. (lexical ? "FATIALEX"u8 : "FATIAHNS"u8), 1, 0, 0, 0, 0, 0, 0, 0, .. bytes, .. new byte[32]];
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), bytes.Length - 48);
            Reseal(bytes);
        }

        // A well-formed payload (for example all zeros: an empty lexical index) may load.
        AssertOnly<InvalidDataException>(() =>
        {
            if (lexical)
            {
                LexicalIndex.Load(new MemoryStream(bytes));
            }
            else
            {
                HnswIndex.Load(new MemoryStream(bytes));
            }
        });
    }

    [Property(MaxTest = 300, Replay = "47521,11161")]
    public void ArbitraryTextIsParsedOrRejectedWithDocumentedExceptions(DoNotSize<int> generatedSeed)
    {
        // DoNotSize spans the whole int range. A sized int stays within about [-100, 100].
        int seed = generatedSeed.Item;
        string text = RandomText(new Random(seed), 160);
        AssertOnly<FormatException>(() => TrecReader.ReadQrels(new StringReader(text)));
        AssertOnly<FormatException>(() => TrecReader.ReadRun(new StringReader(text)));
        var index = new LexicalIndex(new TextAnalyzer(AnalysisLanguage.Portuguese));
        index.Add("a", LexicalIndexTests.Text("alpha beta gamma"));
        index.Search(text);
        index.Search(text, match: LexicalMatch.Phrase);
        AssertOnly<ArgumentException>(() => index.Search(text, match: LexicalMatch.Prefix));
    }

    [Property(MaxTest = 120, Replay = "47527,11171")]
    public void EverySplitterKeepsExactSlicesAndMeasuredBudgetsForEveryLengthFunction(DoNotSize<int> generatedSeed)
    {
        // DoNotSize spans the whole int range. A sized int stays within about [-100, 100].
        int seed = generatedSeed.Item;
        var random = new Random(seed);
        string source = RandomText(random, 120);
        IChunker[] chunkers =
        [
            new RecursiveChunker(), new SentenceChunker(SentenceLanguage.English), new SentenceChunker(SentenceLanguage.Portuguese),
            new MarkdownChunker(), .. Enum.GetValues<CodeLanguage>().Select(language => new CodeChunker(language)),
        ];
        ILengthFunction[] lengths =
            [LengthFunctions.Characters, LengthFunctions.Words, LengthFunctions.Tokens("cl100k_base"), LengthFunctions.Tokens("o200k_base")];
        var boundaries = GraphemeOracle.Boundaries(source);
        foreach (var length in lengths)
        {
            int budget = 1 + random.Next(12);
            var options = new ChunkOptions(budget) { Overlap = random.Next(budget), LengthFunction = length };
            foreach (var chunker in chunkers)
            {
                int covered = 0;
                foreach (var chunk in chunker.Split(source, options))
                {
                    // Each slice is exact, starts on a grapheme boundary inside the covered prefix, advances,
                    // reports its own measured length, and exceeds the budget only as one grapheme.
                    Assert.Equal(source[chunk.Start..chunk.End], chunk.Text);
                    Assert.Contains(chunk.Start, boundaries);
                    Assert.Contains(chunk.End, boundaries);
                    Assert.InRange(chunk.Start, 0, covered);
                    Assert.True(chunk.End > covered);
                    Assert.Equal(length.GetLength(chunk.Text), chunk.Length);
                    if (chunk.Length > budget)
                    {
                        Assert.DoesNotContain(boundaries, boundary => boundary > chunk.Start && boundary < chunk.End);
                    }

                    covered = chunk.End;
                }

                Assert.Equal(source.Length, covered);
            }
        }
    }

    private static void AssertOnly<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            // Documented rejection.
        }
    }

    private static string RandomText(Random random, int maximumLength)
    {
        const string structure = " \t\r\n\r\n#-*.!?\"'0123456789abcXYZ{}()[]|>`~:;,_\\/@ãçé…“”";
        var characters = new char[random.Next(maximumLength)];
        for (int i = 0; i < characters.Length; i++)
        {
            characters[i] = random.Next(10) < 7 ? structure[random.Next(structure.Length)] : (char)random.Next(0x10000);
        }

        return new string(characters);
    }

    private static void Reseal(byte[] bytes)
    {
        // Both formats put a SHA-256 digest of the header and payload after the payload.
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), bytes.Length - 48);
        SHA256.HashData(bytes.AsSpan(0, bytes.Length - 32), bytes.AsSpan(bytes.Length - 32));
    }

    private static byte[] CreateLexicalImage()
    {
        var index = new LexicalIndex(new TextAnalyzer(AnalysisLanguage.English), new Dictionary<string, double> { ["t"] = 2 });
        for (int i = 0; i < 12; i++)
        {
            index.Add($"d{i}", new Dictionary<string, string> { ["t"] = $"alpha beta {i} gamma", ["b"] = "running runs" },
                new Dictionary<string, string> { ["k"] = $"v{i % 3}" });
        }

        using var image = new MemoryStream();
        index.Save(image);
        return image.ToArray();
    }

    private static byte[] CreateGraphImage(bool useInt8)
    {
        var graph = new HnswIndex(3, useInt8 ? VectorMetric.L2 : VectorMetric.Cosine, new HnswOptions(4, 8, 8, useInt8: useInt8));
        for (int i = 0; i < 24; i++)
        {
            graph.Add($"v{i}", [i + 1, i % 5, 1]);
        }

        graph.Delete("v3");
        using var image = new MemoryStream();
        graph.Save(image);
        return image.ToArray();
    }
}
