using System.ComponentModel;
using System.Diagnostics;

namespace Keynova.Platform.Abstractions;

/// <summary>A process of the signed-in user.</summary>
/// <param name="Name">The program's name without extension ("chrome").</param>
/// <param name="ExecutablePath">The program file, when it can be read.</param>
/// <param name="MemoryBytes">Memory in use (working set / resident set).</param>
public sealed record RunningProcess(int Id, string Name, string? ExecutablePath, long MemoryBytes);

/// <summary>Lists the user's processes and ends them, politely or by force.</summary>
public interface IProcessService
{
    bool IsSupported { get; }

    /// <summary>
    /// The signed-in user's processes, without Keynova and without the ones the desktop session needs to keep running.
    /// Reads every process: call it off the UI thread.
    /// </summary>
    IReadOnlyList<RunningProcess> GetProcesses();

    /// <summary>
    /// Asks the processes to quit as their own close or quit would (the app may still ask to save), or with
    /// <paramref name="force"/> ends them at once, losing unsaved work.
    /// </summary>
    /// <param name="name">How the app is named to the user in messages.</param>
    LaunchResult Quit(IReadOnlyList<RunningProcess> processes, string name, bool force);
}

/// <summary>Shared rules for listing and ending processes.</summary>
public static class ProcessControl
{
    /// <summary>How long Force Quit waits to see a process end before saying it didn't.</summary>
    public static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Ends the processes at once. A process that already ended counts as ended; one whose id now belongs to a
    /// different program is left alone.
    /// </summary>
    public static LaunchResult Kill(IReadOnlyList<RunningProcess> processes, string name)
    {
        var denied = 0;
        var stillRunning = 0;
        foreach (var target in processes)
        {
            Process process;
            try
            {
                process = Process.GetProcessById(target.Id);
            }
            catch (ArgumentException)
            {
                continue; // Already gone.
            }

            using (process)
            {
                try
                {
                    if (!SameProgram(process, target))
                    {
                        continue;
                    }

                    process.Kill();
                    if (!process.WaitForExit(ExitWait))
                    {
                        stillRunning++;
                    }
                }
                catch (InvalidOperationException)
                {
                    // Exited between the lookup and the kill.
                }
                catch (Win32Exception)
                {
                    denied++;
                }
            }
        }

        return denied > 0
            ? LaunchResult.Failed($"{name} couldn't be ended: it runs as administrator or as another user.")
            : stillRunning > 0
                ? LaunchResult.Failed($"{name} is still ending. Try again in a moment.")
                : LaunchResult.Success;
    }

    /// <summary>Process ids are reused: only touch a process that is still the program that was listed.</summary>
    public static bool SameProgram(Process process, RunningProcess target) =>
        string.Equals(process.ProcessName, target.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The words shown for a group: "1 process" or "32 processes".</summary>
    public static string Count(int count) => count == 1 ? "1 process" : $"{count} processes";
}
