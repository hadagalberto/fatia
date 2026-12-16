namespace Fatia.Tests;

public sealed class CodeTests
{
    [Theory]
    [InlineData("var (\n a = 1\n b = 2\n) // end\n")]
    [InlineData("const poem = `line\nnext\n`\n")]
    [InlineData("var title = \"synthetic\"\n")]
    [InlineData("const code = 42\n")]
    [InlineData("const code = 42.\n")]
    [InlineData("var title = \U00010400\n")]
    public void GoImplicitSemicolonEndsAFittingTopLevelDeclaration(string first)
    {
        // https://go.dev/ref/spec#Semicolons
        // A newline after a closing parenthesis, identifier or literal inserts a semicolon.
        // Give the chunker enough space to reach the next 'var (' line but not
        // enough space for both declarations.
        const string second = "var (\n extra = 3\n)\n";
        var chunks = new CodeChunker(CodeLanguage.Go).Split(first + second, new(first.Length + "var (\n".Length));
        Assert.Equal([first, second], chunks.Select(chunk => chunk.Text));
    }

    [Fact]
    public void GoKeywordWithoutAnImplicitSemicolonStaysWithItsDeclaration()
    {
        // https://go.dev/ref/spec#Semicolons
        // The package name ends the package clause, but the keyword "var"
        // permits the rest of its declaration on the following line.
        const string prefix = "package sample\n";
        const string declaration = "var\n title = \"synthetic\"\n";
        var chunks = new CodeChunker(CodeLanguage.Go).Split(prefix + declaration, new(declaration.Length));
        Assert.Equal([prefix, declaration], chunks.Select(chunk => chunk.Text));
    }

    [Theory]
    [InlineData("$@")]
    [InlineData("@$")]
    public void CSharpVerbatimInterpolationKeepsItsMultilineStatement(string prefix)
    {
        // Both prefix orders are valid and the escaped closing brace inside the string
        // cannot end the statement. The only real semicolon follows the closing quote.
        // https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/tokens/interpolated#special-characters
        string first = "var snippet = " + prefix + "\"\n}};\nend\";\n";
        const string next = "int next = 2;\n";
        var chunks = new CodeChunker(CodeLanguage.CSharp).Split(first + next, new(first.Length));
        Assert.Equal([first, next], chunks.Select(chunk => chunk.Text));
    }

    public static TheoryData<CodeLanguage, string, string> Blocks => new()
    {
        { CodeLanguage.CSharp, "int A() {\r\n  var s = \"}\"; /* {\r\n  } */\r\n  return 1;\r\n}\r\n",
            "int B() {\r\n  return 2;\r\n}\r\n" },
        { CodeLanguage.Python, "@wrap\r\ndef a():\r\n    value = '''\r\nnot_a_dedent\r\n    '''\r\n    return value\r\n",
            "@wrap\r\nasync def b():\r\n\treturn 2\r\n" },
        { CodeLanguage.TypeScript, "function a() {\n  return `{`; // }\n}\n",
            "function b() {\n  return 2;\n}\n" },
        { CodeLanguage.Java, "int a() {\n  char c = '}';\n  return c;\n}\n",
            "int b() {\n  return 2;\n}\n" },
        { CodeLanguage.Go, "func a() string {\n  return `\n}\n{`\n}\n",
            "func b() int {\n  return 2\n}\n" },
    };

    [Theory]
    [MemberData(nameof(Blocks))]
    public void FittingDefinitionsSplitAtStructuralBoundaries(CodeLanguage language, string first, string second)
    {
        // Both definitions fit individually, and their concatenation exceeds the larger definition's width.
        // Braces inside strings and comments and the apparent dedent inside a triple-quoted string are inert.
        var chunks = new CodeChunker(language).Split(first + second, new(Math.Max(first.Length, second.Length)));
        Assert.Equal([first, second], chunks.Select(chunk => chunk.Text));
    }

    [Fact]
    public void BreaksBetweenMethodsInsideAClass()
    {
        const string first = "class Box {\n  int A() {\n    return 1;\n  }\n";
        const string second = "  int B() {\n    return 2;\n  }\n}\n";
        Assert.Equal([first, second], new CodeChunker(CodeLanguage.CSharp).Split(first + second, new(first.Length))
            .Select(chunk => chunk.Text));
    }

    [Fact]
    public void IncompleteSourceUsesGraphemeSafeFallback()
    {
        const string source = "function f() {\r\n const text = `👩‍🔬abcdef";
        var chunks = new CodeChunker(CodeLanguage.TypeScript)
            .Split(source, new(5) { Overlap = 2, IncludeUtf8Offsets = true });
        ChunkInvariantTests.AssertCoverage(source, chunks, 5, 2);
    }

    [Fact]
    public void PythonContinuationDoesNotOpenAFalseTopLevelUnit()
    {
        const string first = "def a():\n    return (\n0,\n        1)\n";
        const string second = "def b():\n    return 2\n";
        Assert.Equal([first, second], new CodeChunker(CodeLanguage.Python).Split(first + second, new(first.Length))
            .Select(chunk => chunk.Text));
    }

    [Fact]
    public void PythonElseClauseStaysWithItsFittingCompoundStatement()
    {
        const string prefix = "prepare()\n";
        const string compound = "if ready:\n    run()\nelse:\n    wait()\n";
        // The if and else suites fit together. Appending them to the previous
        // top-level statement would exceed the budget.
        Assert.Equal([prefix, compound],
            new CodeChunker(CodeLanguage.Python).Split(prefix + compound, new(compound.Length))
                .Select(chunk => chunk.Text));
    }

    [Fact]
    public void CSharpDoubledQuotesAndBracesInVerbatimStringsAreInert()
    {
        const string first = "string A() {\n  return @\"x\"\"\n}\n{\";\n}\n";
        const string second = "int B() {\n  return 1;\n}\n";
        // The quote pair is part of the string, as are both braces on its continuation lines.
        // The next top-level cut is the closing brace of A.
        Assert.Equal([first, second], new CodeChunker(CodeLanguage.CSharp).Split(first + second, new(first.Length))
            .Select(chunk => chunk.Text));
    }
}
