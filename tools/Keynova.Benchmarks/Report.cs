using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Keynova.Benchmarks;

/// <summary>One number measured several times (each in a fresh process for the cold ones).</summary>
/// <param name="Key">"host.ms": the scenario and value, as budgets.json names it.</param>
public sealed record Measure(string Key, string Label, IReadOnlyList<double> Runs)
{
    public double Median => Stats.Median(Runs);
}

/// <summary>A measure checked against its budget; no budget means it is only reported.</summary>
public sealed record Verdict(Measure Measure, double? Budget)
{
    public bool OverBudget => Budget is { } budget && Measure.Median > budget;
}

public static class Stats
{
    public static double Median(IReadOnlyList<double> values) => Percentile(values, 50);

    /// <summary>Nearest-rank percentile (0–100) of <paramref name="values"/>.</summary>
    public static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0)
        {
            throw new ArgumentException("No values.", nameof(values));
        }

        var sorted = values.Order().ToArray();
        var rank = (int)Math.Ceiling(percentile / 100 * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }
}

public static class Budgets
{
    /// <summary>Reads budgets.json: { "budgets": { "host.ms": 4000, … } }, in milliseconds.</summary>
    public static IReadOnlyDictionary<string, double> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (document.RootElement.TryGetProperty("budgets", out var budgets) && budgets.ValueKind == JsonValueKind.Object)
        {
            foreach (var budget in budgets.EnumerateObject())
            {
                if (budget.Value.ValueKind == JsonValueKind.Number && budget.Value.GetDouble() > 0)
                {
                    result[budget.Name] = budget.Value.GetDouble();
                }
            }
        }

        return result;
    }

    public static IReadOnlyList<Verdict> Check(IEnumerable<Measure> measures, IReadOnlyDictionary<string, double> budgets) =>
        measures.Select(m => new Verdict(m, budgets.TryGetValue(m.Key, out var budget) ? budget : null)).ToArray();
}

public static class Reports
{
    /// <summary>The job summary: a table of medians against budgets, with every run for context.</summary>
    public static string Markdown(IReadOnlyList<Verdict> verdicts, string platform, bool publishedApp = false)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"### Keynova performance · {platform}");
        text.AppendLine();
        text.AppendLine("| Measure | Median | Budget | Runs |");
        text.AppendLine("| --- | ---: | ---: | --- |");
        foreach (var verdict in verdicts)
        {
            var status = verdict.Budget is null ? string.Empty : verdict.OverBudget ? " ❌" : " ✅";
            var budget = verdict.Budget is { } b ? Ms(b) : "—";
            var runs = string.Join(", ", verdict.Measure.Runs.Select(Ms));
            text.AppendLine(CultureInfo.InvariantCulture, $"| {verdict.Measure.Label} | {Ms(verdict.Measure.Median)}{status} | {budget} | {runs} |");
        }

        text.AppendLine();
        text.AppendLine(publishedApp
            ? "\"App ready\" is the published Native AOT app, as released; the other measures run on the JIT. Cold measures each run in a fresh process."
            : "JIT build (the released app is Native AOT, so it starts faster); cold measures each run in a fresh process.");
        return text.ToString();
    }

    /// <summary>The numbers for comparing runs over time.</summary>
    public static string Json(IReadOnlyList<Verdict> verdicts, string platform)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("platform", platform);
            writer.WriteStartArray("measures");
            foreach (var verdict in verdicts)
            {
                writer.WriteStartObject();
                writer.WriteString("key", verdict.Measure.Key);
                writer.WriteNumber("median", Math.Round(verdict.Measure.Median, 2));
                if (verdict.Budget is { } budget)
                {
                    writer.WriteNumber("budget", budget);
                }

                writer.WriteStartArray("runs");
                foreach (var run in verdict.Measure.Runs)
                {
                    writer.WriteNumberValue(Math.Round(run, 2));
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Ms(double value) => value < 10
        ? value.ToString("0.00", CultureInfo.InvariantCulture) + " ms"
        : value.ToString("0", CultureInfo.InvariantCulture) + " ms";
}
