namespace Fatia;

public interface IChunker
{
    /// <summary>Splits the source into ordered, nonempty slices.</summary>
    IReadOnlyList<Chunk> Split(string text, ChunkOptions options);
}
