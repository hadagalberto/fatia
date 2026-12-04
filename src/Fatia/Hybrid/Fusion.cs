namespace Fatia.Hybrid;

public static class Fusion
{
    /// <summary>Fuses two best-first ranked lists with weighted reciprocal rank fusion.</summary>
    public static IReadOnlyList<HybridHit> ReciprocalRank(IReadOnlyList<ScoredDocument> lexical,
        IReadOnlyList<ScoredDocument> vectors, int rankConstant = 60, double lexicalWeight = 1, double vectorWeight = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rankConstant);
        ValidateWeight(lexicalWeight, nameof(lexicalWeight));
        ValidateWeight(vectorWeight, nameof(vectorWeight));
        if (lexicalWeight == 0 && vectorWeight == 0)
        {
            throw new ArgumentException("At least one source weight must be positive.");
        }

        return Combine(lexical, vectors, FusionMethod.ReciprocalRank, lexicalWeight, vectorWeight, rankConstant, false);
    }

    /// <summary>Fuses best-first candidates using a convex combination of per-source normalized scores.</summary>
    public static IReadOnlyList<HybridHit> ConvexCombination(IReadOnlyList<ScoredDocument> lexical,
        IReadOnlyList<ScoredDocument> vectors, FusionMethod normalization = FusionMethod.MinMax,
        double lexicalWeight = 0.5, bool vectorScoresAreDistances = false)
    {
        if (normalization is not (FusionMethod.MinMax or FusionMethod.ZScore))
        {
            throw new ArgumentOutOfRangeException(nameof(normalization));
        }

        ValidateFraction(lexicalWeight, nameof(lexicalWeight));
        return Combine(lexical, vectors, normalization, lexicalWeight, 1 - lexicalWeight, 0, vectorScoresAreDistances);
    }

    internal static void ValidateFraction(double fraction, string parameter)
    {
        if (!double.IsFinite(fraction) || fraction < 0 || fraction > 1)
        {
            throw new ArgumentOutOfRangeException(parameter, "A weight fraction must be in [0, 1].");
        }
    }

    private static void ValidateWeight(double weight, string parameter)
    {
        if (!double.IsFinite(weight) || weight < 0)
        {
            throw new ArgumentOutOfRangeException(parameter, "Weights must be finite and nonnegative.");
        }
    }

    private static HybridHit[] Combine(IReadOnlyList<ScoredDocument> lexical, IReadOnlyList<ScoredDocument> vectors,
        FusionMethod method, double lexicalWeight, double vectorWeight, int rankConstant, bool vectorScoresAreDistances)
    {
        var left = Index(lexical, method, lexicalWeight, rankConstant, reverseScore: false);
        var right = Index(vectors, method, vectorWeight, rankConstant, vectorScoresAreDistances);
        IEnumerable<string> ids = lexicalWeight == 0 ? right.Keys
            : vectorWeight == 0 ? left.Keys : left.Keys.Union(right.Keys, StringComparer.Ordinal);
        return ids.Select(id =>
        {
            left.TryGetValue(id, out var l);
            right.TryGetValue(id, out var r);
            double score = (l?.Contribution ?? 0) + (r?.Contribution ?? 0);
            if (!double.IsFinite(score))
            {
                throw new OverflowException("The fused score exceeds the range of a double.");
            }

            return new HybridHit(id, l?.Score, l?.Rank, r?.Score, r?.Rank, score);
        }).OrderByDescending(hit => hit.FusedScore).ThenBy(hit => hit.Id, StringComparer.Ordinal).ToArray();
    }

    private static Dictionary<string, Stage> Index(IReadOnlyList<ScoredDocument> documents, FusionMethod method,
        double weight, int rankConstant, bool reverseScore)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var scores = new double[documents.Count];
        for (int i = 0; i < documents.Count; i++)
        {
            var document = documents[i];
            if (string.IsNullOrEmpty(document.Id) || !double.IsFinite(document.Score))
            {
                throw new ArgumentException("Candidates require a nonempty ID and finite score.", nameof(documents));
            }

            scores[i] = reverseScore ? -document.Score : document.Score;
        }

        if (method != FusionMethod.ReciprocalRank)
        {
            Normalize(scores, method);
        }

        var result = new Dictionary<string, Stage>(documents.Count, StringComparer.Ordinal);
        for (int i = 0; i < documents.Count; i++)
        {
            var document = documents[i];
            double contribution = method == FusionMethod.ReciprocalRank
                ? weight / (rankConstant + (double)i + 1)
                : weight * scores[i];
            if (!result.TryAdd(document.Id, new Stage(document.Score, i + 1, contribution)))
            {
                throw new ArgumentException("A source returned the same candidate ID more than once.", nameof(documents));
            }
        }

        return result;
    }

    private static void Normalize(double[] scores, FusionMethod method)
    {
        if (scores.Length == 0)
        {
            return;
        }

        double minimum = scores.Min();
        double maximum = scores.Max();
        if (minimum == maximum)
        {
            Array.Clear(scores);
            return;
        }

        // A power-of-two scale keeps opposite-sign extremes and subnormals in range.
        // Centering before taking the mean also preserves differences in tightly spaced scores.
        int shift = -Math.ILogB(Math.Max(Math.Abs(minimum), Math.Abs(maximum)));
        double origin = Math.ScaleB(minimum, shift);
        for (int i = 0; i < scores.Length; i++)
        {
            scores[i] = Math.ScaleB(scores[i], shift) - origin;
        }

        double center = 0;
        double scale = Math.ScaleB(maximum, shift) - origin;
        if (method == FusionMethod.ZScore)
        {
            center = scores.Average();
            double squares = 0;
            foreach (double score in scores)
            {
                double delta = score - center;
                squares += delta * delta;
            }

            scale = Math.Sqrt(squares / scores.Length);
        }

        for (int i = 0; i < scores.Length; i++)
        {
            scores[i] = (scores[i] - center) / scale;
        }
    }

    private sealed record Stage(double Score, int Rank, double Contribution);
}
