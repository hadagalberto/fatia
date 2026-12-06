using Fatia.Evaluation;

namespace Fatia.Tests;

public sealed class EvaluationTests
{
    [Fact]
    public void MacroAveragesAgreeWithHandCalculatedTrecMeasures()
    {
        using var qrelText = new StringReader("q 0 strongest 3\nq 0 good 2\nq 0 relevant 1\nq 0 unjudged -1\n"
            + "empty 0 matching 1\nzero 0 irrelevant 0\n");
        using var runText = new StringReader("q Q0 good 1 20 run\nq Q0 unknown 8 40 run\n"
            + "q Q0 relevant 2 0 run\nq Q0 unjudged 0 10 run\n"
            + "zero Q0 irrelevant 1 1 run\nextra Q0 strongest 1 1 run\n");
        var metrics = RetrievalMetrics.Evaluate(TrecReader.ReadQrels(qrelText), TrecReader.ReadRun(runText), 3);

        // https://github.com/usnistgov/trec_eval (m_P, m_recall, m_recip_rank, m_map, m_ndcg_cut, m_success).
        // q's ranked grades are [0,2,0,1]. The other two judged queries each score zero.
        // At 3, one of three relevant docs is found. RR is 1/2. AP is (1/2+2/4)/3,
        // with zero credit for the unreturned grade-3 doc. Success@3 is one.
        // The ideal grades are [3,2,1] with discounts [1,1/log2(3),1/2].
        // Burges et al. https://www.cse.iitb.ac.in/~soumen/readings/papers/BurgesSRLDHH2005RankNet.pdf
        // gives exponential gains [7,3,1]. The returned grade-2 doc contributes 3/log2(3).
        double discount = 1 / Math.Log2(3);
        Assert.Equal(3, metrics.QueryCount);
        Assert.Equal(1d / 9, metrics.Precision, 14);
        Assert.Equal(1d / 9, metrics.Recall, 14);
        Assert.Equal(1d / 6, metrics.Mrr, 14);
        Assert.Equal(1d / 9, metrics.Map, 14);
        Assert.Equal(2 * discount / (3 + (2 * discount) + 0.5) / 3, metrics.NdcgLinear, 14);
        Assert.Equal(3 * discount / (7 + (3 * discount) + 0.5) / 3, metrics.NdcgExponential, 14);
        Assert.Equal(1d / 3, metrics.HitRate, 14);
    }

    [Fact]
    public void ShortRunsArePaddedAndHugeGradesHaveFiniteNormalizedGain()
    {
        using var qrelText = new StringReader("q 0 a 2147483647\nq 0 b 2147483646\n");
        using var runText = new StringReader("q Q0 b 1 0 run\n");
        var qrels = TrecReader.ReadQrels(qrelText);
        var run = TrecReader.ReadRun(runText);
        var metrics = RetrievalMetrics.Evaluate(qrels, run, 5);
        Assert.Equal(0.2, metrics.Precision);
        Assert.Equal(0.5, metrics.Recall);
        Assert.Equal(1, metrics.Mrr);
        Assert.Equal(0.5, metrics.Map);
        // After dividing the gains by 2^2147483647, they are 1 and 1/2 to double precision.
        Assert.Equal(0.5 / (1 + (0.5 / Math.Log2(3))), metrics.NdcgExponential, 14);
        Assert.Equal(1, metrics.HitRate);
        Assert.Equal(0, RetrievalMetrics.Evaluate(new Dictionary<string, IReadOnlyDictionary<string, int>>(), run, 5).QueryCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => RetrievalMetrics.Evaluate(qrels, run, 0));
        Assert.Throws<ArgumentException>(() => RetrievalMetrics.Evaluate(qrels,
            new Dictionary<string, IReadOnlyList<string>> { ["q"] = ["b", "b"] }, 5));
    }

