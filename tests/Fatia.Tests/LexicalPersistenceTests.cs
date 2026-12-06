using System.Buffers.Binary;
using System.Security.Cryptography;
using Fatia.Lexical;
using FsCheck;
using FsCheck.Xunit;

namespace Fatia.Tests;

public sealed class LexicalPersistenceTests
{
    [Fact]
    public void VersionOneEmptyImageMatchesIndependentBinaryVector()
    {
        // "FATIALEX", version 1, payload length 10, language 0, flags 7, two zero counts.
        // The SHA-256 footer was computed with Node's crypto.createHash over those 26 bytes.
        byte[] known = Convert.FromHexString(
            "46415449414c4558010000000a00000000070000000000000000" +
            "d44d17c1cf477403a91fd1f7f5f13acae1b9c8e22b7f1c93a3c5cf846d267254");
        using var source = new MemoryStream(known, writable: false);
        Assert.Equal(0, LexicalIndex.Load(source).Count);
        Assert.Equal(known, Save(new LexicalIndex()));
    }

    [Property(MaxTest = 60, Replay = "47507,11137")]
    public bool RoundTripMatchesCorpusAndIndependentScore(DoNotSize<int> generatedSeed)
    {
        // DoNotSize spans the whole int range. A sized int stays within about [-100, 100].
        int seed = generatedSeed.Item;
        var random = new Random(seed);
        var index = new LexicalIndex();
        var expected = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < 8; i++)
        {
            string id = ((char)('a' + i)).ToString();
            int frequency = random.Next(0, 6);
            index.Add(id, LexicalIndexTests.Text(string.Join(' ',
                Enumerable.Repeat("mint", frequency).Concat(Enumerable.Repeat("hay", 6 - frequency)))));
            if (frequency > 0)
            {
                expected.Add(id, frequency);
            }
        }

