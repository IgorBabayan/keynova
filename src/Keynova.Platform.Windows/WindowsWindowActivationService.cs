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
            if (window is { IsVisible: true, HasOwner: false, IsToolWindow: false, IsCloaked: false, HasTitle: true }
                && string.Equals(window.ProcessPath, entry.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                return window.Handle;
            }
        }

        return null;
    }
}

/// <summary>Activates the most recently used window of a running application.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsWindowActivationService(ILogger<WindowsWindowActivationService> logger) : IWindowActivationService
{
    public bool IsSupported => true;

    public bool TryActivate(AppEntry entry)
    {
        if (string.IsNullOrEmpty(entry.ExecutablePath))
        {
            return false;
        }

        var handle = WindowMatcher.Choose(EnumerateWindows(), entry);
        if (handle is not { } window)
        {
            return false;
        }

        if (IsIconic(window))
        {
            ShowWindow(window, SW_RESTORE);
        }

        var activated = SetForegroundWindow(window);
        if (!activated)
        {
            logger.LogDebug("Windows refused to activate {App}", entry.DisplayName);
        }

        return activated;
    }

    private static List<TopLevelWindow> EnumerateWindows()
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

        var windows = new List<TopLevelWindow>();
        var paths = new Dictionary<uint, string?>();
        foreach (var handle in handles)
        {
            if (!IsWindowVisible(handle))
            {
                continue;
            }

            GetWindowThreadProcessId(handle, out var pid);
            if (!paths.TryGetValue(pid, out var path))
            {
                path = ProcessPath(pid);
                paths[pid] = path;
            }

            windows.Add(new TopLevelWindow(
                handle,
                path,
                IsVisible: true,
                HasOwner: GetWindow(handle, GW_OWNER) != 0,
                IsToolWindow: (GetWindowLongPtr(handle, GWL_EXSTYLE) & (nint)WS_EX_TOOLWINDOW) != 0,
                IsCloaked: IsCloaked(handle),
                HasTitle: GetWindowTextLengthW(handle) > 0));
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
