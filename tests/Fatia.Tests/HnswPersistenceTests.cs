using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Fatia.Vectors;
using FsCheck;
using FsCheck.Xunit;

namespace Fatia.Tests;

public sealed class HnswPersistenceTests
{
    [Fact]
    public void LoadsIndependentLittleEndianSnapshot()
    {
        byte[] fixture = Snapshot();
        using var source = new MemoryStream(fixture);
        var index = HnswIndex.Load(source);
        // The fixture has a deleted entry and a live node reached through it.
        // Query 5, live vector 2, so L2 is 3.
        var hit = Assert.Single(index.Search([5], allowedIds: ["a", "b"]));
        Assert.Equal("b", hit.Id);
        Assert.Equal(3, hit.Score);
        Assert.Equal(1, index.TombstoneCount);
        Assert.Equal(1, index.Count);
        Assert.Equal(fixture, Save(index));

        using var quantized = new MemoryStream(Snapshot(quantized: true));
        var int8 = HnswIndex.Load(quantized);
        Assert.True(int8.Options.UseInt8);
        Assert.Equal(3, Assert.Single(int8.Search([5])).Score, 12);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(54)]
    [InlineData(-1)]
    public void RejectsFlippedHeaderPayloadAndDigestBytes(int position)
    {
        byte[] bytes = Snapshot();
        bytes[position < 0 ? bytes.Length - 1 : position] ^= 1;
        Reject(bytes);
    }

    [Property(MaxTest = 60, Replay = "47503,11131")]
    public bool RoundTripPreservesLiveIdsAndEuclideanDistances(DoNotSize<int> generatedSeed)
    {
        // DoNotSize spans the whole int range. A sized int stays within about [-100, 100].
        int seed = generatedSeed.Item;
        var random = new Random(seed);
        var graph = new HnswIndex(1, VectorMetric.L2, new HnswOptions(seed: seed));
        var expected = new List<(string Id, double Score)>();
        for (int i = 0; i < 8; i++)
        {
            string id = $"λ-{i}";
            int coordinate = random.Next(-3, 4);
            graph.Add(id, [coordinate]);
            if (random.Next(2) == 0)
            {
                Assert.True(graph.Delete(id));
            }
            else
            {
                // In one dimension the distance to query 0 is |coordinate|.
                expected.Add((id, Math.Abs(coordinate)));
            }
        }

        using var source = new MemoryStream(Save(graph));
        var restored = HnswIndex.Load(source);
        Assert.Equal(expected.Count, restored.Count);
        Assert.Equal(8 - expected.Count, restored.TombstoneCount);
        var hits = restored.Search([0]);
        Assert.Equal(expected.OrderBy(row => row.Score).ThenBy(row => row.Id, StringComparer.Ordinal),
            hits.Select(hit => (hit.Id, hit.Score)));
        return true;
    }

    [Theory]
    [InlineData(30)] // Flipping a low bit of efSearch leaves it valid.
    [InlineData(61)] // Flipping a float mantissa bit leaves the vector finite.
    [InlineData(-1)] // Independently corrupt the checksum.
    public void RejectsSingleBitCorruption(int position)
    {
        byte[] bytes = Snapshot();
        bytes[position < 0 ? bytes.Length - 1 : position] ^= 1;
        Reject(bytes);
    }

