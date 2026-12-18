using System.Text.Json;
using Keynova.Benchmarks;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class BenchmarkTests
{
    [TestMethod]
    public void Percentile_UsesNearestRank()
    {
        double[] values = [5, 1, 4, 2, 3];

        Assert.AreEqual(3, Stats.Median(values));
        Assert.AreEqual(1, Stats.Percentile(values, 0));
        Assert.AreEqual(5, Stats.Percentile(values, 95));
        Assert.AreEqual(5, Stats.Percentile(values, 100));
        Assert.AreEqual(2, Stats.Median([4, 2, 1, 3]));
        Assert.AreEqual(7, Stats.Median([7]));
    }

    [TestMethod]
    public void Percentile_OfNothing_Throws() =>
        Assert.ThrowsExactly<ArgumentException>(() => Stats.Median([]));

    [TestMethod]
    public void Budgets_IgnoreMissingZeroAndNonNumericValues()
    {
        var budgets = Budgets.Parse("""{ "budgets": { "host.ms": 2000, "index.ms": 0, "first-keystroke.ms": "fast" } }""");

        Assert.HasCount(1, budgets);
        Assert.AreEqual(2000, budgets["host.ms"]);
        Assert.IsEmpty(Budgets.Parse("{}"));
    }

    [TestMethod]
    public void Check_FlagsOnlyMediansOverTheirBudget()
    {
        var budgets = new Dictionary<string, double> { ["host.ms"] = 100, ["index.ms"] = 10 };
        Measure[] measures =
        [
            new("host.ms", "Host", [90, 150, 95]),
            new("index.ms", "Index", [12, 11, 30]),
            new("typing.ms", "Typing", [1000]),
        ];

        var verdicts = Budgets.Check(measures, budgets);

        Assert.IsFalse(verdicts[0].OverBudget, "One slow run out of three is noise, not a regression.");
        Assert.IsTrue(verdicts[1].OverBudget);
        Assert.IsNull(verdicts[2].Budget);
        Assert.IsFalse(verdicts[2].OverBudget, "Without a budget a measure is only reported.");
    }

    [TestMethod]
    public void Markdown_ShowsMedianBudgetAndEveryRun()
    {
        Verdict[] verdicts =
        [
            new(new Measure("host.ms", "Host ready", [180, 171, 143]), 2000),
            new(new Measure("index.ms", "First index", [400, 410, 390]), 150),
            new(new Measure("keystroke.p50.ms", "Keystroke p50", [0.66, 0.73, 0.68]), null),
        ];

        var markdown = Reports.Markdown(verdicts, "Test OS");

        StringAssert.Contains(markdown, "Keynova performance · Test OS");
        StringAssert.Contains(markdown, "| Host ready | 171 ms ✅ | 2000 ms | 180 ms, 171 ms, 143 ms |");
        StringAssert.Contains(markdown, "| First index | 400 ms ❌ | 150 ms |");
        StringAssert.Contains(markdown, "| Keystroke p50 | 0.68 ms | — | 0.66 ms, 0.73 ms, 0.68 ms |");
    }

    [TestMethod]
    public void Json_KeepsKeysMediansBudgetsAndRuns()
    {
        Verdict[] verdicts =
        [
            new(new Measure("host.ms", "Host", [3, 1, 2]), 10),
            new(new Measure("index.ms", "Index", [5]), null),
        ];

        using var document = JsonDocument.Parse(Reports.Json(verdicts, "Test OS"));
        var measures = document.RootElement.GetProperty("measures");

        Assert.AreEqual("Test OS", document.RootElement.GetProperty("platform").GetString());
        Assert.AreEqual("host.ms", measures[0].GetProperty("key").GetString());
        Assert.AreEqual(2, measures[0].GetProperty("median").GetDouble());
        Assert.AreEqual(10, measures[0].GetProperty("budget").GetDouble());
        Assert.AreEqual(3, measures[0].GetProperty("runs").GetArrayLength());
        Assert.IsFalse(measures[1].TryGetProperty("budget", out _));
    }

    [TestMethod]
    public void Measurements_AreReadFromKeyValueLines()
    {
        var runs = new Dictionary<string, List<double>>();

        Assert.IsTrue(Cli.TryParseMeasurements("host.ms=12.5\r\nindex.ms=3\n", runs));
        Assert.IsTrue(Cli.TryParseMeasurements("host.ms=14\n", runs));
        CollectionAssert.AreEqual(new[] { 12.5, 14 }, runs["host.ms"]);
        CollectionAssert.AreEqual(new[] { 3.0 }, runs["index.ms"]);

        Assert.IsFalse(Cli.TryParseMeasurements("Indexed 2000 applications", new Dictionary<string, List<double>>()));
        Assert.IsFalse(Cli.TryParseMeasurements("host.ms=fast", new Dictionary<string, List<double>>()));
        Assert.IsFalse(Cli.TryParseMeasurements("host.ms=-1", new Dictionary<string, List<double>>()));
    }

    [TestMethod]
    public void SelfCommand_RunsTheDllThroughDotnet_AndTheAppHostDirectly()
    {
        var viaDotnet = Cli.SelfCommand("/usr/share/dotnet/dotnet", "/repo/keynova-bench.dll");
        var viaHost = Cli.SelfCommand(@"C:\repo\keynova-bench.exe", @"C:\repo\keynova-bench.dll");
        var viaDotnetExe = Cli.SelfCommand(@"C:\Program Files\dotnet\dotnet.exe", @"C:\repo\keynova-bench.dll");

        Assert.AreEqual("/usr/share/dotnet/dotnet", viaDotnet.FileName);
        CollectionAssert.AreEqual(new[] { "/repo/keynova-bench.dll" }, viaDotnet.Prefix);
        Assert.AreEqual(@"C:\repo\keynova-bench.exe", viaHost.FileName);
        Assert.IsEmpty(viaHost.Prefix);
        CollectionAssert.AreEqual(new[] { @"C:\repo\keynova-bench.dll" }, viaDotnetExe.Prefix);
    }

    [TestMethod]
    public void SelfCommand_WithoutAKnownProcessPath_UsesDotnet()
    {
        var (fileName, prefix) = Cli.SelfCommand(null, "/repo/keynova-bench.dll");

        Assert.AreEqual("dotnet", fileName);
        CollectionAssert.AreEqual(new[] { "/repo/keynova-bench.dll" }, prefix);
    }

    [TestMethod]
    public void AppCommand_StartsKeynovaFromTheToolsFolder_TheWayTheToolItselfRuns()
    {
        var viaDotnet = ReadyScenario.AppCommand("/usr/share/dotnet/dotnet", "/repo/bench", windows: false);
        var viaHost = ReadyScenario.AppCommand("/repo/bench/keynova-bench", "/repo/bench", windows: false);
        var viaWindowsHost = ReadyScenario.AppCommand(@"C:\bench\keynova-bench.exe", @"C:\bench", windows: true);

        Assert.AreEqual("/usr/share/dotnet/dotnet", viaDotnet.FileName);
        CollectionAssert.AreEqual(new[] { Path.Combine("/repo/bench", "keynova.dll") }, viaDotnet.Prefix);
        Assert.AreEqual(Path.Combine("/repo/bench", "keynova"), viaHost.FileName);
        Assert.IsEmpty(viaHost.Prefix);
        Assert.AreEqual(Path.Combine(@"C:\bench", "keynova.exe"), viaWindowsHost.FileName);
    }

    [TestMethod]
    public void PublishedCommand_StartsTheNativeProgram()
    {
        Assert.AreEqual(Path.Combine("/repo/publish", "keynova"), ReadyScenario.PublishedCommand("/repo/publish", windows: false).FileName);
        Assert.AreEqual(Path.Combine(@"C:\publish", "keynova.exe"), ReadyScenario.PublishedCommand(@"C:\publish", windows: true).FileName);
        Assert.IsEmpty(ReadyScenario.PublishedCommand("/repo/publish", windows: false).Prefix);
    }

    [TestMethod]
    public void DatabaseOpened_LooksOnlyAtTheLastStart()
    {
        using var temp = new TempDirectory();
        var logs = temp.Combine("logs");
        Assert.IsFalse(ReadyScenario.DatabaseOpened(logs), "no log yet");

        Directory.CreateDirectory(logs);
        var log = Path.Combine(logs, "keynova-20261218.log");
        File.WriteAllLines(log, ["[INF] : Host ready in 80 ms", "[INF] KeynovaDatabase: Database ready in 20 ms (schema updated)"]);
        Assert.IsTrue(ReadyScenario.DatabaseOpened(logs));

        File.AppendAllLines(log, ["[INF] : Host ready in 70 ms", "[ERR] KeynovaDatabase: Database could not be opened"]);
        Assert.IsFalse(ReadyScenario.DatabaseOpened(logs));
    }

    [TestMethod]
    public void Markdown_SaysWhichBuildWasStarted()
    {
        StringAssert.Contains(Reports.Markdown([], "Test OS"), "JIT build");
        StringAssert.Contains(Reports.Markdown([], "Test OS", publishedApp: true), "the published Native AOT app");
    }

    [TestMethod]
    public void ReadyTimes_AreReadFromEveryLogFile_InOrder()
    {
        using var temp = new TempDirectory();
        var logs = temp.Combine("logs");
        Assert.IsEmpty(ReadyScenario.ReadyTimes(logs), "no folder yet");

        Directory.CreateDirectory(logs);
        File.WriteAllLines(Path.Combine(logs, "keynova-20261210.log"),
        [
            "2026-12-10 23:59:58.000 +02:00 [INF] : Host ready in 228 ms",
            "2026-12-10 23:59:59.000 +02:00 [INF] Keynova.Presentation.App: Ready in 1514 ms after process start",
        ]);
        File.WriteAllLines(Path.Combine(logs, "keynova-20261211.log"),
        [
            "2026-12-11 00:00:05.000 +02:00 [INF] Keynova.Presentation.App: Ready in 802 ms after process start",
        ]);

        CollectionAssert.AreEqual(new[] { 1514.0, 802.0 }, ReadyScenario.ReadyTimes(logs).ToArray());

        // The app keeps its log open while it runs.
        using var open = new FileStream(Path.Combine(logs, "keynova-20261211.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        open.Write("2026-12-11 00:01:00.000 +02:00 [INF] Keynova.Presentation.App: Ready in 790 ms after process start\n"u8);
        open.Flush();
        Assert.AreEqual(790, ReadyScenario.ReadyTimes(logs)[^1]);
    }

    [TestMethod]
    public void OutputTail_KeepsTheLastLines()
    {
        var tail = new OutputTail(2);
        tail.Add("one");
        tail.Add(null);
        tail.Add("two");
        tail.Add("three");

        CollectionAssert.AreEqual(new[] { "two", "three" }, tail.Lines.ToArray());

        var nothing = new OutputTail(0);
        nothing.Add("ignored");
        Assert.IsEmpty(nothing.Lines);
    }

    [TestMethod]
    public void LogTail_IsTheEndOfTheNewestLog()
    {
        using var temp = new TempDirectory();
        var logs = temp.Combine("logs");
        Assert.IsEmpty(ReadyScenario.LogTail(logs, 5), "no folder yet");

        Directory.CreateDirectory(logs);
        File.WriteAllLines(Path.Combine(logs, "keynova-20261210.log"), ["yesterday"]);
        File.WriteAllLines(Path.Combine(logs, "keynova-20261211.log"), ["a", "b", "[FTL] : Keynova terminated unexpectedly", "System.Exception: XOpenDisplay failed"]);

        CollectionAssert.AreEqual(
            new[] { "[FTL] : Keynova terminated unexpectedly", "System.Exception: XOpenDisplay failed" },
            ReadyScenario.LogTail(logs, 2).ToArray());
    }

    [TestMethod]
    public void ReadyScenario_ShowsWhyKeynovaFailedToStart()
    {
        // An X display that doesn't exist: Avalonia fails to start, as a runner without a desktop would.
        if (!OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("Needs Linux (fails Keynova's start through DISPLAY).");
        }

        using var temp = new TempDirectory();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = ReadyScenario.Run(temp.Path, output, error, new Dictionary<string, string> { ["DISPLAY"] = ":4999" });
        var text = error.ToString();

        Assert.AreEqual(Cli.ExitFailed, code);
        StringAssert.Contains(text, "before it was ready");
        StringAssert.Contains(text, "Keynova terminated unexpectedly", "the app's log is shown: its profile is deleted afterwards");
    }

    [TestMethod]
    public void ReadyScenario_StartsTheRealApp_AndReadsWhenItWasReady()
    {
        // Needs a desktop session: Linux CI has Xvfb; Windows is measured by the CI step itself.
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Assert.Inconclusive("Needs Linux with an X display.");
        }

        using var temp = new TempDirectory();
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.AreEqual(Cli.ExitOk, Cli.Run(["measure", "ready", temp.Path], output, error), error.ToString());

        var runs = new Dictionary<string, List<double>>();
        Assert.IsTrue(Cli.TryParseMeasurements(output.ToString(), runs), output.ToString());
        Assert.IsGreaterThan(0, runs["ready.ms"][0]);
        Assert.HasCount(1, ReadyScenario.ReadyTimes(temp.Combine("logs")));
    }

    [TestMethod]
    public void RunOptions_ParseDefaultsAndValues()
    {
        Assert.IsTrue(RunOptions.TryParse(["run"], out var defaults, out _));
        Assert.AreEqual(Cli.DefaultRuns, defaults.Runs);
        Assert.AreEqual("budgets.json", Path.GetFileName(defaults.BudgetsPath));
        Assert.IsNull(defaults.SummaryPath);

        Assert.IsTrue(RunOptions.TryParse(["run", "--runs", "3", "--budgets", "b.json", "--summary", "s.md", "--json", "r.json"], out var options, out _));
        Assert.AreEqual(new RunOptions(3, "b.json", "s.md", "r.json"), options);

        Assert.IsTrue(RunOptions.TryParse(["run", "--app", "publish"], out var published, out _));
        Assert.AreEqual("publish", published.AppDirectory);
    }

    [TestMethod]
    [DataRow(new string[0])]
    [DataRow(new[] { "measure" })]
    [DataRow(new[] { "run", "--runs" })]
    [DataRow(new[] { "run", "--runs", "0" })]
    [DataRow(new[] { "run", "--runs", "many" })]
    [DataRow(new[] { "run", "--faster", "please" })]
    public void BadArguments_AreRejected(string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.AreEqual(Cli.ExitUsage, Cli.Run(args, output, error));
        StringAssert.Contains(error.ToString(), "Usage:");
    }

    [TestMethod]
    public void UnknownScenario_IsRejected()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.AreEqual(Cli.ExitUsage, Cli.Run(["measure", "everything"], output, error));
        StringAssert.Contains(error.ToString(), "first-keystroke");
    }

    [TestMethod]
    public void MissingBudgetsFile_IsReportedBeforeAnythingRuns()
    {
        using var temp = new TempDirectory();
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.AreEqual(Cli.ExitUsage, Cli.Run(["run", "--budgets", temp.Combine("none.json")], output, error));
        StringAssert.Contains(error.ToString(), "Cannot read budgets");
        Assert.AreEqual(string.Empty, output.ToString());
    }

    [TestMethod]
    public void SyntheticApplications_AreDistinctAndStable()
    {
        var first = SyntheticApplications.Create(Scenarios.SyntheticAppCount);
        var second = SyntheticApplications.Create(Scenarios.SyntheticAppCount);

        Assert.HasCount(Scenarios.SyntheticAppCount, first);
        Assert.AreEqual(first.Count, first.Select(a => a.Id).Distinct().Count());
        Assert.AreEqual(first.Count, first.Select(a => a.DisplayName).Distinct().Count());
        CollectionAssert.AreEqual(first.Select(a => a.DisplayName).ToArray(), second.Select(a => a.DisplayName).ToArray());
    }

    [TestMethod]
    [DataRow("index", new[] { "index.ms" })]
    [DataRow("first-keystroke", new[] { "first-keystroke.ms" })]
    [DataRow("typing", new[] { "keystroke.p50.ms", "keystroke.p95.ms" })]
    public void Scenario_MeasuresTheRealHost(string scenario, string[] keys)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.AreEqual(Cli.ExitOk, Cli.Run(["measure", scenario], output, error), error.ToString());

        var runs = new Dictionary<string, List<double>>();
        Assert.IsTrue(Cli.TryParseMeasurements(output.ToString(), runs), output.ToString());
        CollectionAssert.AreEquivalent(keys, runs.Keys.ToArray());
        Assert.IsTrue(runs.Values.All(v => v[0] > 0), output.ToString());
    }

    [TestMethod]
    public void EveryReportedMeasure_HasABudget_AndEveryBudgetIsReported()
    {
        var budgets = Budgets.Parse(File.ReadAllText(BudgetsFile()));
        var keys = Cli.Measures.Select(m => m.Key).ToArray();

        CollectionAssert.AreEquivalent(keys, budgets.Keys.ToArray());
        Assert.IsTrue(budgets["keystroke.p50.ms"] <= budgets["keystroke.p95.ms"]);
        Assert.IsTrue(budgets.Values.All(b => b > 0));
    }

    private static string BudgetsFile()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "tools", "Keynova.Benchmarks", "budgets.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("tools/Keynova.Benchmarks/budgets.json was not found above " + AppContext.BaseDirectory);
    }
}
