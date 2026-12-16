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

    // Regression excerpts, annotated by hand. The original splitter was probed on about half of them
    // while the corpus was written, and the December 2026 rules were developed against all of them,
    // so their scores are development numbers, not an unbiased estimate. They cover abbreviations
    // missing from the built-in lists, initials, lowercase continuations, units, and cases where a
    // heuristic is expected to fail (for example "Plan A." and "Anexo I." end sentences but look like initials).
    private static readonly (SentenceLanguage Language, string[] Sentences)[] Regression =
    [
        (SentenceLanguage.English, ["Mr. Smith went home. ", "He slept."]),
        (SentenceLanguage.English, ["The meeting is at 3 p.m. today. ", "Bring snacks."]),
        (SentenceLanguage.English, ["Ask Dr. Brown. ", "She knows."]),
        (SentenceLanguage.English, ["I bought apples, pears, etc. ", "Then I left."]),
        (SentenceLanguage.English, ["The firm is Acme Inc. ", "It sells tools."]),
        (SentenceLanguage.English, ["See Fig. 3 for details. ", "It shows the flow."]),
        (SentenceLanguage.English, ["He was born in St. Louis. ", "It rained."]),
        (SentenceLanguage.English, ["Smith Jr. arrived late. ", "We started."]),
        (SentenceLanguage.English, ["Prices rose 3.5% in Q1. ", "Sales fell."]),
        (SentenceLanguage.English, ["She asked, \"Why?\" ", "Nobody answered."]),
        (SentenceLanguage.English, ["Visit example.com today. ", "It's free."]),
        (SentenceLanguage.English, ["Approx. 20 people came. ", "Most left early."]),
        (SentenceLanguage.English, ["He holds a Ph.D. in physics. ", "She does too."]),
        (SentenceLanguage.English, ["It costs $4.99. ", "Buy two."]),
        (SentenceLanguage.English, ["The U.S.A. is large. ", "Canada is too."]),
        (SentenceLanguage.English, ["A. Lincoln spoke. ", "People listened."]),
        (SentenceLanguage.English, ["Wow!! ", "That was fast. ", "Okay."]),
        (SentenceLanguage.English, ["(This is a parenthetical sentence.) ", "The next one follows."]),
        (SentenceLanguage.English, ["The end.\t", "Next one."]),
        (SentenceLanguage.English, ["We met Prof. Ada Stone at noon. ", "She was kind."]),
        (SentenceLanguage.English, ["The rate fell by approx. half. ", "No one noticed."]),
        (SentenceLanguage.English, ["Use the cable, i.e. the red one. ", "Then plug it in."]),
        (SentenceLanguage.English, ["They arrived at 10 a.m. ", "Lunch was at noon."]),
        (SentenceLanguage.English, ["Version 2.0 shipped. ", "Version 3.0 is next."]),
        (SentenceLanguage.English, ["He said \"stop.\" ", "We stopped."]),
        (SentenceLanguage.English, ["Section 4.2 covers it. ", "Read it first."]),
        (SentenceLanguage.English, ["Call Mrs. Lee tomorrow. ", "She expects it."]),
        (SentenceLanguage.English, ["The box weighs 2 kg. ", "It is light."]),
        (SentenceLanguage.English, ["Plan A. ", "Plan B is worse."]),
        (SentenceLanguage.English, ["Items cost 5 vs. 7 dollars. ", "Pick one."]),
        (SentenceLanguage.English, ["Wait… ", "What happened?"]),
        (SentenceLanguage.English, ["The lab is in Bldg. 4 today. ", "Go there."]),
        (SentenceLanguage.English, ["It ended in 2019. ", "2020 was calmer."]),
        (SentenceLanguage.English, ["Read pp. 10–12 tonight. ", "Discuss tomorrow."]),
        (SentenceLanguage.English, ["E.g. the blue one works. ", "The red one fails."]),
        (SentenceLanguage.English, ["They moved to the U.K. last year. ", "It rains a lot."]),
        (SentenceLanguage.English, ["He works at Example Corp. ", "His desk is small."]),
        (SentenceLanguage.English, ["She works at Example Corp. in Ohio. ", "It is far."]),
        (SentenceLanguage.English, ["Temperatures hit 40 °C. ", "Stay inside."]),
        (SentenceLanguage.English, ["Note the entry No. 7 below. ", "It is final."]),
        (SentenceLanguage.English, ["He said no. ", "Then he left."]),
        (SentenceLanguage.Portuguese, ["A Sra. Silva chegou. ", "Ela sentou."]),
        (SentenceLanguage.Portuguese, ["O Prof. Lima falou. ", "Todos ouviram."]),
        (SentenceLanguage.Portuguese, ["Moro na Av. Paulista. ", "É longe."]),
        (SentenceLanguage.Portuguese, ["A empresa Exemplo Ltda. abriu. ", "Depois fechou."]),
        (SentenceLanguage.Portuguese, ["Custa R$ 1.500,00. ", "É caro."]),
        (SentenceLanguage.Portuguese, ["Veja a fig. 2. ", "Ela mostra tudo."]),
        (SentenceLanguage.Portuguese, ["Leia o cap. 3 hoje. ", "Amanhã leia o 4."]),
        (SentenceLanguage.Portuguese, ["Ele chegou às 10h. ", "Saiu às 11h."]),
        (SentenceLanguage.Portuguese, ["Por ex. uma maçã. ", "Ou uma pera."]),
        (SentenceLanguage.Portuguese, ["A Exemplo S.A. cresceu. ", "O lucro subiu."]),
        (SentenceLanguage.Portuguese, ["Isso foi em 300 a.C. e depois mudou. ", "Fim."]),
        (SentenceLanguage.Portuguese, ["Ele perguntou: \"Você vem?\" ", "Ela disse que sim."]),
        (SentenceLanguage.Portuguese, ["O vol. 2 saiu. ", "O vol. 3 sai logo."]),
        (SentenceLanguage.Portuguese, ["Ver p. 10. ", "Depois p. 11."]),
        (SentenceLanguage.Portuguese, ["Sim. ", "Não. ", "Talvez."]),
        (SentenceLanguage.Portuguese, ["O Sr. e a Sra. Souza vieram. ", "Foi ótimo."]),
        (SentenceLanguage.Portuguese, ["Tel.: 1234-5678. ", "Ligue já."]),
        (SentenceLanguage.Portuguese, ["Acabou!? ", "Sim."]),
        (SentenceLanguage.Portuguese, ["A obra (ver art. 3) terminou. ", "Fim."]),
        (SentenceLanguage.Portuguese, ["O Dr. João chegou. ", "A Dra. Ana também."]),
        (SentenceLanguage.Portuguese, ["A reunião é às 14h30. ", "Não atrase."]),
        (SentenceLanguage.Portuguese, ["Comprei pão, leite etc. e voltei. ", "Estava frio."]),
        (SentenceLanguage.Portuguese, ["Comprei pão, leite etc. ", "Depois voltei."]),
        (SentenceLanguage.Portuguese, ["O índice subiu 2,5%. ", "Ninguém esperava."]),
        (SentenceLanguage.Portuguese, ["Ela mora no apto. 12 do bloco B. ", "É pequeno."]),
        (SentenceLanguage.Portuguese, ["Veja o Anexo I. ", "Ele explica tudo."]),
        (SentenceLanguage.Portuguese, ["Falei com o Pe. Antônio. ", "Ele ajudou."]),
        (SentenceLanguage.Portuguese, ["O prazo é 15/03. ", "Não há prorrogação."]),
        (SentenceLanguage.Portuguese, ["O Gen. Souza saiu. ", "A tropa ficou."]),
        (SentenceLanguage.Portuguese, ["Leia a Lei nº 8.666. ", "Ela trata de licitações."]),
        (SentenceLanguage.Portuguese, ["Use p. ex. sal grosso. ", "Funciona bem."]),
        (SentenceLanguage.Portuguese, ["Ele disse: — Vamos embora. ", "E fomos."]),
        (SentenceLanguage.Portuguese, ["Página 3. ", "Página 4."]),
        (SentenceLanguage.Portuguese, ["Quanto custa? ", "Custa pouco."]),
        (SentenceLanguage.Portuguese, ["Ela é Ph.D. em química. ", "Ele também."]),
        (SentenceLanguage.Portuguese, ["Eram 3 horas... ", "Ninguém veio."]),
        (SentenceLanguage.Portuguese, ["O jogo terminou 2 a 1. ", "Foi justo."]),
        (SentenceLanguage.Portuguese, ["A Profa. Rita chegou cedo. ", "Ela abriu a sala."]),
        (SentenceLanguage.Portuguese, ["Mora em S. Paulo há anos. ", "Gosta da cidade."]),
        (SentenceLanguage.Portuguese, ["Ele nasceu em 1990. ", "Hoje tem filhos."]),
    ];

    // Held-out excerpts, written and committed after the December 2026 rules and before the splitter
    // was run on them. They were scored once and the floors below record that single run. Never edit
    // an excerpt or its annotation to match the splitter's output.
    private static readonly (SentenceLanguage Language, string[] Sentences)[] HeldOut =
    [
        (SentenceLanguage.English, ["Dr. Patel reviewed the chart. ", "Nothing changed."]),
        (SentenceLanguage.English, ["The train leaves at 6 p.m. sharp. ", "Be early."]),
        (SentenceLanguage.English, ["Our budget is $1.2 million. ", "That is tight."]),
        (SentenceLanguage.English, ["He moved to Washington, D.C. in May. ", "The move went well."]),
        (SentenceLanguage.English, ["Is it ready? ", "Not yet!"]),
        (SentenceLanguage.English, ["The file report.final.pdf is on the server. ", "Open it."]),
        (SentenceLanguage.English, ["Gen. Ortiz retired. ", "His aide stayed."]),
        (SentenceLanguage.English, ["The score was 3–1. ", "Fans cheered."]),
        (SentenceLanguage.English, ["We need eggs, flour, sugar, etc. for the cake. ", "Buy them today."]),
        (SentenceLanguage.English, ["J. R. Tolkien wrote it. ", "Many read it."]),
        (SentenceLanguage.English, ["\"Go now,\" she said. ", "He went."]),
        (SentenceLanguage.English, ["The cost rose to 12.5 percent. ", "Analysts were surprised."]),
        (SentenceLanguage.English, ["See Sec. 2 for the proof. ", "It is short."]),
        (SentenceLanguage.English, ["Mt. Everest is tall. ", "K2 is harder."]),
        (SentenceLanguage.English, ["The U.N. met today. ", "No vote was held."]),
        (SentenceLanguage.English, ["She owns two dogs. ", "3 cats live next door."]),
        (SentenceLanguage.Portuguese, ["O Sr. Costa ligou. ", "Disse que volta amanhã."]),
        (SentenceLanguage.Portuguese, ["A loja fica na R. Augusta. ", "Abre cedo."]),
        (SentenceLanguage.Portuguese, ["O preço caiu 4,2% em março. ", "Os juros também."]),
        (SentenceLanguage.Portuguese, ["Você leu o livro? ", "Li sim!"]),
        (SentenceLanguage.Portuguese, ["A Cia. Exemplo contratou. ", "Foram dez vagas."]),
        (SentenceLanguage.Portuguese, ["Ela chegou às 9h15. ", "Começou logo."]),
        (SentenceLanguage.Portuguese, ["Veja o item 3. ", "Ele resume o caso."]),
        (SentenceLanguage.Portuguese, ["O Exmo. Sr. Juiz decidiu. ", "A audiência acabou."]),
        (SentenceLanguage.Portuguese, ["Ele vive em Belo Horizonte desde 2010. ", "Gosta de lá."]),
        (SentenceLanguage.Portuguese, ["Compre arroz, feijão etc. no mercado. ", "Volte cedo."]),
        (SentenceLanguage.Portuguese, ["A Dra. Paula operou. ", "Correu tudo bem."]),
        (SentenceLanguage.Portuguese, ["— Quem é? ", "— Sou eu."]),
        (SentenceLanguage.Portuguese, ["O art. 5º garante isso. ", "Leia com calma."]),
        (SentenceLanguage.Portuguese, ["Fui ao cinema. ", "O filme era longo. ", "Dormi."]),
        (SentenceLanguage.Portuguese, ["A reunião será na sala 2. ", "Traga o relatório."]),
        (SentenceLanguage.Portuguese, ["O cel. Ramos saiu cedo. ", "Ninguém viu."]),
    ];

    [Theory]
    [InlineData(SentenceLanguage.English, 17)]
    [InlineData(SentenceLanguage.Portuguese, 15)]
    public void GoldBoundaryPrecisionAndRecall(SentenceLanguage language, int boundaryCount)
    {
        var (matches, predicted, expected) = Score(Gold, language);
        Assert.Equal(boundaryCount, expected);
        Report("Development", language, matches, predicted, expected);
        Assert.Equal(expected, predicted);
        Assert.Equal(expected, matches);
    }

    [Theory]
    // Measured floors: the fewest correct and the most false boundaries currently accepted.
    // Raise the first and lower the second when the splitter improves. Never relax them.
    [InlineData(SentenceLanguage.English, 41, 42, 42, 1)]
    [InlineData(SentenceLanguage.Portuguese, 40, 41, 41, 1)]
    public void RegressionBoundariesMeetTheMeasuredBaseline(SentenceLanguage language, int excerpts, int boundaryCount,
        int minimumCorrect, int maximumFalse)
    {
        Assert.Equal(excerpts, Regression.Count(row => row.Language == language));
        var (matches, predicted, expected) = Score(Regression, language);
        Assert.Equal(boundaryCount, expected);
        Report("Regression", language, matches, predicted, expected);
        Assert.True(matches >= minimumCorrect, $"{matches} correct boundaries, at least {minimumCorrect} required.");
        Assert.True(predicted - matches <= maximumFalse, $"{predicted - matches} false boundaries, at most {maximumFalse} allowed.");
    }

    [Theory]
    // The single measured run on the held-out excerpts. English misses "two dogs. 3 cats" and splits
    // after "J.", "R." and "Mt."; Portuguese splits after "R." and "Cia.". Same rules as above.
    [InlineData(SentenceLanguage.English, 16, 16, 15, 3)]
    [InlineData(SentenceLanguage.Portuguese, 16, 17, 17, 2)]
    public void HeldOutBoundariesMeetTheMeasuredBaseline(SentenceLanguage language, int excerpts, int boundaryCount,
        int minimumCorrect, int maximumFalse)
    {
        Assert.Equal(excerpts, HeldOut.Count(row => row.Language == language));
        var (matches, predicted, expected) = Score(HeldOut, language);
        Assert.Equal(boundaryCount, expected);
        Report("Held-out", language, matches, predicted, expected);
        Assert.True(matches >= minimumCorrect, $"{matches} correct boundaries, at least {minimumCorrect} required.");
        Assert.True(predicted - matches <= maximumFalse, $"{predicted - matches} false boundaries, at most {maximumFalse} allowed.");
    }

    private static (int Matches, int Predicted, int Expected) Score(
        (SentenceLanguage Language, string[] Sentences)[] corpus, SentenceLanguage language)
    {
        var splitter = new SentenceChunker(language);
        int matches = 0;
        int expected = 0;
        int predicted = 0;
        foreach (var row in corpus.Where(row => row.Language == language))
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

        return (matches, predicted, expected);
    }

    private void Report(string corpus, SentenceLanguage language, int matches, int predicted, int expected)
    {
        double precision = predicted == 0 ? 0 : (double)matches / predicted;
        double recall = (double)matches / expected;
        output.WriteLine("{0} {1}: {2}/{3} precision ({4:P1}), {2}/{5} recall ({6:P1})",
            corpus, language, matches, predicted, precision, expected, recall);
    }

    [Fact]
    public void DottedInitialismContinuesBeforeACapitalizedWord()
    {
        // U.S.A. abbreviates a single name within the sentence. The next
        // boundary is after "office.", with its separating space attached.
        const string first = "We visited the U.S.A. Office's branch office. ";
        const string second = "It was open.";
        var splitter = new SentenceChunker(SentenceLanguage.English);
        Assert.Equal([first.Length, first.Length + second.Length], splitter.GetSentenceEndOffsets(first + second));
        Assert.Equal([first, second], splitter.Split(first + second, new ChunkOptions(first.Length)).Select(chunk => chunk.Text));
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
