using System.Diagnostics;
using System.Globalization;

namespace Keynova.Presentation.Services;

/// <summary>
/// The "ready" line written once the launcher can be used: its shortcut registered, its window created (and shown,
/// unless Keynova starts hidden) and the first frame processed. CI starts the app and reads it (tools/Keynova.Benchmarks).
/// </summary>
public static class StartupLog
{
    public const string ReadyTemplate = "Ready in {ElapsedMs} ms after process start";

    private const string ReadyPrefix = "Ready in ";
    private const string ReadySuffix = " ms after process start";

    /// <summary>Wall-clock time since the operating system started this process (runtime start-up included).</summary>
    public static TimeSpan SinceProcessStart()
    {
        using var process = Process.GetCurrentProcess();
        return DateTime.Now - process.StartTime;
    }

    /// <summary>Finds the milliseconds in a log line written with <see cref="ReadyTemplate"/>.</summary>
    public static bool TryParseReady(string line, out double milliseconds)
    {
        milliseconds = 0;
        var start = line.IndexOf(ReadyPrefix, StringComparison.Ordinal);
        if (start < 0)
        {
            return false;
        }

        start += ReadyPrefix.Length;
        var end = line.IndexOf(ReadySuffix, start, StringComparison.Ordinal);
        return end > start
            && double.TryParse(line.AsSpan(start, end - start), NumberStyles.Float, CultureInfo.InvariantCulture, out milliseconds)
            && milliseconds >= 0;
    }
}
