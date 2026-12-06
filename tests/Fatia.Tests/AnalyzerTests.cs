using System.IO.Compression;
using Fatia.Lexical;
using FsCheck;
using FsCheck.Xunit;

namespace Fatia.Tests;

public sealed class AnalyzerTests
{
    private static readonly string Vocabulary = Path.Combine(AppContext.BaseDirectory, "Fixtures", "stemming");

    [Theory]
    // UAX #15 (compatibility normalization) and Unicode 17 CaseFolding.txt, statuses C and F.
    [InlineData("Ｆａｔｉａ ① ﬃ", "fatia 1 ffi")]
    [InlineData("Straße FUSS ΟΣ ος", "strasse fuss οσ οσ")]
    [InlineData("CAFÉ cafe\u0301 İ 𐐀", "cafe cafe i 𐐨")]
    [InlineData("×café—número_42😀d’água!", "cafe numero_42 d'agua")]
    [InlineData("'one' two-three 3.14", "one two three 3 14")]
    [InlineData("🍊 !!", "")]
    public void NormalizesAndTokenizes(string input, string expected)
    {
        // The tokenizer keeps letters, numbers, attached marks, connectors and internal apostrophes.
        var terms = new TextAnalyzer().Analyze(input).Select(token => token.Term);
        Assert.Equal(expected, string.Join(' ', terms));
    }

    [Fact]
    public void LoneSurrogatesAndNoncharactersSeparateWords()
    {
        string input = string.Concat("a", '\ud800', "b ", '\udc00', "c", '\ufffe', "d");
        Assert.Equal(["a", "b", "c", "d"], new TextAnalyzer().Analyze(input).Select(token => token.Term));
    }

    [Property(MaxTest = 100, Replay = "47501,11129")]
    public bool ArbitraryUtf16YieldsNonemptyTermsWithIncreasingPositions(DoNotSize<int> generatedSeed)
    {
        // DoNotSize spans the whole int range. A sized int stays within about [-100, 100].
        int seed = generatedSeed.Item;
        // Sample raw UTF-16 code units so malformed pairs are exercised alongside Unicode text.
        var random = new Random(seed);
        string text = new(Enumerable.Range(0, 128).Select(_ => (char)random.Next(0x10000)).ToArray());
        foreach (AnalysisLanguage language in Enum.GetValues<AnalysisLanguage>())
        {
            int previous = -1;
            foreach (var token in new TextAnalyzer(language).Analyze(text))
            {
                Assert.NotEmpty(token.Term);
                Assert.NotEmpty(token.Surface);
                Assert.True(token.Position > previous);
                previous = token.Position;
            }
        }

        return true;
    }

    [Fact]
    public void AccentFoldingCanBeDisabledAndStopsRetainPositions()
    {
        var analyzer = new TextAnalyzer(AnalysisLanguage.Portuguese, foldAccents: false, stem: false);
        var tokens = analyzer.Analyze("O CAFÉ e o cha\u0301!");
        Assert.Collection(tokens,
            token => { Assert.Equal("café", token.Term); Assert.Equal(1, token.Position); },
            token => { Assert.Equal("chá", token.Term); Assert.Equal(4, token.Position); });
        Assert.Equal("café", Assert.Single(new TextAnalyzer(AnalysisLanguage.Portuguese, foldAccents: false)
            .Analyze("café")).Term);
    }

    [Fact]
    public void StemmingUsesAccentedPortugueseSuffixesAndEnglishPossessives()
    {
        // Lucene's RSLP vocabulary gives "cancao": plural "ões" becomes "ão", then
        // "canção" is an explicit exception in the augmentative step.
        Assert.Equal("canção", Assert.Single(new TextAnalyzer(AnalysisLanguage.Portuguese, foldAccents: false)
            .Analyze("CANÇÕES")).Term);
        Assert.Equal("cancao", Assert.Single(new TextAnalyzer(AnalysisLanguage.Portuguese).Analyze("CANÇÕES")).Term);
        // Snowball removes the possessive, then the step 1b "ing" suffix in "running".
        Assert.Equal("run", Assert.Single(new TextAnalyzer(AnalysisLanguage.English).Analyze("the running’s")).Term);
        Assert.Equal("running", Assert.Single(new TextAnalyzer(AnalysisLanguage.English, stem: false)
            .Analyze("the running")).Term);
    }

    [Fact]
    public void PortugueseStopListCanBeDisabled()
    {
        Assert.Empty(new TextAnalyzer(AnalysisLanguage.Portuguese).Analyze("do e uma"));
        Assert.Equal("do", Assert.Single(new TextAnalyzer(AnalysisLanguage.Portuguese, removeStopWords: false)
            .Analyze("do")).Term);
    }

    [Fact]
    public void Porter2MatchesSnowballReferenceVocabulary()
    {
        // https://github.com/snowballstem/snowball-data/tree/019921c3a41c2b70063ee3feb215a00c8e594597/english
        string[] words = File.ReadAllLines(Path.Combine(Vocabulary, "english-voc.txt"));
        string[] stems = File.ReadAllLines(Path.Combine(Vocabulary, "english-output.txt"));
        Assert.Equal(words.Length, stems.Length);
        Assert.Equal(42_649, words.Length);
        for (int i = 0; i < words.Length; i++)
        {
            string actual = EnglishStemmer.Stem(words[i]);
            Assert.True(stems[i] == actual, $"Porter2: '{words[i]}' expected '{stems[i]}', got '{actual}'");
        }
    }

    [Fact]
    public void RslpMatchesApacheLuceneReferenceVocabulary()
    {
        // https://github.com/apache/lucene/blob/releases/lucene/9.12.3/lucene/analysis/common/src/test/org/apache/lucene/analysis/pt/TestPortugueseStemFilter.java
        using var zip = ZipFile.OpenRead(Path.Combine(Vocabulary, "ptrslptestdata.zip"));
        using var reader = new StreamReader(zip.GetEntry("ptrslp.txt")!.Open());
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            string[] pair = line.Split('\t');
            Assert.Equal(2, pair.Length);
            string actual = UnicodeAnalysis.FoldAccents(PortugueseStemmer.Stem(pair[0]));
            Assert.True(pair[1] == actual, $"RSLP: '{pair[0]}' expected '{pair[1]}', got '{actual}'");
            count++;
        }

        Assert.Equal(32_016, count);
    }
}
