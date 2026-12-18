namespace Keynova.Benchmarks;

/// <summary>
/// keynova-bench run [--runs 5] [--budgets FILE] [--summary FILE] [--json FILE] [--app DIR]
/// keynova-bench measure &lt;host|index|first-keystroke|typing&gt;   (one measurement in this process; used by run)
/// --app starts the published Keynova in DIR for "App ready", rather than the JIT build next to this tool.
/// </summary>
/// <remarks>A named class rather than top-level statements, so no global "Program" hides Keynova.Desktop.Program in the tests.</remarks>
internal static class EntryPoint
{
    public static int Main(string[] args) => Cli.Run(args, Console.Out, Console.Error);
}
