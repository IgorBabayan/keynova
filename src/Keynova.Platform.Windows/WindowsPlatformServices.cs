using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsWindowPlacementService : IWindowPlacementService
{
    public ScreenPoint? GetCursorPosition() =>
        NativeMethods.GetCursorPos(out var point) ? new ScreenPoint(point.X, point.Y) : null;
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
        new(CapabilityIds.GlobalHotkeys, "Global shortcuts", CapabilityStatus.Available, "RegisterHotKey"),
        new(CapabilityIds.CursorMonitor, "Open on the cursor's monitor", CapabilityStatus.Available),
        new(CapabilityIds.WindowActivation, "Activate running applications", CapabilityStatus.Available),
        new(CapabilityIds.AutoStart, "Launch at login", CapabilityStatus.Available, "Per-user Run key; respects Task Manager's startup setting"),
        new(CapabilityIds.Tray, "Tray icon", CapabilityStatus.Available, "Notification area"),
        new(CapabilityIds.OpenFiles, "Open files, folders and links", CapabilityStatus.Available, "ShellExecute"),
        new(CapabilityIds.Power, "Lock, sleep, restart and shut down", CapabilityStatus.Available, "Apps are never force-closed"),
        new(CapabilityIds.ClipboardHistory, "Clipboard history", CapabilityStatus.Available, "Text only; skips content password managers mark as private"),
        new(CapabilityIds.Paste, "Paste into the previous app", CapabilityStatus.Available, "Ctrl+V once the app is back in front; not into apps running as administrator"),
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
        services.AddSingleton<IWindowActivationService, WindowsWindowActivationService>();
        services.AddSingleton<IStartupRegistry, WindowsStartupRegistry>();
        services.AddSingleton<IAutoStartService>(sp => new WindowsAutoStartService(
            sp.GetRequiredService<IStartupRegistry>(),
            WindowsAutoStartService.BuildCommand(Environment.ProcessPath ?? "keynova.exe", System.Reflection.Assembly.GetEntryAssembly()?.Location)));
        services.AddSingleton<IShellService, ShellService>();
        services.AddSingleton<ISystemPowerService, WindowsPowerService>();
        services.AddSingleton<IClipboardMonitor, WindowsClipboardMonitor>();
        services.AddSingleton<IPasteService, WindowsPasteService>();
        services.AddSingleton<ISystemInfoService, WindowsSystemInfoService>();
        services.AddSingleton<IPlatformCapabilityService, WindowsCapabilityService>();
        return services;
    }
}
