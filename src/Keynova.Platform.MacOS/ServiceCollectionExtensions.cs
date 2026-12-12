using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using Keynova.Platform.MacOS.Native;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Keynova.Platform.MacOS;

/// <summary>What Keynova can do on this Mac, shown in Settings → Advanced.</summary>
public sealed class MacCapabilityService(Func<bool>? accessibilityTrusted = null, ISystemPowerService? power = null) : IPlatformCapabilityService
{
    public string PlatformName => "macOS";

    public IReadOnlyList<PlatformCapability> GetCapabilities()
    {
        var trusted = accessibilityTrusted?.Invoke() ?? false;
        return
        [
            new(CapabilityIds.ApplicationDiscovery, "Application discovery", CapabilityStatus.Available, "Applications folders, including iOS apps on Apple silicon"),
            new(CapabilityIds.ApplicationIcons, "Application icons", CapabilityStatus.Available, ".icns, or the icon Finder shows"),
            new(CapabilityIds.Elevation, "Run as administrator", CapabilityStatus.Unavailable, "Mac apps don't run as administrator; they ask for your password when they need to."),
            new(CapabilityIds.GlobalHotkeys, "Global shortcuts", CapabilityStatus.Available, "Carbon hot keys; no permission needed"),
            new(CapabilityIds.CursorMonitor, "Open on the cursor's monitor", CapabilityStatus.Available),
            new(CapabilityIds.WindowActivation, "Activate running applications", CapabilityStatus.Available, "macOS brings a running app forward when it's opened"),
            new(CapabilityIds.WindowSwitcher, "Switch between open windows", CapabilityStatus.NotImplemented),
            new(CapabilityIds.Processes, "Quit and force quit apps", CapabilityStatus.NotImplemented),
            new(CapabilityIds.AutoStart, "Launch at login", CapabilityStatus.Available, "LaunchAgent in ~/Library/LaunchAgents"),
            new(CapabilityIds.Tray, "Tray icon", CapabilityStatus.Available, "Menu bar"),
            new(CapabilityIds.OpenFiles, "Open files, folders and links", CapabilityStatus.Available, "Launch Services"),
            new(CapabilityIds.Power, "Lock, sleep, restart and shut down",
                power?.IsSupported(PowerAction.ShutDown) == true ? CapabilityStatus.Limited : CapabilityStatus.Unavailable,
                "Sign out, restart and shut down ask for Automation permission the first time"),
            new(CapabilityIds.ClipboardHistory, "Clipboard history", CapabilityStatus.Available, "Skips content password managers mark as concealed"),
            new(CapabilityIds.Paste, "Paste into the previous app", trusted ? CapabilityStatus.Available : CapabilityStatus.Limited,
                trusted ? "Accessibility permission granted" : "Needs Accessibility permission (System Settings → Privacy & Security)"),
            new(CapabilityIds.AlertSound, "Sound for timers and reminders", CapabilityStatus.Available, "The alert sound chosen in System Settings → Sound"),
        ];
    }
}

public static class ServiceCollectionExtensions
{
    [SupportedOSPlatform("macos")]
    public static IServiceCollection AddKeynovaMacPlatform(this IServiceCollection services)
    {
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IApplicationDiscoveryService>(sp => new MacApplicationDiscoveryService(sp.GetService<ILogger<MacApplicationDiscoveryService>>()));
        services.AddSingleton<IShellService, ShellService>();
        services.AddSingleton<IApplicationLauncher>(sp => new MacApplicationLauncher(
            sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IShellService>(), sp.GetService<ILogger<MacApplicationLauncher>>()));
        services.AddSingleton<IApplicationIconProvider>(sp => new MacIconProvider(sp.GetService<ILogger<MacIconProvider>>()));
        services.AddSingleton<IGlobalHotkeyService>(sp => new MacHotkeyService(sp.GetService<ILogger<MacHotkeyService>>()));
        services.AddSingleton<IWindowPlacementService, MacWindowPlacementService>();
        services.AddSingleton<IWindowActivationService, MacWindowActivationService>();
        services.AddSingleton<IWindowSwitcherService, Keynova.Platform.Abstractions.Fallback.FallbackWindowSwitcherService>();
        services.AddSingleton<IProcessService, Keynova.Platform.Abstractions.Fallback.FallbackProcessService>();
        services.AddSingleton<IAutoStartService>(_ => new MacAutoStartService(
            MacAutoStartService.BuildCommand(Environment.ProcessPath ?? "keynova", System.Reflection.Assembly.GetEntryAssembly()?.Location)));
        services.AddSingleton<ISystemPowerService>(sp => new MacPowerService(sp.GetRequiredService<IProcessRunner>(), sp.GetService<ILogger<MacPowerService>>()));
        services.AddSingleton<IClipboardMonitor>(sp => new MacClipboardMonitor(sp.GetService<ILogger<MacClipboardMonitor>>()));
        services.AddSingleton<IPasteService, MacPasteService>();
        services.AddSingleton<IAlertSoundService>(sp => new MacAlertSoundService(sp.GetService<ILogger<MacAlertSoundService>>()));
        services.AddSingleton<ISecretStore, MacSecretStore>();
        services.AddSingleton<ISystemPreferences>(_ => new MacSystemPreferences());
        services.AddSingleton<ISystemInfoService, MacSystemInfoService>();
        services.AddSingleton<ISystemSettingsService, MacSystemSettings>();
        services.AddSingleton<IPlatformCapabilityService>(sp => new MacCapabilityService(() => MacPasteService.IsTrusted, sp.GetRequiredService<ISystemPowerService>()));
        return services;
    }
}
