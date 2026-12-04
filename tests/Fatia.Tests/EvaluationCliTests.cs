using System.Globalization;
using Fatia.Cli;

namespace Fatia.Tests;

public sealed class EvaluationCliTests
{
    private static string BaselinePath => Path.Combine(AppContext.BaseDirectory, "evaluation", "baseline.json");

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
    }
}
