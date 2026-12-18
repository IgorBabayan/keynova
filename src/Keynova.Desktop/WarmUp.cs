using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Keynova.Desktop;

/// <summary>
/// <c>keynova --warm-up</c>, run by the Windows setup once it has replaced the program files. Windows checks every
/// new program file when it is first loaded, and Keynova loads them one after the other, so the first start after an
/// update took over a minute. This loads them all ahead of time, several at once, and exits: no settings, no window,
/// no single-instance lock. Not a user option, so it isn't part of the usage text.
/// </summary>
internal static class WarmUp
{
    public const string Option = "--warm-up";

    /// <summary>The setup waits for this process, so it must end even if a file never loads.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);

    /// <summary>The threads mostly wait for the check rather than compute, so this doesn't depend on the processor.</summary>
    private const int Threads = 8;

    internal sealed record Result(int Files, int Failed, bool Completed, TimeSpan Elapsed, IReadOnlyList<(string Name, TimeSpan Elapsed)> Slowest);

    public static bool IsRequested(IReadOnlyList<string> args) => args.Count == 1 && args[0] == Option;

    public static Result Run() => Run(FindFiles(AppContext.BaseDirectory), Load, Limit);

    /// <summary>The program files of <paramref name="directory"/>: first those only Keynova ships, which Windows is least likely to know.</summary>
    internal static IReadOnlyList<string> FindFiles(string directory) =>
        [.. Directory.EnumerateFiles(directory, "*.dll").OrderBy(Rank).ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)];

    internal static Result Run(IReadOnlyList<string> files, Action<string> load, TimeSpan limit)
    {
        var started = Stopwatch.GetTimestamp();
        var times = new TimeSpan[files.Count];
        var next = -1;
        var failed = 0;
        var threads = Math.Min(Threads, files.Count);
        // Not disposed: a thread that outlives the limit still signals it.
        var done = new CountdownEvent(Math.Max(threads, 1));
        if (threads == 0)
        {
            done.Signal();
        }

        for (var i = 0; i < threads; i++)
        {
            new Thread(() =>
            {
                int index;
                while ((index = Interlocked.Increment(ref next)) < files.Count)
                {
                    var fileStarted = Stopwatch.GetTimestamp();
                    try
                    {
                        load(files[index]);
                    }
                    catch (Exception)
                    {
                        // Best effort: if the file matters, the real start reports it.
                        Interlocked.Increment(ref failed);
                    }

                    times[index] = Stopwatch.GetElapsedTime(fileStarted);
                }

                done.Signal();
            })
            {
                IsBackground = true,
                Name = "Keynova warm-up",
            }.Start();
        }

        var completed = done.Wait(limit);
        var slowest = files.Select((file, i) => (Name: Path.GetFileName(file), Elapsed: times[i])).OrderByDescending(f => f.Elapsed).Take(5).ToList();
        return new Result(files.Count, Volatile.Read(ref failed), completed, Stopwatch.GetElapsedTime(started), slowest);
    }

    private static int Rank(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("keynova", StringComparison.OrdinalIgnoreCase) ? 0
            : name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ? 2
            : 1;
    }

    /// <summary>Loads a file the way a start does, without running any of its code.</summary>
    private static void Load(string path)
    {
        // Opening it is what the check waits on, and unlike loading it runs in parallel.
        using (var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            Span<byte> start = stackalloc byte[1];
            RandomAccess.Read(file, start, 0);
        }

        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            // The released app: Keynova itself is one program (already loaded), so every .dll is a native library.
            MapNative(path);
            return;
        }

        AssemblyName name;
        try
        {
            name = AssemblyName.GetAssemblyName(path);
        }
        catch (BadImageFormatException)
        {
            MapNative(path);
            return;
        }

        AssemblyLoadContext.Default.LoadFromAssemblyName(name);
    }

    private static void MapNative(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Keynova.Platform.Windows.WindowsProgramFiles.Map(path);
        }
    }
}
