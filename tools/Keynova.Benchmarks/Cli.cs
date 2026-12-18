using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Keynova.Benchmarks;

internal static class Cli
{
    public const int ExitOk = 0;
    public const int ExitOverBudget = 1;
    public const int ExitUsage = 2;
    public const int ExitFailed = 3;

    public const int DefaultRuns = 5;

    /// <summary>Labels, in report order, for every key a scenario writes.</summary>
    public static readonly (string Key, string Label)[] Measures =
    [
        ("host.ms", "Host ready (process start → host started)"),
        ("ready.ms", "App ready (process start → launcher usable)"),
        ("index.ms", "First index (2,000 apps + commands)"),
        ("first-keystroke.ms", "First keystroke (search + inline, cold)"),
        ("keystroke.p50.ms", "Keystroke p50 (warm)"),
        ("keystroke.p95.ms", "Keystroke p95 (warm)"),
    ];

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args is ["measure", "ready", var profile, .. var directories] && directories.Length <= 1)
        {
            return ReadyScenario.Run(profile, output, error, publishedDirectory: directories.FirstOrDefault());
        }

        if (args is ["measure", var name])
        {
            var code = Scenarios.Run(name, output);
            if (code != ExitOk)
            {
                error.WriteLine($"Unknown scenario '{name}'. Known: {string.Join(", ", Scenarios.Names)}.");
                return ExitUsage;
            }

            return ExitOk;
        }

        if (!RunOptions.TryParse(args, out var options, out var problem))
        {
            error.WriteLine(problem);
            error.WriteLine("Usage: keynova-bench run [--runs N] [--budgets FILE] [--summary FILE] [--json FILE] [--app DIR]");
            return ExitUsage;
        }

        IReadOnlyDictionary<string, double> budgets;
        try
        {
            budgets = Budgets.Parse(File.ReadAllText(options.BudgetsPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            error.WriteLine($"Cannot read budgets '{options.BudgetsPath}': {exception.Message}");
            return ExitUsage;
        }

        var runs = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var scenario in Scenarios.Names)
        {
            for (var run = 0; run < options.Runs; run++)
            {
                if (!TryMeasureInChild(["measure", scenario], runs, error))
                {
                    return ExitFailed;
                }
            }
        }

        // The real app, on one profile: a first start creates it (as after installing) and is not counted.
        string[] published = options.AppDirectory is { } directory ? [Path.GetFullPath(directory)] : [];
        var home = Path.Combine(Path.GetTempPath(), "keynova-bench-app-" + Guid.NewGuid().ToString("N"));
        try
        {
            for (var run = 0; run <= options.Runs; run++)
            {
                if (!TryMeasureInChild(["measure", "ready", home, .. published], run == 0 ? new Dictionary<string, List<double>>() : runs, error))
                {
                    return ExitFailed;
                }
            }
        }
        finally
        {
            try
            {
                Directory.Delete(home, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var measures = Measures.Where(m => runs.ContainsKey(m.Key)).Select(m => new Measure(m.Key, m.Label, runs[m.Key])).ToArray();
        var verdicts = Budgets.Check(measures, budgets);
        var platform = $"{RuntimeInformation.OSDescription} · {RuntimeInformation.OSArchitecture} · {Environment.ProcessorCount} CPUs";

        var markdown = Reports.Markdown(verdicts, platform, publishedApp: published.Length > 0);
        output.Write(markdown);
        if (options.SummaryPath is { Length: > 0 } summary)
        {
            File.AppendAllText(summary, markdown + Environment.NewLine);
        }

        if (options.JsonPath is { Length: > 0 } json)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(json))!);
            File.WriteAllText(json, Reports.Json(verdicts, platform));
        }

        var over = verdicts.Where(v => v.OverBudget).ToArray();
        foreach (var verdict in over)
        {
            // GitHub shows ::error lines as annotations on the run.
            error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"::error::{verdict.Measure.Label}: median {verdict.Measure.Median:F1} ms is over the {verdict.Budget:0.##} ms budget"));
        }

        return over.Length == 0 ? ExitOk : ExitOverBudget;
    }

    /// <summary>Adds each "key=value" line of <paramref name="text"/> to <paramref name="runs"/>; false on a malformed line.</summary>
    public static bool TryParseMeasurements(string text, Dictionary<string, List<double>> runs)
    {
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0 || !double.TryParse(line.AsSpan(separator + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
            {
                return false;
            }

            var key = line[..separator];
            if (!runs.TryGetValue(key, out var values))
            {
                runs[key] = values = [];
            }

            values.Add(value);
        }

        return true;
    }

    /// <summary>The command that runs this tool again: the apphost directly, or "dotnet keynova-bench.dll".</summary>
    public static (string FileName, string[] Prefix) SelfCommand(string? processPath, string assemblyPath) =>
        processPath is null || IsDotnet(processPath) ? (processPath ?? "dotnet", [assemblyPath]) : (processPath, []);

    /// <summary>True when this tool runs as "dotnet keynova-bench.dll" rather than through its app host.</summary>
    public static bool IsDotnet(string? processPath)
    {
        if (processPath is null)
        {
            return false;
        }

        var name = processPath[(processPath.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.Equals("dotnet", StringComparison.OrdinalIgnoreCase) || name.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryMeasureInChild(string[] arguments, Dictionary<string, List<double>> runs, TextWriter error)
    {
        var (fileName, prefix) = SelfCommand(Environment.ProcessPath, typeof(Cli).Assembly.Location);
        var start = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in prefix)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var scenario = arguments[1];

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + fileName);
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
        {
            process.Kill(entireProcessTree: true);
            error.WriteLine($"Scenario '{scenario}' timed out.");
            return false;
        }

        if (process.ExitCode != ExitOk || !TryParseMeasurements(stdout, runs))
        {
            error.WriteLine($"Scenario '{scenario}' failed (exit {process.ExitCode}):");
            error.WriteLine(stdout);
            error.WriteLine(stderr.GetAwaiter().GetResult());
            return false;
        }

        return true;
    }
}

internal sealed record RunOptions(int Runs, string BudgetsPath, string? SummaryPath, string? JsonPath, string? AppDirectory = null)
{
    public static bool TryParse(string[] args, out RunOptions options, out string problem)
    {
        options = new RunOptions(Cli.DefaultRuns, Path.Combine(AppContext.BaseDirectory, "budgets.json"), null, null);
        problem = string.Empty;
        if (args.Length == 0 || args[0] != "run")
        {
            problem = "Expected 'run' or 'measure <scenario>'.";
            return false;
        }

        for (var i = 1; i < args.Length; i++)
        {
            if (i + 1 >= args.Length)
            {
                problem = $"Missing value for '{args[i]}'.";
                return false;
            }

            var value = args[++i];
            switch (args[i - 1])
            {
                case "--runs" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var runs) && runs is >= 1 and <= 50:
                    options = options with { Runs = runs };
                    break;
                case "--runs":
                    problem = "--runs takes a number from 1 to 50.";
                    return false;
                case "--budgets":
                    options = options with { BudgetsPath = value };
                    break;
                case "--summary":
                    options = options with { SummaryPath = value };
                    break;
                case "--json":
                    options = options with { JsonPath = value };
                    break;
                case "--app":
                    options = options with { AppDirectory = value };
                    break;
                default:
                    problem = $"Unknown option '{args[i - 1]}'.";
                    return false;
            }
        }

        return true;
    }
}
