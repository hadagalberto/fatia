using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Fatia.Lexical;

public sealed partial class LexicalIndex
{
    private const int FormatVersion = 1;
    private const int HeaderSize = 16;
    private const int MaxPayloadSize = 64 * 1024 * 1024;
    private static ReadOnlySpan<byte> Magic => "FATIALEX"u8;

    public void Save(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        using var payload = new SnapshotWriter();
        lock (gate)
        {
            WritePayload(payload);
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], FormatVersion);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], payload.Bytes.Length);
        Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes];
        ComputeChecksum(header, payload.Bytes, checksum);
        destination.Write(header);
        destination.Write(payload.Bytes);
        destination.Write(checksum);
    }

    public static LexicalIndex Load(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            source.ReadExactly(header);
            if (!header[..8].SequenceEqual(Magic))
            {
                throw new InvalidDataException("The stream is not a Fatia lexical index.");
            }

            if (BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != FormatVersion)
            {
                throw new InvalidDataException("The lexical index version is unsupported.");
            }

            int size = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
            if (size is < 10 or > MaxPayloadSize)
            {
                throw new InvalidDataException("The lexical index payload length is invalid.");
            }

            byte[] payload = GC.AllocateUninitializedArray<byte>(size);
            source.ReadExactly(payload);
            Span<byte> expected = stackalloc byte[SHA256.HashSizeInBytes];
            source.ReadExactly(expected);
            Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
            ComputeChecksum(header, payload, actual);
            if (!actual.SequenceEqual(expected) || source.ReadByte() != -1)
            {
                throw new InvalidDataException("The lexical index checksum or stream length is invalid.");
            }

            return ReadPayload(payload);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("The lexical index is truncated.", exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("The lexical index contains invalid UTF-8.", exception);
        }
    }

    private static void ComputeChecksum(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        using var checksum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        checksum.AppendData(header);
        checksum.AppendData(payload);
        checksum.GetHashAndReset(destination);
    }

    private void WritePayload(SnapshotWriter writer)
    {
        writer.WriteByte((byte)Analyzer.Language);
        byte flags = (byte)((Analyzer.FoldAccents ? 1 : 0) | (Analyzer.RemoveStopWords ? 2 : 0) | (Analyzer.Stem ? 4 : 0));
        writer.WriteByte(flags);

        writer.WriteInt(boosts.Count);
        foreach ((string field, double boost) in boosts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            writer.WriteText(field);
            writer.WriteDouble(boost);
        }

        writer.WriteInt(documents.Count);
        foreach ((string id, IndexedDocument document) in documents.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            writer.WriteText(id);
            writer.WriteInt(document.Metadata.Count);
            foreach ((string key, string value) in document.Metadata.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteText(key);
                writer.WriteText(value);
            }

            writer.WriteInt(document.Fields.Count);
            foreach ((string field, var tokens) in document.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteText(field);
                writer.WriteInt(tokens.Count);
                foreach (var token in tokens)
                {
                    writer.WriteInt(token.Position);
                    writer.WriteText(token.Term);
                    writer.WriteText(token.Surface);
                }
            }
        }
    }

    private static LexicalIndex ReadPayload(ReadOnlySpan<byte> payload)
    {
        var reader = new SnapshotReader(payload);
        var language = (AnalysisLanguage)reader.ReadByte();
        byte flags = reader.ReadByte();
        if (!Enum.IsDefined(language) || (flags & ~7) != 0)
        {
            throw new InvalidDataException("The lexical index contains unsupported analysis settings.");
        }

        var index = new LexicalIndex(new TextAnalyzer(language, (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0));
        int boostCount = reader.ReadCount(13);
        for (int i = 0; i < boostCount; i++)
        {
            string field = reader.ReadText();
            double boost = reader.ReadDouble();
            if (!double.IsFinite(boost) || boost < 0 || !index.boosts.TryAdd(field, boost))
            {
                throw new InvalidDataException("The lexical index has an invalid or duplicate field boost.");
            }
        }

        int documentCount = reader.ReadCount(13);
        for (int i = 0; i < documentCount; i++)
        {
            string id = reader.ReadText();
            if (index.documents.ContainsKey(id))
            {
                throw new InvalidDataException("The lexical index has a duplicate document identifier.");
            }

            var metadata = ReadMetadata(ref reader);
            var fields = ReadFields(ref reader);
            index.AddDocument(id, new IndexedDocument(fields, metadata));
        }

        if (!reader.AtEnd)
        {
            throw new InvalidDataException("The lexical index has extra payload data.");
        }

        return index;
    }

    private static Dictionary<string, string> ReadMetadata(ref SnapshotReader reader)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        int count = reader.ReadCount(9);
        for (int i = 0; i < count; i++)
        {
            string key = reader.ReadText();
            string value = reader.ReadText(allowEmpty: true);
            if (!metadata.TryAdd(key, value))
            {
                throw new InvalidDataException("The lexical index has a duplicate metadata key.");
            }
        }

        return metadata;
    }

    private static Dictionary<string, IReadOnlyList<AnalyzedToken>> ReadFields(ref SnapshotReader reader)
    {
        var fields = new Dictionary<string, IReadOnlyList<AnalyzedToken>>(StringComparer.Ordinal);
        int count = reader.ReadCount(23);
        for (int i = 0; i < count; i++)
        {
            string key = reader.ReadText();
            int tokenCount = reader.ReadCount(14);
            if (tokenCount == 0 || fields.ContainsKey(key))
            {
                throw new InvalidDataException("The lexical index has an empty or duplicate field.");
            }

            var tokens = new AnalyzedToken[tokenCount];
            int previous = -1;
            for (int j = 0; j < tokens.Length; j++)
            {
                int position = reader.ReadInt();
                if (position <= previous)
                {
                    throw new InvalidDataException("The lexical index has invalid token positions.");
                }

                string term = reader.ReadText();
                string surface = reader.ReadText();
                if (surface.Contains('\uffff'))
                {
                    throw new InvalidDataException("The lexical index has an invalid surface form.");
                }

                tokens[j] = new AnalyzedToken(term, surface, position);
                previous = position;
            }

            fields.Add(key, tokens);
        }

        return fields;
    }

    private ref struct SnapshotReader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> remaining = bytes;

        internal readonly bool AtEnd => remaining.IsEmpty;

        internal byte ReadByte() => Take(1)[0];

        internal int ReadInt() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

        internal double ReadDouble() => BinaryPrimitives.ReadDoubleLittleEndian(Take(sizeof(double)));

        internal int ReadCount(int minimumBytesPerEntry)
        {
            int count = ReadInt();
            if (count < 0 || count > remaining.Length / minimumBytesPerEntry)
            {
                throw new InvalidDataException("The lexical index contains an invalid collection size.");
            }

            return count;
        }

        internal string ReadText(bool allowEmpty = false)
        {
            int length = ReadInt();
            if (length == 0 && !allowEmpty)
            {
                throw new InvalidDataException("The lexical index contains an empty identifier or token.");
            }

            return StrictUtf8.GetString(Take(length));
        }

        private ReadOnlySpan<byte> Take(int length)
        {
            if ((uint)length > (uint)remaining.Length)
            {
                throw new InvalidDataException("The lexical index ends within a payload value.");
            }

            var value = remaining[..length];
            remaining = remaining[length..];
            return value;
        }
    }

    private sealed class SnapshotWriter : IDisposable
    {
        private readonly MemoryStream stream = new();

        internal ReadOnlySpan<byte> Bytes => stream.GetBuffer().AsSpan(0, (int)stream.Length);

        public void Dispose() => stream.Dispose();

        internal void WriteByte(byte value)
        {
            CheckCapacity(1);
            stream.WriteByte(value);
        }

        internal void WriteInt(int value)
        {
            Span<byte> bytes = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            WriteBytes(bytes);
        }

        internal void WriteDouble(double value)
        {
            Span<byte> bytes = stackalloc byte[sizeof(double)];
            BinaryPrimitives.WriteDoubleLittleEndian(bytes, value);
            WriteBytes(bytes);
        }

        internal void WriteText(string value)
        {
            int size = StrictUtf8.GetByteCount(value);
            WriteInt(size);
            CheckCapacity(size);
            stream.Write(StrictUtf8.GetBytes(value));
        }

        private void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            CheckCapacity(bytes.Length);
            stream.Write(bytes);
        }

        private void CheckCapacity(int additional)
        {
            if (additional > MaxPayloadSize - stream.Length)
            {
                throw new InvalidOperationException("The lexical index payload exceeds 64 MiB.");
            }
        }
    }
}
