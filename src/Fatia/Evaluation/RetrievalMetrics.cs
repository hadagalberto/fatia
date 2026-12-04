namespace Fatia.Evaluation;

public static class RetrievalMetrics
{
    /// <summary>Evaluates best-first, unique document IDs against graded relevance judgments.</summary>
    public static EvaluationMetrics Evaluate(IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> qrels,
        IReadOnlyDictionary<string, IReadOnlyList<string>> run, int cutoff)
    {
        ArgumentNullException.ThrowIfNull(qrels);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cutoff);
        var ordinalRun = new Dictionary<string, IReadOnlyList<string>>(run, StringComparer.Ordinal);
        double precision = 0, recall = 0, reciprocalRank = 0, averagePrecision = 0, linear = 0, exponential = 0, hitRate = 0;
        foreach ((string query, var topic) in qrels.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var judgments = new Dictionary<string, int>(topic, StringComparer.Ordinal);
            int[] relevant = judgments.Values.Where(grade => grade > 0).OrderDescending().ToArray();
            int bestGrade = relevant.Length == 0 ? 0 : relevant[0];
            IReadOnlyList<string> ranked = ordinalRun.TryGetValue(query, out var topicRun) ? topicRun : [];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int hits = 0, cutoffHits = 0;
            double sumPrecision = 0, dcgLinear = 0, dcgExponential = 0;
            for (int i = 0; i < ranked.Count; i++)
            {
                if (string.IsNullOrEmpty(ranked[i]) || !seen.Add(ranked[i]))
                {
                    throw new ArgumentException("A run must contain unique nonempty document IDs per query.", nameof(run));
                }

                int grade = judgments.GetValueOrDefault(ranked[i]);
                if (grade <= 0)
                {
                    continue;
                }

                int rank = i + 1;
                if (hits++ == 0)
                {
                    reciprocalRank += 1d / rank;
                }

                sumPrecision += (double)hits / rank;
                if (rank <= cutoff)
                {
                    cutoffHits++;
                    double discount = Discount(i);
                    dcgLinear += grade * discount;
                    dcgExponential += ScaledGain(grade, bestGrade) * discount;
                }
            }

            if (relevant.Length == 0)
            {
                continue;
            }

            double idealLinear = 0, idealExponential = 0;
            for (int i = 0; i < Math.Min(cutoff, relevant.Length); i++)
            {
                double discount = Discount(i);
                idealLinear += relevant[i] * discount;
                idealExponential += ScaledGain(relevant[i], bestGrade) * discount;
            }

            precision += (double)cutoffHits / cutoff;
            recall += (double)cutoffHits / relevant.Length;
            averagePrecision += sumPrecision / relevant.Length;
            linear += dcgLinear / idealLinear;
            exponential += dcgExponential / idealExponential;
            hitRate += cutoffHits > 0 ? 1 : 0;
        }

        int count = qrels.Count;
        int divisor = Math.Max(1, count);
        return new EvaluationMetrics(count, cutoff, precision / divisor, recall / divisor, reciprocalRank / divisor,
            averagePrecision / divisor, linear / divisor, exponential / divisor, hitRate / divisor);
    }

    private static double Discount(int index) => 1 / Math.Log2(index + 2d);

    // Divide numerator and denominator gains by the same 2^max to avoid overflow.
    private static double ScaledGain(int grade, int max) => Math.ScaleB(1, grade - max) - Math.ScaleB(1, -max);
}
