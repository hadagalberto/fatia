using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Fatia.Evaluation;
using Fatia.Hybrid;
using Fatia.Lexical;
using Fatia.Vectors;

namespace Fatia.Cli;

internal static class EvaluationCommand
{
    private static readonly string DataDirectory = Path.Combine(AppContext.BaseDirectory, "evaluation");

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (args is ["--help"] or ["-h"])
        {
            output.WriteLine("Usage: fatia eval [--dataset FILE] [--qrels FILE] [--fusion rrf|min-max|z-score]");
            output.WriteLine("                  [--lexical-weight 0..1] [--depth N] [--k N] [--baseline FILE]");
            return 0;
        }

        try
        {
            var (datasetPath, qrelsPath, baselinePath, options, cutoff) = ParseOptions(args);
            using var datasetStream = File.OpenRead(datasetPath);
            var dataset = JsonSerializer.Deserialize(datasetStream, EvaluationJsonContext.Default.EvalDataset)
                ?? throw new FormatException("The evaluation dataset is empty.");
            using var qrelsReader = File.OpenText(qrelsPath);
            var qrels = TrecReader.ReadQrels(qrelsReader);
            var results = await EvaluateAsync(dataset, qrels, options, cutoff, cancellationToken).ConfigureAwait(false);
            var scores = MetricTable(results);

            output.WriteLine(FormattableString.Invariant($"Queries: {results.QueryCount}"));
            output.WriteLine("Metric               Value");
            foreach ((string name, double value) in scores)
            {
                output.WriteLine(FormattableString.Invariant($"{name,-16}  {value:F6}"));
            }

            return baselinePath is null ? 0 : CheckBaseline(baselinePath, cutoff, scores, output, error);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or JsonException
            or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Evaluation failed. {exception.Message}");
            return 2;
        }
    }

    private static (string Dataset, string Qrels, string? Baseline, HybridOptions Options, int Cutoff) ParseOptions(string[] args)
    {
        string dataset = Path.Combine(DataDirectory, "synthetic.json");
        string qrels = Path.Combine(DataDirectory, "synthetic.qrels");
        string? baseline = null;
        FusionMethod method = FusionMethod.ReciprocalRank;
        double weight = 0.5;
        int depth = 3, cutoff = 3;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            string option = args[i];
            if (i + 1 == args.Length || !seen.Add(option))
            {
                throw new ArgumentException($"Option '{option}' needs one value and may only occur once.");
            }

            string value = args[i + 1];
            switch (option)
            {
                case "--dataset":
                    dataset = value;
                    break;
                case "--qrels":
                    qrels = value;
                    break;
                case "--baseline":
                    baseline = value;
                    break;
                case "--fusion":
                    method = value switch
                    {
                        "rrf" => FusionMethod.ReciprocalRank,
                        "min-max" => FusionMethod.MinMax,
                        "z-score" => FusionMethod.ZScore,
                        _ => throw new ArgumentException("Fusion must be rrf, min-max or z-score."),
                    };
                    break;
                case "--lexical-weight":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out weight)
                        || !double.IsFinite(weight) || weight < 0 || weight > 1)
                    {
                        throw new ArgumentException("The lexical weight must be in [0, 1].");
                    }

                    break;
                case "--depth":
                    depth = ParsePositive(value, option);
                    break;
                case "--k":
                    cutoff = ParsePositive(value, option);
                    break;
                default:
                    throw new ArgumentException($"Unknown evaluation option '{option}'.");
            }
        }

        return (dataset, qrels, baseline, new HybridOptions(method, depth, depth, weight), cutoff);
    }

    private static int ParsePositive(string value, string option) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) && parsed > 0
            ? parsed
            : throw new ArgumentException($"Option '{option}' requires a positive integer.");

    private static async Task<EvaluationMetrics> EvaluateAsync(EvalDataset dataset,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> qrels, HybridOptions options, int cutoff,
        CancellationToken cancellationToken)
    {
        if (dataset.Documents is not { Length: > 0 } || dataset.Queries is not { Length: > 0 } || dataset.Dimensions <= 0)
        {
            throw new FormatException("The dataset must contain documents, queries, and a positive vector dimension.");
        }

        var lexical = new LexicalIndex();
        var vectors = new ExactVectorIndex(dataset.Dimensions, VectorMetric.Dot);
        var documentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in dataset.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateItem(document);
            documentIds.Add(document.Id);
            lexical.Add(document.Id, new Dictionary<string, string> { ["body"] = document.Text });
            vectors.Add(document.Id, document.Vector);
        }

        var retriever = new HybridRetriever(lexical, vectors);
        var run = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var query in dataset.Queries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateItem(query);
            if (!qrels.TryGetValue(query.Id, out var judgments) || judgments.Keys.Any(id => !documentIds.Contains(id)))
            {
                throw new FormatException($"Query '{query.Id}' must have judgments for documents in the dataset.");
            }

            var ranked = await retriever.SearchAsync(query.Text, query.Vector, int.MaxValue, options, cancellationToken)
                .ConfigureAwait(false);
            run.Add(query.Id, ranked.Select(hit => hit.Id).ToArray());
        }

        if (run.Count != qrels.Count)
        {
            throw new FormatException("Qrels contain a topic missing from the dataset.");
        }

        return RetrievalMetrics.Evaluate(qrels, run, cutoff);
    }

    private static void ValidateItem([System.Diagnostics.CodeAnalysis.NotNull] EvalItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Text) || item.Vector is null)
        {
            throw new FormatException("Every dataset item must have an ID, text and a vector.");
        }
    }

    private static KeyValuePair<string, double>[] MetricTable(EvaluationMetrics metrics)
    {
        string k = metrics.Cutoff.ToString(CultureInfo.InvariantCulture);
        return
        [
            new($"P@{k}", metrics.Precision), new($"R@{k}", metrics.Recall),
            new("MRR", metrics.Mrr), new("MAP", metrics.Map),
            new($"nDCG@{k} (linear)", metrics.NdcgLinear), new($"nDCG@{k} (exp)", metrics.NdcgExponential),
            new($"Hit rate@{k}", metrics.HitRate),
        ];
    }

    private static int CheckBaseline(string path, int cutoff, KeyValuePair<string, double>[] scores,
        TextWriter output, TextWriter error)
    {
        using var stream = File.OpenRead(path);
        var baseline = JsonSerializer.Deserialize(stream, EvaluationJsonContext.Default.EvalBaseline);
        if (baseline?.Floors is not { Count: > 0 } floors || baseline.Cutoff != cutoff || floors.Count != scores.Length
            || scores.Any(pair => !floors.TryGetValue(pair.Key, out double floor) || !double.IsFinite(floor) || floor < 0 || floor > 1))
        {
            throw new FormatException("The baseline needs the evaluation cutoff and a floor in [0, 1] for each metric.");
        }

        bool failed = false;
        foreach ((string name, double value) in scores)
        {
            double floor = floors[name];
            if (value + 1e-12 < floor)
            {
                error.WriteLine(FormattableString.Invariant($"Baseline failed for {name}. Measured {value:G17}, required {floor:G17}."));
                failed = true;
            }
        }

        if (!failed)
        {
            output.WriteLine("Baseline passed.");
        }

        return failed ? 1 : 0;
    }
}

internal sealed record EvalItem(string Id, string Text, float[] Vector);
internal sealed record EvalDataset(int Dimensions, EvalItem[] Documents, EvalItem[] Queries);
internal sealed record EvalBaseline(int Cutoff, Dictionary<string, double> Floors);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(EvalDataset))]
[JsonSerializable(typeof(EvalBaseline))]
internal sealed partial class EvaluationJsonContext : JsonSerializerContext;
