namespace Fatia.Hybrid;

public sealed class HybridOptions
{
    public HybridOptions(FusionMethod method = FusionMethod.ReciprocalRank, int lexicalLimit = 50, int vectorLimit = 50,
        double lexicalWeight = 0.5, int rankConstant = 60, int rerankLimit = 50)
    {
        if (!Enum.IsDefined(method))
        {
            throw new ArgumentOutOfRangeException(nameof(method));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lexicalLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(vectorLimit);
        ArgumentOutOfRangeException.ThrowIfNegative(rankConstant);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rerankLimit);
        Fusion.ValidateFraction(lexicalWeight, nameof(lexicalWeight));
        Method = method;
        LexicalLimit = lexicalLimit;
        VectorLimit = vectorLimit;
        LexicalWeight = lexicalWeight;
        RankConstant = rankConstant;
        RerankLimit = rerankLimit;
    }

    public FusionMethod Method { get; }
    public int LexicalLimit { get; }
    public int VectorLimit { get; }
    public double LexicalWeight { get; }
    public int RankConstant { get; }
    public int RerankLimit { get; }
}
