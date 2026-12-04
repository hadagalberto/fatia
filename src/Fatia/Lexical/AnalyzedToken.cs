namespace Fatia.Lexical;

public sealed class AnalyzedToken
{
    internal AnalyzedToken(string term, string surface, int position)
    {
        Term = term;
        Surface = surface;
        Position = position;
    }

    public string Term { get; }

    public string Surface { get; }

    public int Position { get; }
}
