namespace Fatia;

/// <summary>Prefers separators in priority order, falling back to extended graphemes.</summary>
public sealed class RecursiveChunker : IChunker
{
    private readonly string[] separators;

    public RecursiveChunker() : this(ChunkWriter.DefaultSeparators)
    {
    }

    public RecursiveChunker(params string[] separators)
    {
        ArgumentNullException.ThrowIfNull(separators);
        if (Array.Exists(separators, string.IsNullOrEmpty))
        {
            throw new ArgumentException("Separators must be nonempty.", nameof(separators));
        }

        this.separators = (string[])separators.Clone();
    }

    public IReadOnlyList<Chunk> Split(string text, ChunkOptions options) =>
        new ChunkWriter(text, options, separators).Finish();
}
