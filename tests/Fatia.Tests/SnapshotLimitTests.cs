using System.Buffers.Binary;
using Fatia.Lexical;
using Fatia.Vectors;

namespace Fatia.Tests;

public sealed class SnapshotLimitTests
{
    [Theory]
    [InlineData("FATIALEX", 9)]
    [InlineData("FATIALEX", 64 * 1024 * 1024 + 1)]
    [InlineData("FATIAHNS", 37)]
    [InlineData("FATIAHNS", 64 * 1024 * 1024 + 1)]
    public void InvalidDeclaredSizesAreRejectedWithoutReadingABody(string signature, int size)
    {
        // The v1 layout in docs/lexical.md and docs/vectors.md starts with 16 bytes.
        // A stream that fails on the first payload read distinguishes a header check from
        // an eventual error after a hostile length has been used to allocate a buffer.
        var header = new byte[16];
        for (int i = 0; i < signature.Length; i++)
        {
            header[i] = (byte)signature[i];
        }

        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), size);
        using var source = new HeaderOnlyStream(header);
        Assert.Throws<InvalidDataException>(() => signature == "FATIALEX"
            ? (object)LexicalIndex.Load(source) : HnswIndex.Load(source));
    }

    [Theory]
    [InlineData("FATIALEX", true)]
    [InlineData("FATIALEX", false)]
    [InlineData("FATIAHNS", true)]
    [InlineData("FATIAHNS", false)]
    public void TruncatedPayloadDoesNotAllocateTheSizeDeclaredInTheHeader(string signature, bool seekable)
    {
        // The v1 format includes a 16-byte header and a 32-byte SHA-256 digest.
        // A size of 64 MiB is in range but a stream containing only 17 bytes
        // cannot contain any such snapshot. A small read buffer is sufficient.
        var bytes = new byte[17];
        System.Text.Encoding.ASCII.GetBytes(signature, bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 64 * 1024 * 1024);
        using var source = new TestSnapshotStream(bytes, seekable);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => signature == "FATIALEX"
            ? (object)LexicalIndex.Load(source) : HnswIndex.Load(source));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 512 * 1024);
    }

    [Fact]
    public void NonSeekableSnapshotsCanSpanMultipleReadBuffers()
    {
        // The v1 format stores arbitrary length-prefixed UTF-8 metadata and IDs
        // within the payload cap. Neither loader requires a seekable stream.
        string label = new('a', 20_000);
        var lexical = new LexicalIndex();
        lexical.Add("lexical", new Dictionary<string, string> { ["title"] = "quartz" },
            new Dictionary<string, string> { ["label"] = label });
        using var lexOutput = new MemoryStream();
        lexical.Save(lexOutput);
        using var lexInput = new TestSnapshotStream(lexOutput.ToArray(), seekable: false);
        var lexicalHit = Assert.Single(LexicalIndex.Load(lexInput).Search("quartz",
            filter: new Dictionary<string, string> { ["label"] = label }));
        Assert.Equal("lexical", lexicalHit.Id);

        var vectors = new HnswIndex(1, VectorMetric.Dot);
        vectors.Add(label, [2]);
        using var vectorOutput = new MemoryStream();
        vectors.Save(vectorOutput);
        using var vectorInput = new TestSnapshotStream(vectorOutput.ToArray(), seekable: false);
        var vectorHit = Assert.Single(HnswIndex.Load(vectorInput).Search([3]));
        Assert.Equal(label, vectorHit.Id);
        Assert.Equal(6, vectorHit.Score);
    }

    private sealed class TestSnapshotStream(byte[] bytes, bool seekable) : MemoryStream(bytes)
    {
        public override bool CanSeek => seekable;
        public override long Length => seekable ? base.Length : throw new NotSupportedException();
        public override long Position
        {
            get => seekable ? base.Position : throw new NotSupportedException();
            set
            {
                if (!seekable)
                {
                    throw new NotSupportedException();
                }

                base.Position = value;
            }
        }
    }

    private sealed class HeaderOnlyStream(byte[] header) : MemoryStream(header, 0, header.Length, false, true)
    {
        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length > Length - Position)
            {
                throw new InvalidOperationException("The loader attempted to read a payload.");
            }

            GetBuffer().AsSpan((int)Position, buffer.Length).CopyTo(buffer);
            Position += buffer.Length;
            return buffer.Length;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int ReadByte() => Position < Length
            ? base.ReadByte() : throw new InvalidOperationException("The loader attempted to read a payload.");
    }
}
