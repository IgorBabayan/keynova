using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using static Keynova.Platform.Windows.Native.NativeMethods;

namespace Keynova.Platform.Windows;

/// <summary>Lists the windows the taskbar shows, most recently used first, and switches to or closes one.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsWindowSwitcherService : IWindowSwitcherService
{
    /// <summary>Longest title read; longer ones are cut (titles that long are never readable in a row anyway).</summary>
    internal const int MaxTitleLength = 512;

    public bool IsSupported => true;

    public IReadOnlyList<OpenWindow> GetWindows()
    {
        var own = (uint)Environment.ProcessId;
        var result = new List<OpenWindow>();
        var title = stackalloc char[MaxTitleLength + 1];
        foreach (var (window, pid) in WindowsWindowActivationService.EnumerateWindows(skipProcess: own))
        {
            if (!WindowMatcher.IsSwitchable(window))
            {
                continue;
            }

            var length = GetWindowTextW(window.Handle, title, MaxTitleLength + 1);
            if (length <= 0)
            {
                continue;
            }

            var text = new string(title, 0, length).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            result.Add(new OpenWindow(window.Handle, text, (int)pid, window.ProcessPath, ApplicationNameFor(window.ProcessPath), IsIconic(window.Handle)));
        }

        return result;
    }

    public bool Activate(OpenWindow window) => WindowsWindowActivationService.BringToFront(window.Handle);

    public bool Close(OpenWindow window) => IsWindow(window.Handle) && PostMessageW(window.Handle, WM_CLOSE, 0, 0);

    /// <summary>
    /// A short program name for the row ("notepad" for C:\Windows\notepad.exe). Store apps all run in
    /// ApplicationFrameHost, whose name says nothing about the app, so they get none and the title speaks for itself.
    /// </summary>
    public static string? ApplicationNameFor(string? processPath)
    {
        if (string.IsNullOrEmpty(processPath))
        {
            return null;
        }

        // Split on both separators so the name is the same wherever this runs (tests run on every OS).
        var name = processPath.AsSpan(processPath.LastIndexOfAny(['\\', '/']) + 1);
        var dot = name.LastIndexOf('.');
        if (dot > 0)
        {
            name = name[..dot];
        }

        return name.IsEmpty || name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ? null : name.ToString();
    }
}
