using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Fatia.Tests;

[CollectionDefinition("Console examples", DisableParallelization = true)]
public sealed class ConsoleExamples;

[Collection("Console examples")]
public sealed partial class DocumentationTests
{
    public static TheoryData<string> DocumentationFiles()
    {
        var files = new TheoryData<string>();
        foreach (string path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Documentation"), "*.md")
                     .Order(StringComparer.Ordinal))
        {
            files.Add(Path.GetFileName(path));
        }

        return files;
    }

    [Theory]
    [MemberData(nameof(DocumentationFiles))]
    public void ExamplesCompileAndProduceTheDocumentedOutput(string file)
    {
        string markdown = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Documentation", file))
            .ReplaceLineEndings("\n");
        var fences = FencedBlocks().Matches(markdown);
        Assert.Equal(0, fences.Count % 2);
        for (int i = 0; i < fences.Count; i += 2)
        {
            Assert.Equal("csharp", fences[i].Groups["language"].Value);
            Assert.Equal("text", fences[i + 1].Groups["language"].Value);
            string source = fences[i].Groups["content"].Value;
            string expected = fences[i + 1].Groups["content"].Value;
            Assert.Equal(expected, Execute(source).ReplaceLineEndings("\n"));
        }
    }

    private static string Execute(string source)
    {
        var runtime = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var references = runtime.Split(Path.PathSeparator).Append(typeof(Chunk).Assembly.Location)
            .Distinct(StringComparer.Ordinal).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Fatia.DocumentationExample",
            [CSharpSyntaxTree.ParseText("global using System;\n" + source)], references,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, generalDiagnosticOption: ReportDiagnostic.Error));
        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        image.Position = 0;
        var context = new AssemblyLoadContext("Documentation example", isCollectible: true);
        var original = Console.Out;
        using var capture = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            MethodInfo entryPoint = context.LoadFromStream(image).EntryPoint!;
            Console.SetOut(capture);
            entryPoint.Invoke(null, [Array.Empty<string>()]);
            return capture.ToString();
        }
        finally
        {
            Console.SetOut(original);
            context.Unload();
        }
    }

    [GeneratedRegex(@"^(?<fence>~{3,}|`{3,})(?<language>[^\n]*)\n(?<content>[\s\S]*?)^\k<fence>[ \t]*$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex FencedBlocks();
}
