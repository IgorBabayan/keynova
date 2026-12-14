using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using static Keynova.Platform.Windows.Native.NativeMethods;

namespace Keynova.Platform.Windows;

/// <summary>A top-level window as seen by the activation logic.</summary>
public readonly record struct TopLevelWindow(nint Handle, string? ProcessPath, bool IsVisible, bool HasOwner, bool IsToolWindow, bool IsCloaked, bool HasTitle);

/// <summary>Chooses which window to bring forward. Pure, so it can be tested without real windows.</summary>
public static class WindowMatcher
{
    /// <param name="windows">Top-level windows in Z-order, topmost first (as EnumWindows returns them).</param>
    public static nint? Choose(IEnumerable<TopLevelWindow> windows, AppEntry entry)
    {
        if (string.IsNullOrEmpty(entry.ExecutablePath))
        {
            return null;
        }

        foreach (var window in windows)
        {
            if (IsSwitchable(window) && string.Equals(window.ProcessPath, entry.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                return window.Handle;
            }
        }

        return null;
    }

    /// <summary>Whether the taskbar (and Alt+Tab) would show <paramref name="window"/>.</summary>
    public static bool IsSwitchable(TopLevelWindow window) =>
        window is { IsVisible: true, HasOwner: false, IsToolWindow: false, IsCloaked: false, HasTitle: true };
}

/// <summary>Activates the most recently used window of a running application.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsWindowActivationService(ILogger<WindowsWindowActivationService> logger, IGlobalHotkeyService? hotkeys = null) : IWindowActivationService
{
    public bool IsSupported => true;

    /// <summary>
    /// Windows refuses Keynova the foreground while an app running as administrator is in front, so the launcher
    /// would open behind it. The administrator helper, when turned on, brings it to the front instead.
    /// </summary>
    public void FocusLauncher(nint window)
    {
        if (NeedsFocusHelp(window, Native.InputNative.GetForegroundWindow()))
        {
            (hotkeys as WindowsGlobalHotkeyService)?.RequestAdminFocus(window);
        }
    }

    /// <summary>Whether the launcher's <paramref name="window"/> is shown but another window is still in front.</summary>
    internal static bool NeedsFocusHelp(nint window, nint foreground) => window != 0 && foreground != window;

    public bool TryActivate(AppEntry entry)
    {
        if (string.IsNullOrEmpty(entry.ExecutablePath))
        {
            return false;
        }

        var handle = WindowMatcher.Choose(EnumerateWindows().Select(w => w.Window), entry);
        if (handle is not { } window)
        {
            return false;
        }

        var activated = BringToFront(window);
        if (!activated)
        {
            logger.LogDebug("Windows refused to activate {App}", entry.DisplayName);
        }

        return activated;
    }

    /// <summary>Restores <paramref name="window"/> when it is minimized and asks for it to be the foreground window.</summary>
    internal static bool BringToFront(nint window)
    {
        if (!IsWindow(window))
        {
            return false;
        }

        if (IsIconic(window))
        {
            ShowWindow(window, SW_RESTORE);
        }

        return SetForegroundWindow(window);
    }

    /// <summary>Visible top-level windows in Z-order, topmost first, with the owning process id.</summary>
    /// <param name="processPaths">Process paths already looked up, by process id; filled as new ones are read.</param>
    /// <param name="skipProcess">A process whose windows are left out without reading anything else about them.</param>
    internal static List<(TopLevelWindow Window, uint ProcessId)> EnumerateWindows(Dictionary<uint, string?>? processPaths = null, uint skipProcess = 0)
    {
        var handles = new List<nint>();
        var state = GCHandle.Alloc(handles);
        try
        {
            EnumWindows(&Collect, GCHandle.ToIntPtr(state));
        }
        finally
        {
            state.Free();
        }

        var windows = new List<(TopLevelWindow, uint)>();
        var paths = processPaths ?? [];
        foreach (var handle in handles)
        {
            if (!IsWindowVisible(handle))
            {
                continue;
            }

            GetWindowThreadProcessId(handle, out var pid);
            if (pid == skipProcess && skipProcess != 0)
            {
                continue;
            }

            if (!paths.TryGetValue(pid, out var path))
            {
                path = ProcessPath(pid);
                paths[pid] = path;
            }

            windows.Add((new TopLevelWindow(
                handle,
                path,
                IsVisible: true,
                HasOwner: GetWindow(handle, GW_OWNER) != 0,
                IsToolWindow: (GetWindowLongPtr(handle, GWL_EXSTYLE) & (nint)WS_EX_TOOLWINDOW) != 0,
                IsCloaked: IsCloaked(handle),
                HasTitle: GetWindowTextLengthW(handle) > 0), pid));
        }

        return windows;
    }

    private static bool IsCloaked(nint handle)
    {
        int cloaked = 0;
        return DwmGetWindowAttribute(handle, DWMWA_CLOAKED, &cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint handle, nint state)
    {
        ((List<nint>)GCHandle.FromIntPtr(state).Target!).Add(handle);
        return 1;
    }

    internal static string? ProcessPath(uint pid)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == 0)
        {
            return null;
        }

        try
        {
            var buffer = stackalloc char[1024];
            uint size = 1024;
            return QueryFullProcessImageName(process, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }
}
