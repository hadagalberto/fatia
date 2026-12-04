namespace Fatia;

/// <summary>A source slice and its metadata. End offsets are exclusive.</summary>
public sealed class Chunk
{
    internal Chunk(string text, int start, int end, int? utf8Start, int? utf8End,
        int ordinal, int length, IReadOnlyList<string> headingPath, ChunkOptions options, string hash)
    {
        Text = text;
        Start = start;
        End = end;
        Utf8Start = utf8Start;
        Utf8End = utf8End;
        Ordinal = ordinal;
        Length = length;
        HeadingPath = headingPath;
        SourceId = options.SourceId;
        Page = options.Page;
        TokenCount = options.LengthFunction is TokenLength ? length : null;
        Hash = hash;
    }

    public string Text { get; }
    public int Start { get; }
    public int End { get; }
    public int? Utf8Start { get; }
    public int? Utf8End { get; }
    public int Ordinal { get; }
    public int Length { get; }
    public IReadOnlyList<string> HeadingPath { get; }
    public string? SourceId { get; }
    public int? Page { get; }
    public int? TokenCount { get; }
    public string Hash { get; }
}
