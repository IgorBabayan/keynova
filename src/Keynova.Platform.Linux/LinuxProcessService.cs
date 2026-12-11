using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;

namespace Keynova.Platform.Linux;

/// <summary>
/// The signed-in user's processes, read from /proc. Quit sends SIGTERM (what closing an app or "kill" does), Force
/// Quit SIGKILL. Other users' processes are never listed, so nothing here needs or asks for root.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed partial class LinuxProcessService : IProcessService
{
    private const int SigKill = 9;
    private const int SigTerm = 15;
    private const int NotPermitted = 1; // EPERM

    /// <summary>Processes the desktop session can't do without; they are never listed.</summary>
    internal static readonly HashSet<string> Protected = new(StringComparer.Ordinal)
    {
        "systemd", "(sd-pam)", "dbus-daemon", "dbus-broker", "dbus-broker-launch", "gnome-shell", "gnome-session-binary",
        "gnome-session-ctl", "gnome-session-service", "Xorg", "Xwayland", "kwin_x11", "kwin_wayland", "kwin_wayland_wrapper",
        "ksmserver", "startplasma-x11", "startplasma-wayland", "plasma_session", "xfce4-session", "xfwm4", "cinnamon",
        "cinnamon-session", "mutter", "gdm-x-session", "gdm-wayland-session", "lxqt-session", "mate-session", "sway", "Hyprland",
    };

    private readonly string _proc;

    public LinuxProcessService()
        : this("/proc")
    {
    }

    /// <param name="proc">The proc file system; a folder of fake entries in tests.</param>
    internal LinuxProcessService(string proc) => _proc = proc;

    public bool IsSupported => true;

    public IReadOnlyList<RunningProcess> GetProcesses()
    {
        if (ReadStatus(Path.Combine(_proc, "self", "status")) is not { Uid: { } uid })
        {
            return [];
        }

        var own = Environment.ProcessId;
        var result = new List<RunningProcess>();
        foreach (var directory in Directory.EnumerateDirectories(_proc))
        {
            if (!int.TryParse(Path.GetFileName(directory.AsSpan()), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid == own)
            {
                continue;
            }

            // Kernel threads have no memory of their own (no VmRSS); zombies are already over.
            if (ReadStatus(Path.Combine(directory, "status")) is not { Uid: var owner, RssKb: { } rss, State: not 'Z' } status || owner != uid)
            {
                continue;
            }

            var path = ExecutablePath(directory);
            var name = path is null ? status.Name : Path.GetFileName(path);
            if (string.IsNullOrEmpty(name) || Protected.Contains(name) || (status.Name is { } comm && Protected.Contains(comm)))
            {
                continue;
            }

            result.Add(new RunningProcess(pid, name, path, rss * 1024));
        }

        return result;
    }

    public LaunchResult Quit(IReadOnlyList<RunningProcess> processes, string name, bool force)
    {
        var signalled = new List<int>();
        var denied = false;
        foreach (var process in processes)
        {
            if (!StillSame(process))
            {
                continue; // Gone, or the id now belongs to another program.
            }

            if (Signal(process.Id, force ? SigKill : SigTerm) == 0)
            {
                signalled.Add(process.Id);
            }
            else
            {
                var error = Marshal.GetLastPInvokeError();
                denied |= error == NotPermitted;
            }
        }

        if (denied)
        {
            return LaunchResult.Failed($"{name} couldn't be ended: it belongs to another user.");
        }

        if (force && !WaitForExit(signalled, ProcessControl.ExitWait))
        {
            return LaunchResult.Failed($"{name} is still ending. Try again in a moment.");
        }

        return LaunchResult.Success;
    }

    internal readonly record struct ProcStatus(string? Name, int? Uid, long? RssKb, char State);

    /// <summary>Reads the fields Keynova uses from /proc/&lt;pid&gt;/status: Name, State, Uid (real) and VmRSS (kB).</summary>
    internal static ProcStatus ParseStatus(string text)
    {
        string? name = null;
        int? uid = null;
        long? rss = null;
        var state = '?';
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var key = line[..colon];
            var value = line[(colon + 1)..].Trim();
            if (key.SequenceEqual("Name"))
            {
                name = value.ToString();
            }
            else if (key.SequenceEqual("State") && value.Length > 0)
            {
                state = value[0];
            }
            else if (key.SequenceEqual("Uid"))
            {
                var end = value.IndexOfAny(' ', '\t');
                uid = int.TryParse(end < 0 ? value : value[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var u) ? u : null;
            }
            else if (key.SequenceEqual("VmRSS"))
            {
                var end = value.IndexOf(' ');
                rss = long.TryParse(end < 0 ? value : value[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var r) ? r : null;
            }
        }

        return new ProcStatus(name, uid, rss, state);
    }

    private static ProcStatus? ReadStatus(string path)
    {
        try
        {
            return ParseStatus(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // The process ended while listing.
        }
    }

    private static string? ExecutablePath(string directory)
    {
        try
        {
            return File.ResolveLinkTarget(Path.Combine(directory, "exe"), returnFinalTarget: false)?.FullName is { } target
                   && !target.EndsWith(" (deleted)", StringComparison.Ordinal) ? target : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The id still names the same program: process ids are reused.</summary>
    private bool StillSame(RunningProcess process)
    {
        var directory = Path.Combine(_proc, process.Id.ToString(CultureInfo.InvariantCulture));
        if (ReadStatus(Path.Combine(directory, "status")) is not { State: not 'Z' } status)
        {
            return false;
        }

        return process.ExecutablePath is { } path
            ? string.Equals(ExecutablePath(directory), path, StringComparison.Ordinal)
            : string.Equals(status.Name, process.Name, StringComparison.Ordinal);
    }

    private bool WaitForExit(List<int> ids, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            var running = ids.Any(id => ReadStatus(Path.Combine(_proc, id.ToString(CultureInfo.InvariantCulture), "status")) is { State: not 'Z' });
            if (!running)
            {
                return true;
            }

            if (Environment.TickCount64 >= deadline)
            {
                return false;
            }

            Thread.Sleep(25);
        }
    }

    [LibraryImport("libc.so.6", EntryPoint = "kill", SetLastError = true)]
    private static partial int Signal(int pid, int signal);
}
