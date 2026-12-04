namespace Fatia.Tests;

public sealed class SentenceTests(ITestOutputHelper output)
{
    private static readonly (SentenceLanguage Language, string[] Sentences)[] Gold =
    [
        // Human-annotated synthetic excerpts. Each element ends at an annotated boundary;
        // whitespace between sentences is attributed to the preceding sentence.
        (SentenceLanguage.English, ["Round 3.14 down. ", "Then add 1.25."]),
        (SentenceLanguage.English, ["Pack e.g. a spare cable. ", "Label the box."]),
        (SentenceLanguage.English, ["Example Inc. opened a lab. ", "The lab closed."]),
        (SentenceLanguage.English, ["It shipped from Example Inc. ", "We checked the crate."]),
        (SentenceLanguage.English, ["She said, “Go now!” ", "We left."]),
        (SentenceLanguage.English, ["He typed \"Really?\" ", "Then waited."]),
        (SentenceLanguage.English, ["Wait... a second. ", "Now go… ", "Done."]),
        (SentenceLanguage.English, ["One line\r\ncontinues here.\r\n\r\n", "Next block."]),
        (SentenceLanguage.English, ["1. Check power\n", "2. Test the light\n", "3. Record it"]),
        (SentenceLanguage.English, ["9) First\r", "10) Second\r", "- Third"]),
        (SentenceLanguage.English, ["Try the U.S. route. ", "This one is shorter."]),
        (SentenceLanguage.English, ["Do not split v1.2.3 inside a version. ", "That is all."]),
        (SentenceLanguage.English, ["Ready?! ", "Yes. ", "Really!"]),
        (SentenceLanguage.English, ["An unpunctuated single line"]),
        (SentenceLanguage.Portuguese, ["O Sr. Robô chegou. ", "A Dra. Unidade saiu."]),
        (SentenceLanguage.Portuguese, ["Leia o art. 5º do manual. ", "Veja o item nº 7."]),
        (SentenceLanguage.Portuguese, ["O valor é 3,14. ", "Compare com 2.75."]),
        (SentenceLanguage.Portuguese, ["“Tudo certo?” ", "“Sim!” ", "Assim acabou."]),
        (SentenceLanguage.Portuguese, ["Espere... mais um pouco. ", "Certo… ", "Vamos lá."]),
        (SentenceLanguage.Portuguese, ["1. Abra a caixa\n", "2. Pegue a peça\n", "3. Feche"]),
        (SentenceLanguage.Portuguese, ["- Primeiro item\n", "- Segundo item\n    ainda aqui\n", "- Último"]),
        (SentenceLanguage.Portuguese, ["Abriu sem aviso\n \n", "Nova seção sem pontuação"]),
        (SentenceLanguage.Portuguese, ["Leve lápis, papel etc. ", "Depois confira a lista."]),
        (SentenceLanguage.Portuguese, ["Use a pág. 4 do guia. ", "O botão mudou."]),
        (SentenceLanguage.Portuguese, ["Ele falou (de novo!). ", "A reunião acabou."]),
        (SentenceLanguage.Portuguese, ["   Um único trecho sem pontuação.  "]),
    ];

    [Theory]
    [InlineData(SentenceLanguage.English, 17)]
    [InlineData(SentenceLanguage.Portuguese, 15)]
    public void GoldBoundaryPrecisionAndRecall(SentenceLanguage language, int boundaryCount)
    {
        var splitter = new SentenceChunker(language);
        int matches = 0;
        int expected = 0;
        int predicted = 0;
        foreach (var row in Gold.Where(row => row.Language == language))
        {
            var sentences = row.Sentences;
            string text = string.Concat(sentences);
            int end = 0;
            var gold = sentences.SkipLast(1).Select(sentence => end += sentence.Length).ToHashSet();
            var actual = splitter.GetSentenceEndOffsets(text);
            Assert.Equal(text.Length, actual[^1]);
            Assert.True(actual.SequenceEqual(actual.Distinct().Order()), text);
            expected += gold.Count;
            predicted += actual.Count - 1;
            matches += actual.SkipLast(1).Count(gold.Contains);
        }

        Assert.Equal(boundaryCount, expected);
        double precision = predicted == 0 ? 0 : (double)matches / predicted;
        double recall = (double)matches / expected;
        output.WriteLine("{0}: {1}/{2} precision ({3:P1}), {1}/{4} recall ({5:P1})",
            language, matches, predicted, precision, expected, recall);
        Assert.Equal(1.0, precision);
        Assert.Equal(1.0, recall);
    }

    [Fact]
    public void FitsSentencesAndFallsBackForAnOversizedOne()
    {
        var splitter = new SentenceChunker(SentenceLanguage.English);
        Assert.Empty(splitter.GetSentenceEndOffsets(""));
        Assert.Throws<ArgumentNullException>(() => splitter.GetSentenceEndOffsets(null!));
        // The first sentence fits in three characters. The unbroken second one needs two cuts.
        Assert.Equal(["A. ", "BBBBBB", "BBB."], splitter.Split("A. BBBBBBBBB.", new(6)).Select(chunk => chunk.Text));
    }
}
