using System.Security.Cryptography;

namespace Fatia.Vectors;

internal static class SnapshotPayload
{
    internal static ReadOnlySpan<byte> Read(Stream source, int size)
    {
        if (source.CanSeek)
        {
            if (source.Length - source.Position < size + SHA256.HashSizeInBytes)
            {
                throw new EndOfStreamException();
            }

            byte[] payload = GC.AllocateUninitializedArray<byte>(size);
            source.ReadExactly(payload);
            return payload;
        }

        // A nonseekable stream cannot prove its length. Grow the buffer only
        // for data it actually delivers, keeping the checksum in the stream.
        using var buffered = new MemoryStream();
        Span<byte> block = stackalloc byte[8192];
        int remaining = size;
        while (remaining > 0)
        {
            var next = block[..Math.Min(block.Length, remaining)];
            source.ReadExactly(next);
            buffered.Write(next);
            remaining -= next.Length;
        }

        return buffered.GetBuffer().AsSpan(0, size);
    }
}