        using var image = new MemoryStream(Save(index));
        var restored = LexicalIndex.Load(image);
        var hits = restored.Search("mint");
        Assert.Equal(8, restored.Count);
        Assert.Equal(expected.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key), hits.Select(hit => hit.Id));
        // All fields have the same length, so Lucene BM25's denominator is tf+1.2.
        // https://lucenenet.apache.org/docs/4.8.0-beta00018/api/core/Lucene.Net.Search.Similarities.BM25Similarity.html
        double idf = Math.Log(9 / (expected.Count + 0.5));
        foreach (var hit in hits)
        {
            int frequency = expected[hit.Id];
            Assert.Equal(idf * 2.2 * frequency / (frequency + 1.2), hit.Score, 12);
        }

        return true;
    }

    [Fact]
    public void RoundTripPreservesPositionsSurfacesBoostsSettingsAndUpdates()
    {
        var index = new LexicalIndex(new TextAnalyzer(AnalysisLanguage.Portuguese, foldAccents: false),
            new Dictionary<string, double> { ["title"] = 2 });
        index.Add("💡", new Dictionary<string, string> { ["title"] = "canções e café" },
            new Dictionary<string, string> { ["tipo"] = "público" });
        index.Add("other", new Dictionary<string, string> { ["title"] = "chá" });
        using var image = new MemoryStream(Save(index));
        var restored = LexicalIndex.Load(image);
        Assert.True(image.CanRead);
        Assert.Equal(AnalysisLanguage.Portuguese, restored.Analyzer.Language);
        Assert.False(restored.Analyzer.FoldAccents);
        Assert.True(restored.Analyzer.Stem);
        Assert.True(restored.Analyzer.RemoveStopWords);
        Assert.Empty(restored.Search("cafe"));
        Assert.Empty(restored.Search("canções café", match: LexicalMatch.Phrase));
        var hit = Assert.Single(restored.Search("canções e café", match: LexicalMatch.Phrase,
            filter: new Dictionary<string, string> { ["tipo"] = "público" }, scoring: new Bm25Options(b: 0)));
        Assert.Equal("💡", hit.Id);
        Assert.Equal(4 * Math.Log(2), hit.Score, 12);
        Assert.Equal("💡", Assert.Single(restored.Search("cançõ", match: LexicalMatch.Prefix)).Id);
        Assert.True(restored.Update("💡", LexicalIndexTests.Text("semente")));
        Assert.True(restored.Delete("other"));
        Assert.Empty(restored.Search("cançõ", match: LexicalMatch.Prefix));
        Assert.Equal("💡", Assert.Single(restored.Search("semente")).Id);
    }

    [Fact]
    public void EquivalentIndexesHaveIdenticalImagesAcrossMutationAndEnumerationOrder()
    {
        var first = new LexicalIndex();
        first.Add("b", LexicalIndexTests.Text("mint"));
        first.Add("a", new Dictionary<string, string> { ["title"] = "violet", ["body"] = "seed" },
            new Dictionary<string, string> { ["category"] = "flower", ["note"] = "" });

        var second = new LexicalIndex();
        second.Add("a", LexicalIndexTests.Text("old data"));
        second.Add("b", LexicalIndexTests.Text("mint"));
        Assert.True(second.Update("a", new Dictionary<string, string> { ["body"] = "seed", ["title"] = "violet" },
            new Dictionary<string, string> { ["note"] = "", ["category"] = "flower" }));

        // The independent requirements are ordinal key order and serialization of the current state.
        // Both histories describe the same snapshot, so the serialized bytes must be identical.
        Assert.True(Save(first).AsSpan().SequenceEqual(Save(second)));
        using var stream = new MemoryStream(Save(second));
        Assert.Equal("a", Assert.Single(LexicalIndex.Load(stream).Search("violet",
            filter: new Dictionary<string, string> { ["note"] = "" })).Id);
    }

    [Fact]
    public void EverySingleByteFlipTruncationAndTrailingByteIsRejected()
    {
        var index = new LexicalIndex();
        index.Add("a", LexicalIndexTests.Text("mint mint"), new Dictionary<string, string> { ["stage"] = "new" });
        byte[] image = Save(index);
        for (int i = 0; i < image.Length; i++)
        {
            using var truncated = new MemoryStream(image, 0, i);
            Assert.Throws<InvalidDataException>(() => LexicalIndex.Load(truncated));
            byte[] corrupt = (byte[])image.Clone();
            corrupt[i] ^= 0x01;
            using var stream = new MemoryStream(corrupt);
            Assert.Throws<InvalidDataException>(() => LexicalIndex.Load(stream));
        }

        using var trailing = new MemoryStream([.. image, 0]);
        Assert.Throws<InvalidDataException>(() => LexicalIndex.Load(trailing));
    }

    [Fact]
    public void UnknownVersionAndOversizedHeaderAreRejectedWithoutReadingBody()
    {
        byte[] image = Save(new LexicalIndex());
        // v1 uses 8 bytes of magic followed by little-endian Int32 version and payload length.
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(8), 2);
        using var unknown = new MemoryStream(image);
        Assert.Throws<InvalidDataException>(() => LexicalIndex.Load(unknown));
        Assert.Equal(16, unknown.Position);

        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(8), 1);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(12), int.MaxValue);
        using var oversized = new MemoryStream(image);
        Assert.Throws<InvalidDataException>(() => LexicalIndex.Load(oversized));
        Assert.Equal(16, oversized.Position);
    }

    [Fact]
    public void OversizedSnapshotFailsBeforeWritingToDestination()
    {
        var index = new LexicalIndex();
        // 64 copies already exceed 64 MiB once the metadata headers are included.
        string value = new('x', 1024 * 1024);
        for (int i = 0; i < 64; i++)
        {
            index.Add(((char)('!' + i)).ToString(), LexicalIndexTests.Text(""),
                new Dictionary<string, string> { ["large"] = value });
        }

        using var destination = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => index.Save(destination));
        Assert.Equal(0, destination.Length);
    }

    [Theory]
    [InlineData(16, 255)] // unknown analysis language
    [InlineData(17, 128)] // reserved flags
    [InlineData(18, int.MaxValue)] // impossible boost count
    [InlineData(22, int.MaxValue)] // impossible document count
    [InlineData(26, -1)] // negative identifier length
    [InlineData(30, 255)] // invalid UTF-8 identifier
    [InlineData(51, -1)] // negative token position
    [InlineData(55, 0)] // empty stem
    [InlineData(63, int.MaxValue)] // oversized surface length
    public void RejectsMalformedPayloadsEvenWithARecomputedChecksum(int offset, int value)
    {
        var index = new LexicalIndex();
        index.Add("a", LexicalIndexTests.Text("mint"));
        byte[] image = Save(index);
        if (offset is 16 or 17 or 30)
        {
            image[offset] = (byte)value;
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset), value);
        }

        AssertRejectedAfterResealing(image);
    }

    [Fact]
    public void RejectsUnparsedBytesInsideTheDeclaredPayload()
    {
        // The v1 layout ends after the last document. An empty index has ten
        // payload bytes: language, flags, and two zero Int32 counts. The extra
        // byte is inside the declared payload and covered by a fresh checksum.
        byte[] image = new byte[16 + 11 + SHA256.HashSizeInBytes];
        Convert.FromHexString("46415449414c4558010000000b00000000070000000000000000ff").CopyTo(image, 0);
        AssertRejectedAfterResealing(image);
    }

    [Fact]
    public void RejectsSurfaceFormContainingThePrefixUpperBoundSentinel()
    {
        // U+FFFF is a Unicode noncharacter and cannot occur in a token from
        // the analyzer. Prefix traversal reserves it as its exclusive upper bound.
        var index = new LexicalIndex();
        index.Add("a", LexicalIndexTests.Text("hay"));
        byte[] image = Save(index);
        int surface = image.AsSpan(0, image.Length - SHA256.HashSizeInBytes).LastIndexOf("hay"u8);
        Assert.True(surface >= 0);
        new byte[] { 0xef, 0xbf, 0xbf }.CopyTo(image, surface);
        AssertRejectedAfterResealing(image);
    }

    [Fact]
    public void RejectsDuplicateEntriesAndNonIncreasingPositionsWithARecomputedChecksum()
    {
        // Produce otherwise valid snapshots and replace equal-width keys or positions. The
        // format requires unique keys per map and strictly increasing positions per field.
        var index = new LexicalIndex(fieldBoosts: new Dictionary<string, double> { ["A"] = 1, ["B"] = 2 });
        index.Add("X", new Dictionary<string, string> { ["C"] = "mint hay", ["D"] = "seed" },
            new Dictionary<string, string> { ["E"] = "x", ["F"] = "y" });
        index.Add("Y", LexicalIndexTests.Text("mint"));
        byte[] valid = Save(index);
        foreach ((byte from, byte to) in new (byte, byte)[]
                 { ((byte)'B', (byte)'A'), ((byte)'D', (byte)'C'), ((byte)'F', (byte)'E'), ((byte)'Y', (byte)'X') })
        {
            byte[] invalid = (byte[])valid.Clone();
            var payload = invalid.AsSpan(16, invalid.Length - 48);
            int offset = payload.IndexOf(from);
            Assert.InRange(offset, 0, payload.Length - 1);
            payload[offset] = to;
            AssertRejectedAfterResealing(invalid);
        }

        byte[] duplicatePosition = (byte[])valid.Clone();
        int hay = duplicatePosition.AsSpan(0, duplicatePosition.Length - 32).IndexOf("hay"u8);
        Assert.InRange(hay, 8, duplicatePosition.Length - 32);
        BinaryPrimitives.WriteInt32LittleEndian(duplicatePosition.AsSpan(hay - 8), 0);
        AssertRejectedAfterResealing(duplicatePosition);
    }

    private static void AssertRejectedAfterResealing(byte[] image)
    {
        // A valid SHA-256 digest alone cannot make a malformed v1 payload valid.
        SHA256.HashData(image.AsSpan(0, image.Length - 32), image.AsSpan(image.Length - 32));
        using var corrupt = new MemoryStream(image);
        Assert.Throws<InvalidDataException>(() => LexicalIndex.Load(corrupt));
    }

    private static byte[] Save(LexicalIndex index)
    {
        using var stream = new MemoryStream();
        index.Save(stream);
        Assert.True(stream.CanWrite);
        return stream.ToArray();
    }
}
