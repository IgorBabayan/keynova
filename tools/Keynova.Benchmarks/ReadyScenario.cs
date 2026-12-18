using System.Diagnostics;
using System.Globalization;
using Keynova.Presentation.Services;

namespace Keynova.Benchmarks;

/// <summary>
/// Starts the real app (Keynova next to this tool) on a profile of its own and reads how long it took until the
/// launcher could be used: the "ready" line it logs (<see cref="StartupLog"/>). Then asks it to quit.
/// </summary>
internal static class ReadyScenario
{
    public static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(20);

    /// <summary>How much of the app's console output and log is shown when it fails to start.</summary>
    public const int TailLines = 60;

    /// <summary>The command that starts Keynova from <paramref name="directory"/>: "dotnet keynova.dll" or its app host.</summary>
    public static (string FileName, string[] Prefix) AppCommand(string? processPath, string directory, bool windows) =>
        processPath is null || Cli.IsDotnet(processPath)
            ? (processPath ?? "dotnet", [Path.Combine(directory, "keynova.dll")])
            : (Path.Combine(directory, windows ? "keynova.exe" : "keynova"), []);

    /// <summary>The published program in <paramref name="directory"/>: native, so it never runs through dotnet.</summary>
    public static (string FileName, string[] Prefix) PublishedCommand(string directory, bool windows) =>
        (Path.Combine(directory, windows ? "keynova.exe" : "keynova"), []);

    /// <summary>Every ready time logged so far in <paramref name="logDirectory"/>, oldest first.</summary>
    public static IReadOnlyList<double> ReadyTimes(string logDirectory)
    {
        var times = new List<double>();
        if (!Directory.Exists(logDirectory))
        {
            return times;
        }

        foreach (var file in Directory.GetFiles(logDirectory, "*.log").Order(StringComparer.Ordinal))
        {
            try
            {
                // The app is still writing: share the file.
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (StartupLog.TryParseReady(line, out var milliseconds))
                    {
                        times.Add(milliseconds);
                    }
                }
            }
            catch (IOException)
            {
            }
        }

        return times;
    }

    /// <param name="environment">Extra variables for the app (tests use it to make the start fail).</param>
    /// <param name="publishedDirectory">The published app to start; null for the build next to this tool.</param>
    public static int Run(string home, TextWriter output, TextWriter error, IReadOnlyDictionary<string, string>? environment = null, string? publishedDirectory = null)
    {
        var logs = Path.Combine(home, "logs");
        var before = ReadyTimes(logs).Count;
        var (fileName, prefix) = publishedDirectory is null
            ? AppCommand(Environment.ProcessPath, AppContext.BaseDirectory, OperatingSystem.IsWindows())
            : PublishedCommand(publishedDirectory, OperatingSystem.IsWindows());

        var console = new OutputTail(TailLines);
        using var app = Start(fileName, prefix, home, [], console, environment);
        var started = Stopwatch.GetTimestamp();
        double? ready = null;
        while (Stopwatch.GetElapsedTime(started) < ReadyTimeout)
        {
            // The log is flushed every couple of seconds; the time in it was taken by the app itself.
            var times = ReadyTimes(logs);
            if (times.Count > before)
            {
                ready = times[^1];
                break;
            }

            if (app.HasExited)
            {
                app.WaitForExit();
                error.WriteLine($"Keynova exited with code {app.ExitCode} before it was ready.");
                Diagnose(error, console, logs);
                return Cli.ExitFailed;
            }

            Thread.Sleep(100);
        }

        Quit(app, fileName, prefix, home);
        if (ready is not { } milliseconds)
        {
            error.WriteLine($"Keynova did not report ready within {ReadyTimeout.TotalSeconds:F0} s.");
            Diagnose(error, console, logs);
            return Cli.ExitFailed;
        }

        // Keynova keeps running without its database, so a build that can't open it would look fine here.
        if (!DatabaseOpened(logs))
        {
            error.WriteLine("Keynova started, but its database did not open.");
            Diagnose(error, console, logs);
            return Cli.ExitFailed;
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ready.ms={milliseconds:R}"));
        return Cli.ExitOk;
    }

    /// <summary>Whether the last start in the newest log opened the database. Read after quitting, when the log is complete.</summary>
    public static bool DatabaseOpened(string logDirectory)
    {
        var lines = LogTail(logDirectory, int.MaxValue);
        var start = lines.Count - 1;
        while (start > 0 && !lines[start].Contains("Host ready", StringComparison.Ordinal))
        {
            start--;
        }

        return lines.Skip(Math.Max(start, 0)).Any(l => l.Contains("Database ready in", StringComparison.Ordinal));
    }

    private static void Quit(Process app, string fileName, string[] prefix, string home)
    {
        try
        {
            using var quit = Start(fileName, prefix, home, ["--quit"], new OutputTail(0));
            quit.WaitForExit(QuitTimeout);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }

        if (!app.WaitForExit(QuitTimeout))
        {
            try
            {
                app.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    /// <summary>The last <paramref name="count"/> lines of the newest log in <paramref name="logDirectory"/>.</summary>
    public static IReadOnlyList<string> LogTail(string logDirectory, int count)
    {
        if (!Directory.Exists(logDirectory) || Directory.GetFiles(logDirectory, "*.log").Order(StringComparer.Ordinal).LastOrDefault() is not { } newest)
        {
            return [];
        }

        var tail = new OutputTail(count);
        try
        {
            using var stream = new FileStream(newest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                tail.Add(line);
            }
        }
        catch (IOException)
        {
        }

        return tail.Lines;
    }

    /// <summary>What a failed start left behind: its console output and the end of its log (the profile is deleted after).</summary>
    private static void Diagnose(TextWriter error, OutputTail console, string logs)
    {
        error.WriteLine("--- Keynova console output (last lines) ---");
        foreach (var line in console.Lines)
        {
            error.WriteLine(line);
        }

        error.WriteLine("--- Keynova log (last lines) ---");
        foreach (var line in LogTail(logs, TailLines))
        {
            error.WriteLine(line);
        }

        error.WriteLine("---");
    }

    private static Process Start(string fileName, string[] prefix, string home, string[] arguments, OutputTail console, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            // Kept away from this tool's own output, which the parent parses.
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in prefix.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["KEYNOVA_HOME"] = home;
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }
        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + fileName);
        process.OutputDataReceived += (_, e) => console.Add(e.Data);
        process.ErrorDataReceived += (_, e) => console.Add(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }
}

/// <summary>Keeps the last lines written to it (thread-safe; for output read on other threads).</summary>
internal sealed class OutputTail(int capacity)
{
    private readonly Queue<string> _lines = new();

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return [.. _lines];
            }
        }
    }

    public void Add(string? line)
    {
        if (line is null || capacity <= 0)
        {
            return;
        }

        lock (_lines)
        {
            _lines.Enqueue(line);
            while (_lines.Count > capacity)
            {
                _lines.Dequeue();
            }
        }
    }
}
