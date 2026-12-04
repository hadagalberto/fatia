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
