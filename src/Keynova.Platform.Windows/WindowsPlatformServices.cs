using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsWindowPlacementService : IWindowPlacementService
{
    public ScreenPoint? GetCursorPosition() =>
        NativeMethods.GetCursorPos(out var point) ? new ScreenPoint(point.X, point.Y) : null;

    /// <summary>The window in front, unless it is Keynova's own.</summary>
    public ScreenPoint? GetActiveWindowCenter()
    {
        var window = InputNative.GetForegroundWindow();
        if (window == 0
            || NativeMethods.GetWindowThreadProcessId(window, out var process) == 0
            || process == (uint)Environment.ProcessId
            || !WindowNative.GetWindowRect(window, out var rect))
        {
            return null;
        }

        return new ScreenPoint(rect.Left + ((rect.Right - rect.Left) / 2), rect.Top + ((rect.Bottom - rect.Top) / 2));
    }

    /// <summary>
    /// Asks Windows each time. Avalonia looks monitors up in a list it keeps, which can miss the current monitor after
    /// the displays changed (a game switching mode, a monitor waking up).
    /// </summary>
    public MonitorArea? GetMonitorArea(ScreenPoint? point)
    {
        var at = point is { } p ? new NativeMethods.POINT { X = p.X, Y = p.Y } : default;
        var monitor = WindowNative.MonitorFromPoint(at, point is null ? WindowNative.MONITOR_DEFAULTTOPRIMARY : WindowNative.MONITOR_DEFAULTTONEAREST);
        var info = new WindowNative.MONITORINFO { cbSize = (uint)sizeof(WindowNative.MONITORINFO) };
        if (monitor == 0 || !WindowNative.GetMonitorInfo(monitor, ref info))
        {
            return null;
        }

        var dpi = WindowNative.GetDpiForMonitor(monitor, WindowNative.MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 ? dpiX : 0;
        return ToMonitorArea(info.rcWork, dpi);
    }

    /// <summary>Null for an empty area (a monitor that is going away); an unknown DPI counts as 100 %.</summary>
    internal static MonitorArea? ToMonitorArea(WindowNative.RECT work, uint dpi) =>
        work.Right <= work.Left || work.Bottom <= work.Top
            ? null
            : new MonitorArea(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top, dpi == 0 ? 1 : dpi / 96.0);
}

[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsSystemPreferences : ISystemPreferences
{
    /// <summary>"Animation effects" in Settings → Accessibility → Visual effects; read each time so changes apply at once.</summary>
    public bool PrefersReducedMotion
    {
        get
        {
            int enabled = 1;
            return WindowNative.SystemParametersInfo(WindowNative.SPI_GETCLIENTAREAANIMATION, 0, &enabled, 0) && enabled == 0;
        }
    }

    /// <summary>A contrast theme is on (Settings → Accessibility → Contrast themes).</summary>
    public bool PrefersHighContrast
    {
        get
        {
            var info = new HighContrast { Size = (uint)sizeof(HighContrast) };
            return WindowNative.SystemParametersInfo(SpiGetHighContrast, info.Size, &info, 0) && (info.Flags & HighContrastOn) != 0;
        }
    }

    /// <summary>The contrast theme's own colours, so Keynova looks like the rest of the system.</summary>
    public HighContrastPalette? HighContrastColors => PrefersHighContrast
        ? new HighContrastPalette(
            ToArgb(GetSysColor(ColorWindow)),
            ToArgb(GetSysColor(ColorWindowText)),
            ToArgb(GetSysColor(ColorHighlight)),
            ToArgb(GetSysColor(ColorHighlightText)),
            ToArgb(GetSysColor(ColorGrayText)),
            ToArgb(GetSysColor(ColorHotLight)))
        : null;

    /// <summary>COLORREF is 0x00BBGGRR.</summary>
    public static uint ToArgb(uint colorRef) =>
        0xFF000000u | ((colorRef & 0xFF) << 16) | (colorRef & 0xFF00) | ((colorRef >> 16) & 0xFF);

    private const uint SpiGetHighContrast = 0x0042;
    private const uint HighContrastOn = 0x1;
    private const int ColorWindow = 5;
    private const int ColorWindowText = 8;
    private const int ColorHighlight = 13;
    private const int ColorHighlightText = 14;
    private const int ColorGrayText = 17;
    private const int ColorHotLight = 26;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct HighContrast
    {
        public uint Size;
        public uint Flags;
        public nint DefaultScheme;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsCapabilityService : IPlatformCapabilityService
{
    public string PlatformName => "Windows";

    public IReadOnlyList<PlatformCapability> GetCapabilities() =>
    [
        new(CapabilityIds.ApplicationDiscovery, "Application discovery", CapabilityStatus.Available, "Start Menu shortcuts and configured folders"),
        new(CapabilityIds.StoreApplications, "Microsoft Store apps", CapabilityStatus.Available, "Packaged apps from the shell's Applications folder"),
        new(CapabilityIds.ApplicationIcons, "Application icons", CapabilityStatus.Available),
        new(CapabilityIds.Elevation, "Run as administrator", CapabilityStatus.Available, "Uses the User Account Control prompt"),
        new(CapabilityIds.GlobalHotkeys, "Global shortcuts", CapabilityStatus.Available, "RegisterHotKey; keyboard hook for Win shortcuts, in apps running as administrator only with the helper turned on"),
        new(CapabilityIds.CursorMonitor, "Open on the cursor's monitor", CapabilityStatus.Available),
        new(CapabilityIds.WindowActivation, "Activate running applications", CapabilityStatus.Available),
        new(CapabilityIds.WindowSwitcher, "Switch between open windows", CapabilityStatus.Available, "Windows a taskbar shows; not windows of apps running as administrator"),
        new(CapabilityIds.AutoStart, "Launch at login", CapabilityStatus.Available, "Per-user Run key; respects Task Manager's startup setting"),
        new(CapabilityIds.Tray, "Tray icon", CapabilityStatus.Available, "Notification area"),
        new(CapabilityIds.OpenFiles, "Open files, folders and links", CapabilityStatus.Available, "ShellExecute"),
        new(CapabilityIds.Power, "Lock, sleep, restart and shut down", CapabilityStatus.Available, "Apps are never force-closed"),
        new(CapabilityIds.Processes, "Quit and force quit apps", CapabilityStatus.Available, "Quit closes the app's windows; not apps running as administrator"),
        new(CapabilityIds.ClipboardHistory, "Clipboard history", CapabilityStatus.Available, "Text only; skips content password managers mark as private"),
        new(CapabilityIds.Paste, "Paste into the previous app", CapabilityStatus.Available, "Ctrl+V once the app is back in front; not into apps running as administrator"),
        new(CapabilityIds.AlertSound, "Sound for timers and reminders", CapabilityStatus.Available, "The Notification sound of your Windows sound scheme"),
    ];
}

public static class ServiceCollectionExtensions
{
    [SupportedOSPlatform("windows")]
    public static IServiceCollection AddKeynovaWindowsPlatform(this IServiceCollection services)
    {
        services.AddSingleton<IApplicationDiscoveryService, WindowsApplicationDiscoveryService>();
        services.AddSingleton<IApplicationLauncher, WindowsApplicationLauncher>();
        services.AddSingleton<IApplicationIconProvider, WindowsIconProvider>();
        services.AddSingleton<IGlobalHotkeyService, WindowsGlobalHotkeyService>();
        services.AddSingleton<IWindowPlacementService, WindowsWindowPlacementService>();
        services.AddSingleton<ISystemPreferences, WindowsSystemPreferences>();
        services.AddSingleton<IWindowActivationService, WindowsWindowActivationService>();
        services.AddSingleton<IWindowSwitcherService, WindowsWindowSwitcherService>();
        services.AddSingleton<IProcessService, WindowsProcessService>();
        services.AddSingleton<IStartupRegistry, WindowsStartupRegistry>();
        services.AddSingleton<IAutoStartService>(sp => new WindowsAutoStartService(
            sp.GetRequiredService<IStartupRegistry>(),
            WindowsAutoStartService.BuildCommand(Environment.ProcessPath ?? "keynova.exe", Keynova.Platform.Abstractions.ProgramAssembly.FilePath)));
        services.AddSingleton<IAdminShortcutService, WindowsAdminShortcutService>();
        services.AddSingleton<IShellService, ShellService>();
        services.AddSingleton<ISystemPowerService, WindowsPowerService>();
        services.AddSingleton<IClipboardMonitor, WindowsClipboardMonitor>();
        services.AddSingleton<IPasteService, WindowsPasteService>();
        services.AddSingleton<IAlertSoundService>(sp => new WindowsAlertSoundService(sp.GetService<Microsoft.Extensions.Logging.ILogger<WindowsAlertSoundService>>()));
        services.AddSingleton<ISecretStore, WindowsSecretStore>();
        services.AddSingleton<ISystemInfoService, WindowsSystemInfoService>();
        services.AddSingleton<ISystemSettingsService, WindowsSystemSettings>();
        services.AddSingleton<IPlatformCapabilityService, WindowsCapabilityService>();
        return services;
    }
}
