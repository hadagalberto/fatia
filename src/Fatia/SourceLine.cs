namespace Fatia;

internal readonly record struct SourceLine(int Start, int ContentEnd, int End)
{
    internal static SourceLine Read(string text, int start)
    {
        int distance = text.AsSpan(start).IndexOfAny('\r', '\n');
        if (distance < 0)
        {
            return new(start, text.Length, text.Length);
        }

        int contentEnd = start + distance;
        int end = contentEnd + 1;
        if (text[contentEnd] == '\r' && end < text.Length && text[end] == '\n')
        {
            end++;
        }

        return new(start, contentEnd, end);
    }

    internal static int FindStart(string text, int offset) =>
        text.AsSpan(0, offset).LastIndexOfAny('\r', '\n') + 1;
}