    [Fact]
    public void RejectsAllTruncationsTrailingDataAndOversizedPayload()
    {
        byte[] bytes = Snapshot();
        for (int length = 0; length < bytes.Length; length++)
        {
            Reject(bytes[..length]);
        }

        Reject([.. bytes, 0]);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), (64 * 1024 * 1024) + 1);
        Reject(bytes);
    }

    [Theory]
    [InlineData(16, 0)] // dimensions
    [InlineData(20, 99)] // metric
    [InlineData(21, 2)] // quantization flags
    [InlineData(22, 1)] // M
    [InlineData(26, 1)] // efConstruction
    [InlineData(30, 0)] // efSearch
    [InlineData(46, 2)] // entry index
    [InlineData(46, 255)]
    [InlineData(50, 255)] // node count
    [InlineData(54, 0)] // ID byte length
    [InlineData(58, 255)] // invalid UTF-8
    [InlineData(59, 2)] // tombstone tag
    [InlineData(60, 33)] // level
    [InlineData(64, 127)] // float exponent with the preceding byte set below
    [InlineData(65, 5)] // neighbor count above 2M
    [InlineData(69, 0)] // self edge
    [InlineData(69, 2)] // out of range edge
    public void RejectsMalformedPayloadEvenWithValidChecksum(int position, byte value)
    {
        byte[] bytes = Snapshot();
        bytes[position] = value;
        if (position == 64)
        {
            bytes[63] = 128;
        }

        Sign(bytes);
        Reject(bytes);
    }

    [Fact]
    public void RejectsDuplicateLiveIdsAndNeighborsAndWrongEntryLevel()
    {
        Reject(Snapshot(duplicateIds: true));
        Reject(Snapshot(duplicateLinks: true));
        Reject(Snapshot(wrongEntry: true));
        Reject(Snapshot(extraPayload: true));
        Reject(Snapshot(wrongLayer: true));
    }

    [Theory]
    [InlineData(0, 127)] // Zero scale with nonzero code.
    [InlineData(long.MaxValue, 127)] // NaN scale.
    [InlineData(0x3ff0000000000000, 128)] // -128 is outside the symmetric range.
    [InlineData(0x3ff0000000000000, 126)] // A nonzero vector must have a full-scale coordinate.
    public void RejectsInvalidQuantization(long scaleBits, byte code)
    {
        const int scaleOffset = 61;
        byte[] bytes = Snapshot(quantized: true);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(scaleOffset), scaleBits);
        bytes[scaleOffset + sizeof(double)] = code;
        Sign(bytes);
        Reject(bytes);
    }

    internal static byte[] Save(HnswIndex index)
    {
        using var destination = new MemoryStream();
        index.Save(destination);
        Assert.True(destination.CanWrite);
        return destination.ToArray();
    }

    private static void Reject(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        Assert.Throws<InvalidDataException>(() => HnswIndex.Load(stream));
        Assert.True(stream.CanRead);
    }

    private static byte[] Snapshot(bool duplicateIds = false, bool duplicateLinks = false,
        bool wrongEntry = false, bool extraPayload = false, bool quantized = false, bool wrongLayer = false)
    {
        // Independent fixture assembled from the documented v1 field order.
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("FATIAHNS"u8);
        writer.Write(1);
        writer.Write(0); // Size filled after the payload is written.
        writer.Write(1); // Dimensions.
        writer.Write((byte)2); // Euclidean metric.
        writer.Write(quantized ? (byte)1 : (byte)0);
        writer.Write(2); // M.
        writer.Write(8); // efConstruction.
        writer.Write(4); // efSearch.
        writer.Write(42); // Seed.
        writer.Write(123UL); // Generator state.
        writer.Write(wrongEntry ? 1 : 0);
        writer.Write(2);
        Node("a", deleted: !duplicateIds, 1, wrongEntry || wrongLayer ? (byte)1 : (byte)0, duplicateLinks ? [1, 1] : [1]);
        Node(duplicateIds ? "a" : "b", deleted: false, 2, 0, [0]);
        if (extraPayload)
        {
            writer.Write((byte)0);
        }

        writer.Write(new byte[32]);
        byte[] bytes = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), bytes.Length - 48);
        Sign(bytes);
        return bytes;

        void Node(string id, bool deleted, float coordinate, byte level, int[] links)
        {
            writer.Write(1);
            writer.Write(Encoding.UTF8.GetBytes(id));
            writer.Write(deleted);
            writer.Write(level);
            if (quantized)
            {
                writer.Write(coordinate / 127d);
                writer.Write((sbyte)127);
            }
            else
            {
                writer.Write(coordinate);
            }

            writer.Write(links.Length);
            foreach (int link in links)
            {
                writer.Write(link);
            }

            if (level > 0)
            {
                writer.Write(wrongLayer ? 1 : 0);
                if (wrongLayer)
                {
                    writer.Write(1); // Node 1 is absent from layer 1.
                }
            }
        }
    }

    private static void Sign(byte[] bytes) => SHA256.HashData(bytes.AsSpan(0, bytes.Length - 32), bytes.AsSpan(^32));
}
