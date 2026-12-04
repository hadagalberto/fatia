using System.Reflection;

namespace Fatia.Cli;

internal static class CliProgram
{
    private static Task<int> Main(string[] args) => RunAsync(args, Console.Out, Console.Error);

    internal static async Task<int> RunAsync(string[] arguments, TextWriter output, TextWriter error,
        CancellationToken cancellationToken = default)
    {
        if (arguments is [] or ["--help"] or ["-h"])
        {
            output.WriteLine("Usage: fatia [--help | --version | eval [--help]]");
            return 0;
        }

        if (arguments is ["--version"])
        {
            output.WriteLine(Assembly.GetExecutingAssembly().GetName().Version);
            return 0;
        }

        if (arguments is ["eval", ..])
        {
            return await EvaluationCommand.RunAsync(arguments[1..], output, error, cancellationToken).ConfigureAwait(false);
        }

        error.WriteLine("Unknown arguments. Use --help for usage.");
        return 2;
    }
}
