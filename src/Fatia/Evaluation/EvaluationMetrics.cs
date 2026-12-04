namespace Fatia.Evaluation;

/// <summary>Macro-averaged information retrieval metrics at the requested cutoff, with untruncated MRR and MAP.</summary>
public sealed class EvaluationMetrics
{
    internal EvaluationMetrics(int queryCount, int cutoff, double precision, double recall, double mrr,
        double map, double ndcgLinear, double ndcgExponential, double hitRate)
    {
        QueryCount = queryCount;
        Cutoff = cutoff;
        Precision = precision;
        Recall = recall;
        Mrr = mrr;
        Map = map;
        NdcgLinear = ndcgLinear;
        NdcgExponential = ndcgExponential;
        HitRate = hitRate;
    }

    public int QueryCount { get; }
    public int Cutoff { get; }
    public double Precision { get; }
    public double Recall { get; }
    public double Mrr { get; }
    public double Map { get; }
    public double NdcgLinear { get; }
    public double NdcgExponential { get; }
    public double HitRate { get; }
}
