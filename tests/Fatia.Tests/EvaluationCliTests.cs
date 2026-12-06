using System.Globalization;
using System.Text;
using Fatia.Cli;
using Fatia.Evaluation;

namespace Fatia.Tests;

public sealed class EvaluationCliTests
{
    private static string BaselinePath => Path.Combine(AppContext.BaseDirectory, "evaluation", "baseline.json");

    [Theory]
    [InlineData("--help", 0, "Usage: fatia ")]
    [InlineData("eval --help", 0, "Usage: fatia eval ")]
    [InlineData("unknown", 2, "Unknown arguments.")]
    [InlineData("eval --depth", 2, "requires a value. Use 'fatia eval --help'")]
    [InlineData("eval --depth 3 --depth 4", 2, "may only occur once")]
    public async Task CommandDispatchReportsUsageOrArgumentErrors(string command, int code, string message)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(code, await CliProgram.RunAsync(command.Split(' '), output, error,
            TestContext.Current.CancellationToken));
        Assert.Contains(message, (code == 0 ? output : error).ToString(), StringComparison.Ordinal);
        Assert.Empty((code == 0 ? error : output).ToString());
    }

    [Fact]
    public async Task VersionPrintsAnAssemblyVersion()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await CliProgram.RunAsync(["--version"], output, error, TestContext.Current.CancellationToken));
        Assert.Matches(@"^\d+\.\d+\.\d+\.\d+$", output.ToString().TrimEnd());
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("q 0 d 1\n", 0, "MRR               1.000000")]
    [InlineData("q 0 unknown 1\n", 2, "Qrels for query 'q' refer to unknown document 'unknown'.")]
    [InlineData("q 0 d 1\nother 0 d 1\n", 2, "Qrels contain query 'other', which is missing from the dataset.")]
    [InlineData("other 0 d 1\n", 2, "Dataset query 'q' has no qrels.")]
    public async Task DatasetAndJudgmentsAreCheckedTogether(string judgments, int code, string message)
    {
        const string dataset = """
            {"dimensions":1,"documents":[{"id":"d","text":"quartz","vector":[1]}],
            "queries":[{"id":"q","text":"quartz","vector":[1]}]}
            """;
        // The synthetic corpus has just one candidate. With one valid judgment it must rank first.
        await CheckEvaluationFiles(dataset, judgments, code, message);
    }

    [Theory]
    [InlineData("{}", "positive vector dimension")]
    [InlineData("null", "dataset is empty")]
    [InlineData("{\"dimensions\":1,\"documents\":[null],\"queries\":[null]}", "Dataset document #1 must have a nonblank ID.")]
    [InlineData("{\"dimensions\":1,\"documents\":[{\"id\":\"\\ud800\"}]}", "Evaluation failed.")]
    public Task InvalidDatasetIsReported(string dataset, string message) =>
        CheckEvaluationFiles(dataset, "q 0 d 1\n", 2, message);

    [Theory]
    [InlineData("documents", "document", "\"id\":\"d\",\"text\":\"quartz\",\"vector\":[1,0]", "'d' must have a 1-dimensional vector.")]
    [InlineData("queries", "query", "\"id\":\"q\",\"text\":\"quartz\",\"vector\":[1e100]", "'q' must have finite vector coordinates.")]
    [InlineData("queries", "query", "\"id\":\"q\",\"text\":\" \"", "'q' must have nonblank text.")]
    public async Task DatasetDiagnosticIdentifiesTheInvalidRow(string collection, string kind, string item, string message)
    {
        // The corpus declares dimension 1. A 2-coordinate vector and a number above
        // float32 range violate that contract, as does whitespace-only query text.
        string documents = collection == "documents" ? item : "\"id\":\"d\",\"text\":\"quartz\",\"vector\":[1]";
        string queries = collection == "queries" ? item : "\"id\":\"q\",\"text\":\"quartz\",\"vector\":[1]";
        await CheckEvaluationFiles($$"""
            {"dimensions":1,"documents":[{ {{documents}} }],"queries":[{ {{queries}} }]}
            """, "q 0 d 1\n", 2, $"Dataset {kind} #1 {message}");
    }

    [Theory]
    [InlineData("documents", "document", "d")]
    [InlineData("queries", "query", "q")]
    public async Task DatasetDiagnosticsIdentifyDuplicateIds(string collection, string kind, string id)
    {
        // IDs are unique within each collection. Repeating a well-formed item
        // is invalid even when its text and vector agree with the first entry.
        const string document = """{"id":"d","text":"quartz","vector":[1]}""";
        const string query = """{"id":"q","text":"quartz","vector":[1]}""";
        string documents = collection == "documents" ? $"{document},{document}" : document;
        string queries = collection == "queries" ? $"{query},{query}" : query;
        await CheckEvaluationFiles($$"""
            {"dimensions":1,"documents":[{{documents}}],"queries":[{{queries}}]}
            """, "q 0 d 1\n", 2, $"Dataset {kind} #2 repeats ID '{id}'.");
    }

    [Fact]
    public Task DatasetDiagnosticEscapesTerminalControlsInAnItemId()
    {
        // A valid JSON string can still contain characters that rewrite a terminal
        // line or change its visual order. The offending ID must be escaped in stderr.
        const string dataset = """
            {"dimensions":1,"documents":[{"id":"d\n\u001b\u202e","text":"quartz","vector":[]}],"queries":[{}]}
            """;
        return CheckEvaluationFiles(dataset, "q 0 d 1\n", 2,
            "Dataset document #1 'd\\u000A\\u001B\\u202E' must have a 1-dimensional vector.");
    }

    [Theory]
    [InlineData("dataset", "{")]
    [InlineData("qrels", "# synthetic\nq 0 d bad\n", "Invalid TREC line 2.")]
    [InlineData("baseline", "{\"cutoff\":3,\"floors\":{\"P@3\":1}}", "a floor in [0, 1] for each metric")]
    [InlineData("dataset", null)]
    [InlineData("qrels", null)]
    [InlineData("baseline", null)]
    public async Task InputErrorsNameTheFileAndKeepStandardOutputEmpty(string input, string? contents, string? detail = null)
    {
        // A malformed or missing input cannot produce a usable evaluation report.
        // RFC 8259 §4 requires balanced object braces. The TREC grade is an integer,
        // and the baseline contract requires all seven metric floors.
        string file = Path.Combine(AppContext.BaseDirectory, $"synthetic-{input}-{Guid.NewGuid():N}.txt");
        try
        {
            if (contents is not null)
            {
                File.WriteAllText(file, contents);
            }

            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(2, await CliProgram.RunAsync(["eval", $"--{input}", file], output, error,
                TestContext.Current.CancellationToken));
            Assert.Empty(output.ToString());
            string line = Assert.Single(error.ToString().Split(error.NewLine, StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains($"--{input}", line, StringComparison.Ordinal);
            Assert.Contains(Path.GetFileName(file), line, StringComparison.Ordinal);
            if (detail is not null)
            {
                Assert.Contains(detail, line, StringComparison.Ordinal);
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public Task DuplicateDatasetPropertiesCannotOverrideAnEarlierValue()
    {
        // RFC 8259 §4 calls for unique object names across implementations.
        const string dataset = """
            {"dimensions":2,"\u0064imensions":1,"documents":[{"id":"d","text":"quartz","vector":[1]}],
            "queries":[{"id":"q","text":"quartz","vector":[1]}]}
            """;
        return CheckEvaluationFiles(dataset, "q 0 d 1\n", 2, "Evaluation failed.");
    }

    [Fact]
    public async Task DuplicateBaselineFloorCannotTurnAFailureIntoAPass()
    {
        // The bundled corpus has two positives at cutoff 3. A precision floor of 1 must
        // fail, and a second spelling of the same member cannot replace it (RFC 8259 §4).
        const string baseline = """
            {"cutoff":3,"floors":{"P@3":1,"\u0050@3":0,"R@3":0,"MRR":0,"MAP":0,
            "nDCG@3 (linear)":0,"nDCG@3 (exp)":0,"Hit rate@3":0}}
            """;
        string path = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, baseline);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(2, await CliProgram.RunAsync(["eval", "--baseline", path], output, error,
                TestContext.Current.CancellationToken));
            Assert.Empty(output.ToString());
            Assert.Contains("Evaluation failed.", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("\u001b\r\n\u009b\u2028\u202e")]
    [InlineData("\u0000\u0007\u007f\u2029")]
    public async Task DiagnosticsEscapeInputThatCanChangeTerminalOrLogRendering(string controls)
    {
        // The argument must stay visible in one diagnostic line without emitting its controls.
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(2, await CliProgram.RunAsync(["eval", "--invalid" + controls + "suffix", "0"], output, error,
            TestContext.Current.CancellationToken));
        string escaped = string.Concat(controls.Select(c => FormattableString.Invariant($"\\u{(int)c:X4}")));
        Assert.Equal($"Evaluation failed. Unknown evaluation option '--invalid{escaped}suffix'. Use 'fatia eval --help' for usage.{error.NewLine}", error.ToString());
        Assert.Empty(output.ToString());
    }

    [Fact]
    public async Task DiagnosticsBoundOutputEvenWhenEscapingExpandsTheInput()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        string option = "--invalid" + new string('\u001b', 8_192);
        Assert.Equal(2, await CliProgram.RunAsync(["eval", option, "0"], output, error,
            TestContext.Current.CancellationToken));
        // Keep a short diagnostic even when each input character expands to a six-character escape.
        Assert.InRange(error.ToString().Length, 1, 1_024 + error.NewLine.Length);
        Assert.DoesNotContain('\u001b', error.ToString());
        Assert.EndsWith("…" + error.NewLine, error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(65001, false)]
    [InlineData(65001, true)]
    [InlineData(1200, true)]
    [InlineData(1201, true)]
    [InlineData(12000, true)]
    [InlineData(12001, true)]
    public async Task MalformedQrelsCannotAliasAValidReplacementCharacterId(int codePage, bool includeBom)
    {
        const string dataset = """
            {"dimensions":1,"documents":[{"id":"\ufffd","text":"quartz","vector":[1]}],
            "queries":[{"id":"q","text":"quartz","vector":[1]}]}
            """;
        var encoding = Encoding.GetEncoding(codePage);
        byte[] bom = includeBom ? encoding.GetPreamble() : [];
        // Each malformed sequence is distinct from the valid encoding of U+FFFD. Replacing
        // the sequence at decode time would silently award relevance to a different ID.
        byte[] malformed = codePage switch
        {
            65001 => [0xff],
            1200 => [0x00, 0xd8],
            1201 => [0xd8, 0x00],
            12000 => [0x00, 0xd8, 0x00, 0x00],
            _ => [0x00, 0x00, 0xd8, 0x00],
        };
        await CheckEvaluationFiles(dataset, "q 0 \ufffd 1\n", 0, "MRR               1.000000",
            [.. bom, .. encoding.GetBytes("q 0 \ufffd 1\n")]);
        await CheckEvaluationFiles(dataset, "", 2, "invalid Unicode",
            [.. bom, .. encoding.GetBytes("q 0 "), .. malformed, .. encoding.GetBytes(" 1\n")]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JudgmentsCanBeReadFromAStreamThatCannotSeek(bool includeBom)
    {
        // A file path can refer to a pipe. The prefix probe must preserve the bytes
        // it reads, including a UTF-8 scalar split at the end of the probe.
        byte[] prefix = includeBom ? Encoding.UTF8.GetPreamble() : [];
        string topic = includeBom ? "é" : "qryé";
        using var stream = new NonSeekableJudgments([.. prefix, .. Encoding.UTF8.GetBytes($"{topic} 0 doc 2\n")]);
        using var reader = EvaluationCommand.OpenJudgments(stream);
        Assert.Equal(2, TrecReader.ReadQrels(reader)[topic]["doc"]);
    }

    [Fact]
    public async Task DefaultConfigPrintsTheHandCalculatedMetricsAndPassesTheBaseline()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await CliProgram.RunAsync(["eval", "--baseline", BaselinePath], output, error,
            TestContext.Current.CancellationToken));

        // Each query has the same rank pattern. Primary and secondary have RRF ranks (2,2)
        // and (3,3), ahead of the two one-source distractors at (1,missing) and (missing,1).
        // Both positives appear in ideal order at the top. P@3 is 2/3 and every other metric is 1.
        Assert.Equal("""
            Queries: 8
            Metric               Value
            P@3               0.666667
            R@3               1.000000
            MRR               1.000000
            MAP               1.000000
            nDCG@3 (linear)   1.000000
            nDCG@3 (exp)      1.000000
            Hit rate@3        1.000000
            Baseline passed.

            """.ReplaceLineEndings("\n"), output.ToString().ReplaceLineEndings("\n"));
        Assert.Empty(error.ToString());
    }

    [Fact]
    public async Task BaselineGateDetectsTheLexicalOnlyRegression()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(1, await CliProgram.RunAsync(
            ["eval", "--lexical-weight", "1", "--baseline", BaselinePath], output, error,
            TestContext.Current.CancellationToken));
        // The lexical-only distractor takes rank 1. The primary and secondary move to
        // ranks 2 and 3, so MRR is 1/2 and MAP is (1/2+2/3)/2 = 7/12.
        Assert.Contains("0.500000", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("0.583333", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("MRR", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("MAP", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("min-max")]
    [InlineData("z-score")]
    public async Task AlternativeFusionsRunOnTheDataset(string method)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await CliProgram.RunAsync(["eval", "--fusion", method, "--k", "2", "--depth", "3"],
            output, error, TestContext.Current.CancellationToken));
        Assert.Contains("nDCG@2 (exp)", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("--fusion", "unknown")]
    [InlineData("--lexical-weight", "NaN")]
    [InlineData("--depth", "0")]
    [InlineData("--k", "5")]
    [InlineData("--unknown", "option")]
    [InlineData("--dataset", "no-such-synthetic-file.json")]
    public async Task InvalidArgumentsBaselineOrInputReturnAnError(string option, string value)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(2, await CliProgram.RunAsync(["eval", option, value, "--baseline", BaselinePath],
            output, error, TestContext.Current.CancellationToken));
        Assert.NotEmpty(error.ToString());
        Assert.Empty(output.ToString());
    }

    private static async Task CheckEvaluationFiles(string dataset, string judgments, int code, string message,
        byte[]? judgmentBytes = null)
    {
        string directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"))).FullName;
        string datasetPath = Path.Combine(directory, "synthetic.json");
        string qrelsPath = Path.Combine(directory, "synthetic.qrels");
        try
        {
            File.WriteAllText(datasetPath, dataset);
            File.WriteAllBytes(qrelsPath, judgmentBytes ?? Encoding.UTF8.GetBytes(judgments));
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(code, await CliProgram.RunAsync(["eval", "--dataset", datasetPath, "--qrels", qrelsPath],
                output, error, TestContext.Current.CancellationToken));
            if (code == 0)
            {
                Assert.Contains(message, output.ToString(), StringComparison.Ordinal);
                Assert.Empty(error.ToString());
            }
            else
            {
                Assert.Empty(output.ToString());
                Assert.Contains(message, Assert.Single(error.ToString().Split(error.NewLine,
                    StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
            }
        }
        finally
        {
            File.Delete(datasetPath);
            File.Delete(qrelsPath);
            Directory.Delete(directory, recursive: false);
        }
    }

    private sealed class NonSeekableJudgments(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
