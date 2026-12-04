namespace Fatia.Lexical;

public sealed class LexicalHit
{
    internal LexicalHit(string id, double score)
    {
        Id = id;
        Score = score;
    }

    public string Id { get; }

    public double Score { get; }
}
