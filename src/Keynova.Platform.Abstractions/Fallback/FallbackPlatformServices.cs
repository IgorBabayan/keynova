using Keynova.Domain.Applications;
using Keynova.Domain.Input;

namespace Keynova.Platform.Abstractions.Fallback;

// Used on operating systems whose native integration is not implemented yet.
// They report the gap honestly instead of pretending to work.

public sealed class FallbackDiscoveryService : IApplicationDiscoveryService
{
    public event EventHandler? ApplicationsChanged
    {
        add { }
        remove { }
    }

    public Task<IReadOnlyList<AppEntry>> DiscoverAsync(IReadOnlyList<string> additionalDirectories, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AppEntry>>([]);
}

public sealed class FallbackLauncher : IApplicationLauncher
{
    private static readonly string Message =
        $"Launching applications is not implemented on {FallbackCapabilityService.CurrentPlatformName} yet.";

    public bool CanElevate(AppEntry entry) => false;

    public bool CanRevealLocation(AppEntry entry) => false;

    public Task<LaunchResult> LaunchAsync(AppEntry entry, bool elevated, CancellationToken cancellationToken) =>
        Task.FromResult(LaunchResult.Failed(Message));

    public Task<LaunchResult> RevealLocationAsync(AppEntry entry, CancellationToken cancellationToken) =>
        Task.FromResult(LaunchResult.Failed(Message));
}

public sealed class FallbackIconProvider : IApplicationIconProvider
{
    public Task<IconImage?> GetIconAsync(AppEntry entry, int size, CancellationToken cancellationToken) =>
        Task.FromResult<IconImage?>(null);
}

public sealed class FallbackHotkeyService : IGlobalHotkeyService
{
    public bool IsSupported => false;

    public HotkeyRegistration Register(string id, Shortcut shortcut, Action callback) =>
        new(id, shortcut, HotkeyRegistrationStatus.Unsupported,
            $"Global shortcuts are not implemented on {FallbackCapabilityService.CurrentPlatformName} yet.");

    public bool Unregister(string id) => false;

    public void Dispose()
    {
    }
}

public sealed class FallbackWindowActivationService : IWindowActivationService
{
    public bool IsSupported => false;

    public bool TryActivate(AppEntry entry) => false;
}

public sealed class FallbackAutoStartService : IAutoStartService
{
    public bool IsSupported => false;

    public bool IsEnabled() => false;

    public void SetEnabled(bool enabled) =>
        throw new PlatformNotSupportedException($"Launch at login is not implemented on {FallbackCapabilityService.CurrentPlatformName} yet.");
}

public sealed class FallbackWindowPlacementService : IWindowPlacementService
{
    public ScreenPoint? GetCursorPosition() => null;
}

public sealed class FallbackCapabilityService : IPlatformCapabilityService
{
    public static string CurrentPlatformName =>
        OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsWindows() ? "Windows" : "this platform";

    public string PlatformName => CurrentPlatformName;

    public IReadOnlyList<PlatformCapability> GetCapabilities() =>
    [
        new(CapabilityIds.ApplicationDiscovery, "Application discovery", CapabilityStatus.NotImplemented),
        new(CapabilityIds.ApplicationIcons, "Application icons", CapabilityStatus.NotImplemented),
        new(CapabilityIds.Elevation, "Run as administrator", CapabilityStatus.NotImplemented),
        new(CapabilityIds.GlobalHotkeys, "Global shortcuts", CapabilityStatus.NotImplemented),
        new(CapabilityIds.CursorMonitor, "Open on the cursor's monitor", CapabilityStatus.NotImplemented),
        new(CapabilityIds.WindowActivation, "Activate running applications", CapabilityStatus.NotImplemented),
        new(CapabilityIds.AutoStart, "Launch at login", CapabilityStatus.NotImplemented),
        new(CapabilityIds.Tray, "Tray icon", CapabilityStatus.Limited, "Shown where the desktop provides a tray; otherwise use the Quit Keynova command or keynova --quit."),
    ];
}
