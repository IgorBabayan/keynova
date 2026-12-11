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

    /// <summary>The command that starts Keynova from <paramref name="directory"/>: "dotnet keynova.dll" or its app host.</summary>
    public static (string FileName, string[] Prefix) AppCommand(string? processPath, string directory, bool windows) =>
        processPath is null || Cli.IsDotnet(processPath)
            ? (processPath ?? "dotnet", [Path.Combine(directory, "keynova.dll")])
            : (Path.Combine(directory, windows ? "keynova.exe" : "keynova"), []);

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

    public static int Run(string home, TextWriter output, TextWriter error)
    {
        var logs = Path.Combine(home, "logs");
        var before = ReadyTimes(logs).Count;
        var (fileName, prefix) = AppCommand(Environment.ProcessPath, AppContext.BaseDirectory, OperatingSystem.IsWindows());

        using var app = Start(fileName, prefix, home, []);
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
                error.WriteLine($"Keynova exited with code {app.ExitCode} before it was ready.");
                return Cli.ExitFailed;
            }

            Thread.Sleep(100);
        }

        Quit(app, fileName, prefix, home);
        if (ready is not { } milliseconds)
        {
            error.WriteLine($"Keynova did not report ready within {ReadyTimeout.TotalSeconds:F0} s (log: {logs}).");
            return Cli.ExitFailed;
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ready.ms={milliseconds:R}"));
        return Cli.ExitOk;
    }

    private static void Quit(Process app, string fileName, string[] prefix, string home)
    {
        try
        {
            using var quit = Start(fileName, prefix, home, ["--quit"]);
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

    private static Process Start(string fileName, string[] prefix, string home, string[] arguments)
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
        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + fileName);
        process.OutputDataReceived += static (_, _) => { };
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }
}
