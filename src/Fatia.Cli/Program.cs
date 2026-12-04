using System.Reflection;

return Run(args, Console.Out, Console.Error);

static int Run(string[] arguments, TextWriter output, TextWriter error)
{
    if (arguments is [] or ["--help"] or ["-h"])
    {
        output.WriteLine("Usage: fatia [--help | --version]");
        return 0;
    }

    if (arguments is ["--version"])
    {
        output.WriteLine(Assembly.GetExecutingAssembly().GetName().Version);
        return 0;
    }

    error.WriteLine("Unknown arguments. Use --help for usage.");
    return 2;
}
