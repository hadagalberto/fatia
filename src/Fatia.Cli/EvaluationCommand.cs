using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Fatia.Evaluation;
using Fatia.Hybrid;
using Fatia.Lexical;
using Fatia.Vectors;

namespace Fatia.Cli;

internal static class EvaluationCommand
{
    private const int DiagnosticLimit = 1_024;
    private static readonly string DataDirectory = Path.Combine(AppContext.BaseDirectory, "evaluation");

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (args is ["--help"] or ["-h"])
        {
            output.WriteLine("Usage: fatia eval [--dataset FILE] [--qrels FILE] [--fusion rrf|min-max|z-score]");
            output.WriteLine("                  [--lexical-weight 0..1] [--depth N] [--k N] [--baseline FILE]");
            return 0;
        }

        (string Option, string Path)? input = null;
        try
        {
            var (datasetPath, qrelsPath, baselinePath, options, cutoff) = ParseOptions(args);
            input = ("--dataset", datasetPath);
            var dataset = ReadJson(datasetPath, EvaluationJsonContext.Default.EvalDataset)
                ?? throw new FormatException("The evaluation dataset is empty.");
            input = ("--qrels", qrelsPath);
            var qrels = ReadJudgments(qrelsPath);
            input = null;
            var results = await EvaluateAsync(dataset, qrels, options, cutoff, cancellationToken).ConfigureAwait(false);
            var scores = MetricTable(results);
            Dictionary<string, double>? floors = null;
            if (baselinePath is not null)
            {
                input = ("--baseline", baselinePath);
                floors = ReadBaseline(baselinePath, cutoff, scores);
                input = null;
            }

            output.WriteLine(FormattableString.Invariant($"Queries: {results.QueryCount}"));
            output.WriteLine("Metric               Value");
            foreach ((string name, double value) in scores)
            {
                output.WriteLine(FormattableString.Invariant($"{name,-16}  {value:F6}"));
            }

            return floors is null ? 0 : CheckBaseline(floors, scores, output, error);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or JsonException
            or IOException or UnauthorizedAccessException)
        {
            WriteDiagnostic(error, input is { } file ? $"{file.Option} '{file.Path}': {exception.Message}" : exception.Message);
            return 2;
        }
    }

    private static T? ReadJson<T>(string path, JsonTypeInfo<T> type)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, type);
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> ReadJudgments(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = OpenJudgments(stream);
        try
        {
            return TrecReader.ReadQrels(reader);
        }
        catch (DecoderFallbackException exception)
        {
            throw new FormatException("Qrels contain invalid Unicode.", exception);
        }
    }

    internal static StreamReader OpenJudgments(Stream stream)
    {
        byte[] prefix = new byte[4];
        int read = stream.ReadAtLeast(prefix, prefix.Length, false);
        Encoding encoding = prefix.AsSpan(0, read) switch
        {
            [0xff, 0xfe, 0, 0] => new UTF32Encoding(false, true, true),
            [0, 0, 0xfe, 0xff] => new UTF32Encoding(true, true, true),
            [0xff, 0xfe, ..] => new UnicodeEncoding(false, true, true),
            [0xfe, 0xff, ..] => new UnicodeEncoding(true, true, true),
            _ => new UTF8Encoding(true, true),
        };
        // StreamReader still consumes the selected encoding's preamble. Automatic BOM
        // detection would substitute encodings that silently replace invalid characters.
        return new StreamReader(new PrefixedStream(stream, prefix.AsMemory(0, read)), encoding,
            detectEncodingFromByteOrderMarks: false);
    }

    private sealed class PrefixedStream(Stream source, ReadOnlyMemory<byte> prefix) : Stream
    {
        private ReadOnlyMemory<byte> remaining = prefix;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (remaining.IsEmpty)
            {
                return source.Read(buffer);
            }

            int count = Math.Min(remaining.Length, buffer.Length);
            remaining.Span[..count].CopyTo(buffer);
            remaining = remaining[count..];
            return count;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static void WriteDiagnostic(TextWriter error, string message)
    {
        var line = new StringBuilder("Evaluation failed. ");
        Span<char> buffer = stackalloc char[2];
        foreach (Rune rune in message.EnumerateRunes())
        {
            bool escape = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            int size = escape ? (rune.IsBmp ? 6 : 10) : rune.Utf16SequenceLength;
            if (line.Length + size >= DiagnosticLimit)
            {
                line.Append('…');
                break;
            }

            if (escape)
            {
                line.Append(rune.IsBmp ? "\\u" : "\\U")
                    .Append(rune.Value.ToString(rune.IsBmp ? "X4" : "X8", CultureInfo.InvariantCulture));
            }
            else
            {
                line.Append(buffer[..rune.EncodeToUtf16(buffer)]);
            }
        }

        error.WriteLine(line.ToString());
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
            if (!seen.Add(option))
            {
                throw new ArgumentException($"Option '{option}' may only occur once.");
            }

            if (i + 1 == args.Length)
            {
                throw new ArgumentException($"Option '{option}' requires a value. Use 'fatia eval --help' for usage.");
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
                    throw new ArgumentException($"Unknown evaluation option '{option}'. Use 'fatia eval --help' for usage.");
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
        for (int i = 0; i < dataset.Documents.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var document = dataset.Documents[i];
            ValidateItem(document, "document", i + 1, dataset.Dimensions);
            if (!documentIds.Add(document.Id))
            {
                throw new FormatException(FormattableString.Invariant($"Dataset document #{i + 1} repeats ID '{document.Id}'."));
            }

            lexical.Add(document.Id, new Dictionary<string, string> { ["body"] = document.Text });
            vectors.Add(document.Id, document.Vector);
        }

        var retriever = new HybridRetriever(lexical, vectors);
        var run = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        for (int i = 0; i < dataset.Queries.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = dataset.Queries[i];
            ValidateItem(query, "query", i + 1, dataset.Dimensions);
            if (run.ContainsKey(query.Id))
            {
                throw new FormatException(FormattableString.Invariant($"Dataset query #{i + 1} repeats ID '{query.Id}'."));
            }

            if (!qrels.TryGetValue(query.Id, out var judgments))
            {
                throw new FormatException($"Dataset query '{query.Id}' has no qrels.");
            }

            if (judgments.Keys.FirstOrDefault(id => !documentIds.Contains(id)) is { } unknownDocument)
            {
                throw new FormatException($"Qrels for query '{query.Id}' refer to unknown document '{unknownDocument}'.");
            }

            var ranked = await retriever.SearchAsync(query.Text, query.Vector, int.MaxValue, options, cancellationToken)
                .ConfigureAwait(false);
            run.Add(query.Id, ranked.Select(hit => hit.Id).ToArray());
        }

        if (run.Count != qrels.Count)
        {
            string unknownQuery = qrels.Keys.First(id => !run.ContainsKey(id));
            throw new FormatException($"Qrels contain query '{unknownQuery}', which is missing from the dataset.");
        }

        return RetrievalMetrics.Evaluate(qrels, run, cutoff);
    }

    private static void ValidateItem([System.Diagnostics.CodeAnalysis.NotNull] EvalItem? item, string kind, int number, int dimensions)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Id))
        {
            throw new FormatException(FormattableString.Invariant($"Dataset {kind} #{number} must have a nonblank ID."));
        }

        if (string.IsNullOrWhiteSpace(item.Text))
        {
            throw new FormatException(FormattableString.Invariant($"Dataset {kind} #{number} '{item.Id}' must have nonblank text."));
        }

        if (item.Vector?.Length != dimensions)
        {
            throw new FormatException(FormattableString.Invariant($"Dataset {kind} #{number} '{item.Id}' must have a {dimensions}-dimensional vector."));
        }

        if (Array.Exists(item.Vector, static coordinate => !float.IsFinite(coordinate)))
        {
            throw new FormatException(FormattableString.Invariant($"Dataset {kind} #{number} '{item.Id}' must have finite vector coordinates."));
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

    private static Dictionary<string, double> ReadBaseline(string path, int cutoff, KeyValuePair<string, double>[] scores)
    {
        var baseline = ReadJson(path, EvaluationJsonContext.Default.EvalBaseline);
        if (baseline?.Floors is not { Count: > 0 } floors || baseline.Cutoff != cutoff || floors.Count != scores.Length
            || scores.Any(pair => !floors.TryGetValue(pair.Key, out double floor) || !double.IsFinite(floor) || floor < 0 || floor > 1))
        {
            throw new FormatException("The baseline needs the evaluation cutoff and a floor in [0, 1] for each metric.");
        }

        return floors;
    }

    private static int CheckBaseline(Dictionary<string, double> floors, KeyValuePair<string, double>[] scores,
        TextWriter output, TextWriter error)
    {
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

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(EvalDataset))]
[JsonSerializable(typeof(EvalBaseline))]
internal sealed partial class EvaluationJsonContext : JsonSerializerContext;