    [Fact]
    public void TrecRunRanksByScoreThenDescendingUtf8DocumentId()
    {
        // trec_eval ignores submitted rank and sorts ties by descending strcmp(docno).
        // https://github.com/usnistgov/trec_eval/blob/main/form_res_rels.c
        using var input = new StringReader("\n# synthetic run\nq\tQ0\ta 1 0.5 run\nother Q0 doc 1 1 run\n"
            + "q Q0 b 100 5e-1 run\nq Q0 \ue000 0 0.5 run\nq Q0 \U00010000 2 0.5 run\n"
            + "q Q0 best 999 1.25 run\n");
        var run = TrecReader.ReadRun(input);
        Assert.Equal(["best", "\U00010000", "\ue000", "b", "a"], run["q"]);
        Assert.Equal("doc", Assert.Single(run["other"]));
    }

    [Fact]
    public void CallerComparersCannotGiveMultipleMatchesForOneJudgment()
    {
        // TREC document IDs are case-sensitive (strcmp). Only doc at rank 2 can match.
        var qrels = new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.OrdinalIgnoreCase)
        {
            ["q"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["doc"] = 1 },
            ["r"] = new Dictionary<string, int> { ["doc"] = 1 },
        };
        var run = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["q"] = ["DOC", "doc"],
            ["R"] = ["doc"],
        };
        var metrics = RetrievalMetrics.Evaluate(qrels, run, 2);
        Assert.Equal(0.25, metrics.Precision);
        Assert.Equal(0.5, metrics.Recall);
        Assert.Equal(0.25, metrics.Map);
    }

    [Theory]
    [InlineData("q 0 doc NaN")]
    [InlineData("q 0 doc 2147483648")]
    [InlineData("q 0 doc")]
    [InlineData("q 0 doc 1\nq 0 doc 1")]
    [InlineData("q 0 doc 1\0")]
    [InlineData("q 0 d\0oc 1")]
    [InlineData("# comment\0")]
    public void InvalidQrelsFailWithLineContext(string content)
    {
        using var input = new StringReader("\n" + content);
        Assert.Contains("line", Assert.Throws<FormatException>(() => TrecReader.ReadQrels(input)).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("q Q0 doc 1 NaN run")]
    [InlineData("q Q0 doc 1 1e999 run")]
    [InlineData("q Q0 doc 1 0,25 run")]
    [InlineData("q Q0 doc 1 1")]
    [InlineData("q Q0 doc 1 1 run\nq Q0 doc 2 2 run")]
    [InlineData("q Q0 doc 1 1\0 run")]
    [InlineData("q Q0 doc 1 1 ru\0n")]
    [InlineData("# comment\0")]
    public void InvalidRunsFailWithLineContext(string content)
    {
        using var input = new StringReader(content);
        Assert.Contains("line", Assert.Throws<FormatException>(() => TrecReader.ReadRun(input)).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnpairedSurrogatesCannotRepresentUtf8Identifiers(bool judgments)
    {
        // RFC 3629 §3 excludes lone surrogates. Treating them as replacement characters
        // for sorting while retaining the original keys gives inconsistent document IDs.
        string id = "d" + (char)0xd800;
        using var input = new StringReader(judgments ? $"q 0 {id} 1" : $"q Q0 {id} 1 1 run");
        var error = Assert.Throws<FormatException>(() => judgments
            ? (object)TrecReader.ReadQrels(input) : TrecReader.ReadRun(input));
        Assert.Contains("line 1", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "q 0 doc 1")]
    [InlineData(false, "q Q0 doc 1 1 run")]
    public void ExtraColumnsDoNotAllocatePerField(bool judgments, string prefix)
    {
        // NIST's formats specify fixed-length rows and forbid NUL anywhere in the file.
        // https://github.com/usnistgov/trec_eval/blob/main/formats.c
        // The line is already buffered. Rejecting its first extra column needs no storage
        // proportional to the number of extra fields.
        using var input = new StringReader(prefix + string.Concat(Enumerable.Repeat(" x", 100_000)));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<FormatException>(() => judgments
            ? (object)TrecReader.ReadQrels(input) : TrecReader.ReadRun(input));
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Contains("line 1", error.Message, StringComparison.Ordinal);
        Assert.InRange(bytes, 0, 256 * 1024);
    }
}
