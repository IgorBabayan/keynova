using System.Diagnostics;
using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using static Keynova.Platform.Windows.Native.NativeMethods;

namespace Keynova.Platform.Windows;

/// <summary>
/// The processes of the signed-in user's Windows session. Quit closes the app's taskbar windows (WM_CLOSE, as their
/// close button does); Force Quit ends the processes.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProcessService : IProcessService
{
    /// <summary>Processes the session can't do without; they are never listed.</summary>
    internal static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "fontdrvhost", "dwm", "LogonUI", "sihost", "ctfmon", "svchost", "conhost", "taskhostw", "RuntimeBroker",
        "TextInputHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "LockApp", "dllhost",
        "SecurityHealthSystray", "smartscreen", "audiodg", "WmiPrvSE", "spoolsv", "MsMpEng", "NisSrv",
    };

    public bool IsSupported => true;

    public IReadOnlyList<RunningProcess> GetProcesses()
    {
        var own = Environment.ProcessId;
        int session;
        using (var current = Process.GetCurrentProcess())
        {
            session = current.SessionId;
        }

        var result = new List<RunningProcess>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    // SessionId, name and working set come from the system's process snapshot: no handle is opened.
                    if (!IsListed(process.Id, process.SessionId, process.ProcessName, process.WorkingSet64, own, session))
                    {
                        continue;
                    }

                    result.Add(new RunningProcess(process.Id, process.ProcessName, WindowsWindowActivationService.ProcessPath((uint)process.Id), process.WorkingSet64));
                }
                catch (InvalidOperationException)
                {
                    // Exited while listing.
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Whether a process from the system's snapshot belongs in the list. A process that has ended stays in the
    /// snapshot while any program still holds a handle to it, with no memory left: it is not running anymore.
    /// </summary>
    internal static bool IsListed(int id, int sessionId, string name, long workingSet, int own, int session) =>
        id != own && sessionId == session && workingSet > 0 && !Protected.Contains(name);

    public LaunchResult Quit(IReadOnlyList<RunningProcess> processes, string name, bool force)
    {
        if (force)
        {
            return ProcessControl.Kill(processes, name);
        }

        var ids = processes.Select(p => (uint)p.Id).ToHashSet();
        var closed = 0;
        foreach (var (window, pid) in WindowsWindowActivationService.EnumerateWindows())
        {
            if (ids.Contains(pid) && WindowMatcher.IsSwitchable(window) && PostMessageW(window.Handle, WM_CLOSE, 0, 0))
            {
                closed++;
            }
        }

        return closed > 0
            ? LaunchResult.Success
            : LaunchResult.Failed($"{name} has no window to close. Use Force Quit to end it.");
    }
}
