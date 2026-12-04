using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;

namespace Fatia;

/// <summary>Groups CommonMark blocks with GFM pipe-table support and top-level heading paths.</summary>
public sealed class MarkdownChunker : IChunker
{
    public IReadOnlyList<Chunk> Split(string text, ChunkOptions options)
    {
        var writer = new ChunkWriter(text, options);
        var document = Parse(text);
        var path = new List<(int Level, string Label)>();
        foreach (var block in document)
        {
            if (block is LinkReferenceDefinitionGroup || block.Span.Start >= text.Length)
            {
                continue;
            }

            int start = SourceLine.FindStart(text, block.Span.Start);
            int end = BlockEnd(text, block, start);
            if (block is HeadingBlock heading)
            {
                while (path.Count > 0 && path[^1].Level >= heading.Level)
                {
                    path.RemoveAt(path.Count - 1);
                }

                path.Add((heading.Level, Label(text, start, end, heading)));
                writer.BeginSection(start, Array.AsReadOnly(path.Select(item => item.Label).ToArray()));
            }
            else
            {
                writer.AddUnit(start);
            }

            writer.AddUnit(end);
        }

        return writer.Finish();
    }

    private static int BlockEnd(string text, Block block, int start)
    {
        // CommonMark §4.5 closes an unclosed top-level fence at EOF. Markdig's
        // span can stop at the opener when the block has no closing fence.
        if (block is FencedCodeBlock { ClosingFencedCharCount: 0 })
        {
            int end = text.Length;
            if (text[end - 1] == '\n')
            {
                end--;
            }

            return end > 0 && text[end - 1] == '\r' ? end - 1 : end;
        }

        return SourceLine.Read(text, Math.Clamp(block.Span.End, start, text.Length)).ContentEnd;
    }

    private static MarkdownDocument Parse(string text)
    {
        try
        {
            return Markdown.Parse(text, new MarkdownPipelineBuilder { PreciseSourceLocation = true }
                .UsePipeTables(new PipeTableOptions { UseGfmRules = true }).Build());
        }
        catch (ArgumentException exception) when (exception.Message.StartsWith(
            "Markdown elements in the input are too deeply nested", StringComparison.Ordinal))
        {
            // Fall back to source-only splitting when Markdig rejects pathological nesting.
            return new MarkdownDocument();
        }
    }

    private static string Label(string text, int start, int end, HeadingBlock heading)
    {
        if (heading.IsSetext)
        {
            // CommonMark §4.3 and example 215: link reference definitions at the start of the
            // paragraph are not heading content, although Markdig's block span includes them.
            int underline = SourceLine.FindStart(text, end);
            int labelStart = heading.Inline is { Span.Start: int inlineStart } && inlineStart > start && inlineStart < underline
                ? inlineStart
                : start;
            return text.AsSpan(labelStart, underline - labelStart).Trim(" \t\r\n").ToString();
        }

        var source = text.AsSpan(heading.Span.Start + heading.Level, end - heading.Span.Start - heading.Level)
            .TrimEnd(" \t");
        int afterLabel = source.Length;
        while (afterLabel > 0 && source[afterLabel - 1] == '#')
        {
            afterLabel--;
        }

        if (afterLabel > 0 && source[afterLabel - 1] is ' ' or '\t')
        {
            source = source[..afterLabel];
        }

        return source.Trim(" \t").ToString();
    }
}
