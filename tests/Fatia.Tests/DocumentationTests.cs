using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Markdig;
using Markdig.Syntax;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Fatia.Tests;

[CollectionDefinition("Console examples", DisableParallelization = true)]
public sealed class ConsoleExamples;

[Collection("Console examples")]
public sealed class DocumentationTests
{
    private const int OutputLimit = 16 * 1024;
    private static string DocumentationDirectory => Path.Combine(AppContext.BaseDirectory, "Documentation");

    public static TheoryData<string> DocumentationFiles()
    {
        var files = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles(DocumentationDirectory, "*.md", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal))
        {
            files.Add(Path.GetRelativePath(DocumentationDirectory, path));
        }

        return files;
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("README.pt-BR.md")]
    public void ReadmesContainRunnableCSharp(string file) => Assert.Contains(
        Markdown.Parse(File.ReadAllText(Path.Combine(DocumentationDirectory, file))).Descendants<FencedCodeBlock>(),
        block => block.Info == "csharp");

    [Theory]
    [MemberData(nameof(DocumentationFiles))]
    public async Task ExamplesCompileAndProduceTheDocumentedOutput(string file)
    {
        string markdown = File.ReadAllText(Path.Combine(DocumentationDirectory, file))
            .ReplaceLineEndings("\n");
        var blocks = Markdown.Parse(markdown).Descendants<CodeBlock>().ToArray();
        Assert.Equal(0, blocks.Length % 2);
        for (int i = 0; i < blocks.Length; i += 2)
        {
            var example = Assert.IsType<FencedCodeBlock>(blocks[i]);
            var output = Assert.IsType<FencedCodeBlock>(blocks[i + 1]);
            Assert.Equal("text", output.Info);
            string source = example.Lines.ToString();
            string expected = output.Lines.Count == 0 ? string.Empty : output.Lines + "\n";
            Assert.True(example.Info is "csharp" or "sh", $"Unsupported example language in {file}: {example.Info}");
            string actual = example.Info == "csharp" ? Execute(source) : await ExecuteCliAsync(source);
            Assert.Equal(expected, actual.ReplaceLineEndings("\n"));
        }
    }

    private static string Execute(string source)
    {
        var runtime = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var references = runtime.Split(Path.PathSeparator).Append(typeof(Chunk).Assembly.Location)
            .Distinct(StringComparer.Ordinal).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Fatia.DocumentationExample",
            [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, generalDiagnosticOption: ReportDiagnostic.Error,
                nullableContextOptions: NullableContextOptions.Enable));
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

    private static async Task<string> ExecuteCliAsync(string source)
    {
        string[] words = source.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] prefix = ["dotnet", "run", "--project", "src/Fatia.Cli", "-c", "Release", "--"];
        Assert.Equal(prefix, words.Take(prefix.Length));
        // Run the command itself against the assembly built by the test's project reference.
        // This exercises the entry point without an SDK restore or nested build.
        var (exitCode, output, error) = await RunCliAsync(words[prefix.Length..]);
        Assert.True(exitCode == 0, error);
        Assert.Empty(error);
        return output;
    }

    [Fact]
    public async Task InvalidCliInputExitsWithAnErrorAndNoReport()
    {
        // The help contract requires a depth value. A malformed command gets
        // a single stderr line and status 2 at the actual executable entry point.
        var (exitCode, output, error) = await RunCliAsync(["eval", "--depth"]);
        Assert.Equal(2, exitCode);
        Assert.Empty(output);
        Assert.Equal(["Evaluation failed. Option '--depth' requires a value. Use 'fatia eval --help' for usage.", ""],
            error.ReplaceLineEndings("\n").Split('\n'));
    }

    [Fact]
    public async Task BaselineFailureKeepsTheMetricsAndExitsWithStatusOne()
    {
        // The lexical distractor ranks before both positives, giving MRR 1/2
        // while the bundled baseline requires 1. This is a valid evaluation.
        string baseline = Path.Combine(AppContext.BaseDirectory, "evaluation", "baseline.json");
        var (exitCode, output, error) = await RunCliAsync(["eval", "--lexical-weight", "1", "--baseline", baseline]);
        Assert.Equal(1, exitCode);
        Assert.Contains("MRR               0.500000", output, StringComparison.Ordinal);
        Assert.Contains("Baseline failed for MRR. Measured 0.5, required 1.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Baseline passed.", output, StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunCliAsync(string[] arguments)
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Fatia.Cli.dll"));
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var process = Process.Start(startInfo)!;
        var output = ReadOutputAsync(process.StandardOutput, deadline.Token);
        var error = ReadOutputAsync(process.StandardError, deadline.Token);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), output, error);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The process exited while cancellation was being observed.
            }

            throw;
        }

        return (process.ExitCode, await output, await error);
    }

    private static async Task<string> ReadOutputAsync(StreamReader stream, CancellationToken cancellationToken)
    {
        char[] buffer = new char[1024];
        var output = new StringBuilder();
        bool exceededLimit = false;
        int size;
        while ((size = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            int keep = Math.Min(size, OutputLimit - output.Length);
            output.Append(buffer, 0, keep);
            exceededLimit |= keep < size;
        }

        Assert.False(exceededLimit, "The documentation example exceeded the captured output limit.");
        return output.ToString();
    }
}
