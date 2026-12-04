using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Fatia.Vectors;

public sealed partial class HnswIndex
{
    private const int FormatVersion = 1;
    private const int HeaderSize = 16;
    private const int SettingsSize = 38;
    private const int MaxPayloadSize = 64 * 1024 * 1024;
    private static ReadOnlySpan<byte> Magic => "FATIAHNS"u8;

    /// <summary>Writes a versioned SHA-256-checked snapshot and leaves the stream open.</summary>
    public void Save(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        using var snapshot = new MemoryStream();
        using (var writer = new BinaryWriter(snapshot, Encoding.UTF8, leaveOpen: true))
        {
            lock (gate)
            {
                int size = GetPayloadSize();
                snapshot.Capacity = HeaderSize + size;
                writer.Write(Magic);
                writer.Write(FormatVersion);
                writer.Write(size);
                WritePayload(writer);
            }
        }

        var bytes = snapshot.GetBuffer().AsSpan(0, (int)snapshot.Length);
        Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, checksum);
        destination.Write(bytes);
        destination.Write(checksum);
    }

    /// <summary>Loads one complete snapshot and leaves the stream open.</summary>
    public static HnswIndex Load(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            source.ReadExactly(header);
            if (!header[..8].SequenceEqual(Magic) || BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != FormatVersion)
            {
                throw new InvalidDataException("The HNSW snapshot signature or version is unsupported.");
            }

            int size = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
            if (size is < SettingsSize or > MaxPayloadSize)
            {
                throw new InvalidDataException("The HNSW snapshot payload length is invalid.");
            }

            byte[] payload = GC.AllocateUninitializedArray<byte>(size);
            source.ReadExactly(payload);
            Span<byte> expected = stackalloc byte[SHA256.HashSizeInBytes];
            source.ReadExactly(expected);
            Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
            using var checksum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            checksum.AppendData(header);
            checksum.AppendData(payload);
            checksum.GetHashAndReset(actual);
            if (!actual.SequenceEqual(expected) || source.ReadByte() != -1)
            {
                throw new InvalidDataException("The HNSW snapshot checksum or stream length is invalid.");
            }

            return ReadPayload(payload);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("The HNSW snapshot is truncated.", exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("The HNSW snapshot contains invalid UTF-8.", exception);
        }
    }

    private long EncodedVectorSize => Options.UseInt8 ? (long)sizeof(double) + Dimensions : (long)sizeof(float) * Dimensions;

    private int GetPayloadSize()
    {
        long total = SettingsSize;
        foreach (var node in nodes)
        {
            total += sizeof(int) + 2L + VectorData.StrictUtf8.GetByteCount(node.Id) + EncodedVectorSize;
            foreach (var links in node.Links)
            {
                total += sizeof(int) * (1 + links.Count);
            }

            if (total > MaxPayloadSize)
            {
                throw new InvalidOperationException("The HNSW snapshot payload exceeds 64 MiB.");
            }
        }

        return (int)total;
    }

    private void WritePayload(BinaryWriter writer)
    {
        writer.Write(Dimensions);
        writer.Write((byte)Metric);
        writer.Write(Options.UseInt8);
        writer.Write(Options.M);
        writer.Write(Options.EfConstruction);
        writer.Write(Options.EfSearch);
        writer.Write(Options.Seed);
        writer.Write(randomState);
        writer.Write(entryPoint);
        writer.Write(nodes.Count);
        foreach (var node in nodes)
        {
            byte[] id = VectorData.StrictUtf8.GetBytes(node.Id);
            writer.Write(id.Length);
            writer.Write(id);
            writer.Write(node.Deleted);
            writer.Write((byte)node.Level);
            if (node.Vector.Coordinates is float[] coordinates)
            {
                foreach (float coordinate in coordinates)
                {
                    writer.Write(coordinate);
                }
            }
            else
            {
                writer.Write(node.Vector.Scale);
                writer.Write(MemoryMarshal.AsBytes(node.Vector.Codes.AsSpan()));
            }

            foreach (var links in node.Links)
            {
                writer.Write(links.Count);
                foreach (int ordinal in links)
                {
                    writer.Write(ordinal);
                }
            }
        }
    }

    private static HnswIndex ReadPayload(ReadOnlySpan<byte> payload)
    {
        var reader = new SnapshotReader(payload);
        int dimensions = reader.ReadInt();
        var metric = (VectorMetric)reader.ReadByte();
        byte encoding = reader.ReadByte();
        int m = reader.ReadInt();
        int efConstruction = reader.ReadInt();
        int efSearch = reader.ReadInt();
        int seed = reader.ReadInt();
        ulong state = reader.ReadUInt64();
        int entry = reader.ReadInt();
        int count = reader.ReadInt();
        if (dimensions <= 0 || !Enum.IsDefined(metric) || encoding > 1 ||
            m is < 2 or > 128 || efConstruction < m || efSearch <= 0)
        {
            throw new InvalidDataException("The HNSW snapshot settings are invalid.");
        }

        var index = new HnswIndex(dimensions, metric, new HnswOptions(m, efConstruction, efSearch, seed, encoding == 1))
        {
            randomState = state,
            entryPoint = entry,
        };

        // Minimum node size includes a one-byte ID and one layer's degree.
        if (count < 0 || count > reader.RemainingLength / (11 + index.EncodedVectorSize) ||
            (count == 0 ? entry != -1 : (uint)entry >= (uint)count))
        {
            throw new InvalidDataException("The HNSW snapshot node count or entry point is invalid.");
        }

        int highestLevel = -1;
        var seenLinks = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            string id = VectorData.StrictUtf8.GetString(reader.Take(reader.ReadInt()));
            byte deleted = reader.ReadByte();
            byte level = reader.ReadByte();
            if (id.Length == 0 || deleted > 1 || level > MaximumLevel ||
                (deleted == 0 && !index.live.TryAdd(id, i)))
            {
                throw new InvalidDataException("The HNSW snapshot node metadata is invalid.");
            }

            var node = new Node(id, index.ReadVector(ref reader), level) { Deleted = deleted == 1 };
            for (int layer = 0; layer <= level; layer++)
            {
                int degree = reader.ReadInt();
                if (degree < 0 || degree > index.LayerCapacity(layer))
                {
                    throw new InvalidDataException("The HNSW snapshot node degree is invalid.");
                }

                seenLinks.Clear();
                for (int j = 0; j < degree; j++)
                {
                    int ordinal = reader.ReadInt();
                    if ((uint)ordinal >= (uint)count || ordinal == i || !seenLinks.Add(ordinal))
                    {
                        throw new InvalidDataException("The HNSW snapshot contains an invalid link.");
                    }

                    node.Links[layer].Add(ordinal);
                }
            }

            highestLevel = Math.Max(highestLevel, level);
            index.nodes.Add(node);
        }

        if (reader.RemainingLength != 0 || (entry >= 0 && index.nodes[entry].Level != highestLevel))
        {
            throw new InvalidDataException("The HNSW snapshot entry layer or payload length is invalid.");
        }

        foreach (var node in index.nodes)
        {
            for (int layer = 1; layer <= node.Level; layer++)
            {
                foreach (int ordinal in node.Links[layer])
                {
                    if (index.nodes[ordinal].Level < layer)
                    {
                        throw new InvalidDataException("The HNSW snapshot link target is absent from its layer.");
                    }
                }
            }
        }

        return index;
    }

    private VectorData ReadVector(ref SnapshotReader reader)
    {
        if (!Options.UseInt8)
        {
            var bytes = reader.Take(Dimensions * sizeof(float));
            var coordinates = new float[Dimensions];
            for (int i = 0; i < coordinates.Length; i++)
            {
                coordinates[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes[(i * sizeof(float))..]);
            }

            if (!VectorData.Measure(coordinates, out double squares, out _) ||
                (Metric == VectorMetric.Cosine && Math.Abs(squares - 1) > 2e-6))
            {
                throw new InvalidDataException("The HNSW snapshot contains invalid float coordinates.");
            }

            return new VectorData(coordinates);
        }

        double scale = BinaryPrimitives.ReadDoubleLittleEndian(reader.Take(sizeof(double)));
        var codes = MemoryMarshal.Cast<byte, sbyte>(reader.Take(Dimensions));
        int maximum = 0;
        foreach (int code in codes)
        {
            maximum = Math.Max(maximum, Math.Abs(code));
        }

        bool valid = maximum == 0
            ? scale == 0 && Metric != VectorMetric.Cosine
            : maximum == sbyte.MaxValue && scale is >= VectorData.MinimumScale and <= VectorData.MaximumScale;
        if (!valid)
        {
            throw new InvalidDataException("The HNSW snapshot contains invalid int8 coordinates or scale.");
        }

        return new VectorData(codes.ToArray(), scale);
    }

    private ref struct SnapshotReader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> remaining = bytes;
        internal readonly int RemainingLength => remaining.Length;

        internal byte ReadByte() => Take(1)[0];
        internal int ReadInt() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));
        internal ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));

        internal ReadOnlySpan<byte> Take(int length)
        {
            if ((uint)length > (uint)remaining.Length)
            {
                throw new InvalidDataException("The HNSW snapshot ends within a payload field.");
            }

            var result = remaining[..length];
            remaining = remaining[length..];
            return result;
        }
    }
}
