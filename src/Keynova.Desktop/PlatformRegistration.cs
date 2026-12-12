using Keynova.Platform.Abstractions;
using Keynova.Platform.Abstractions.Fallback;
using Keynova.Platform.Linux;
using Keynova.Platform.MacOS;
using Keynova.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Desktop;

internal static class PlatformRegistration
{
    /// <summary>
    /// Registers the native integration for the current OS. Platforms without one yet get fallbacks
    /// that report the missing capability instead of pretending to work.
    /// </summary>
    public static IServiceCollection AddKeynovaPlatform(this IServiceCollection services)
    {
        if (OperatingSystem.IsWindows())
        {
            return services.AddKeynovaWindowsPlatform();
        }

        if (OperatingSystem.IsLinux())
        {
            return services.AddKeynovaLinuxPlatform();
        }

        if (OperatingSystem.IsMacOS())
        {
            return services.AddKeynovaMacPlatform();
        }

        services.AddSingleton<IApplicationDiscoveryService, FallbackDiscoveryService>();
        services.AddSingleton<IApplicationLauncher, FallbackLauncher>();
        services.AddSingleton<IApplicationIconProvider, FallbackIconProvider>();
        services.AddSingleton<IGlobalHotkeyService, FallbackHotkeyService>();
        services.AddSingleton<IWindowPlacementService, FallbackWindowPlacementService>();
        services.AddSingleton<ISystemPreferences, NoSystemPreferences>();
        services.AddSingleton<IWindowActivationService, FallbackWindowActivationService>();
        services.AddSingleton<IWindowSwitcherService, FallbackWindowSwitcherService>();
        services.AddSingleton<IProcessService, FallbackProcessService>();
        services.AddSingleton<IAutoStartService, FallbackAutoStartService>();
        services.AddSingleton<IShellService, ShellService>();
        services.AddSingleton<ISystemPowerService, FallbackPowerService>();
        services.AddSingleton<IClipboardMonitor, FallbackClipboardMonitor>();
        services.AddSingleton<IPasteService, FallbackPasteService>();
        services.AddSingleton<IAlertSoundService, FallbackAlertSoundService>();
        services.AddSingleton<ISecretStore, FallbackSecretStore>();
        services.AddSingleton<ISystemInfoService, SystemInfoService>();
        services.AddSingleton<ISystemSettingsService, NoSystemSettings>();
        services.AddSingleton<IPlatformCapabilityService, FallbackCapabilityService>();
        return services;
    }
}
