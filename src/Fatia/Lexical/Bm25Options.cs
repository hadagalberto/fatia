namespace Fatia.Lexical;

public sealed class Bm25Options
{
    internal static Bm25Options Default { get; } = new();

    public Bm25Options(Bm25Variant variant = Bm25Variant.Bm25, double k1 = 1.2, double b = 0.75, double? delta = null)
    {
        if (!Enum.IsDefined(variant))
        {
            throw new ArgumentOutOfRangeException(nameof(variant));
        }

        ValidateNonnegative(k1, nameof(k1));
        ValidateNonnegative(b, nameof(b));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(b, 1);
        double shift = delta ?? (variant == Bm25Variant.Bm25Plus ? 1 : variant == Bm25Variant.Bm25L ? 0.5 : 0);
        ValidateNonnegative(shift, nameof(delta));
        Variant = variant;
        K1 = k1;
        B = b;
        Delta = shift;
    }

    public Bm25Variant Variant { get; }

    public double K1 { get; }

    public double B { get; }

    public double Delta { get; }

    internal double InverseFrequency(int fieldCount, int documentFrequency)
    {
        // Lucene 4.8 BM25 and Lv & Zhai's BM25L use ln((N+1)/(df+0.5)).
        // Lv & Zhai's BM25+ uses ln((N+1)/df).
        double denominator = Variant == Bm25Variant.Bm25Plus ? documentFrequency : documentFrequency + 0.5;
        return Math.Log((fieldCount + 1.0) / denominator);
    }

    internal double TermWeight(int frequency, int length, double averageLength)
    {
        double norm = (1 - B) + B * (length / averageLength);
        double normalized = frequency / norm;
        if (Variant == Bm25Variant.Bm25L)
        {
            normalized += Delta;
        }

        // Algebraically (k1+1)*normalized / (k1+normalized), with smaller intermediates.
        double weight = normalized / (K1 / (K1 + 1) + normalized / (K1 + 1));
        return Variant == Bm25Variant.Bm25Plus ? weight + Delta : weight;
    }

    internal static void ValidateNonnegative(double value, string parameter)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new ArgumentOutOfRangeException(parameter, "The value must be finite and nonnegative.");
        }
    }
}
