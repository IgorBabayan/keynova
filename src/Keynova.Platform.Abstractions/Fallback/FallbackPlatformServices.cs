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

public sealed class FallbackWindowSwitcherService : IWindowSwitcherService
{
    public bool IsSupported => false;

    public IReadOnlyList<OpenWindow> GetWindows() => [];

    public bool Activate(OpenWindow window) => false;

    public bool Close(OpenWindow window) => false;
}

public sealed class FallbackProcessService : IProcessService
{
    public bool IsSupported => false;

    public IReadOnlyList<RunningProcess> GetProcesses() => [];

    public LaunchResult Quit(IReadOnlyList<RunningProcess> processes, string name, bool force) =>
        LaunchResult.Failed($"Ending apps is not implemented on {FallbackCapabilityService.CurrentPlatformName} yet.");
}

public sealed class FallbackAutoStartService : IAutoStartService
{
    public bool IsSupported => false;

    public bool IsEnabled() => false;

    public void SetEnabled(bool enabled) =>
        throw new PlatformNotSupportedException($"Launch at login is not implemented on {FallbackCapabilityService.CurrentPlatformName} yet.");
}

public sealed class FallbackApplicationMenuService : IApplicationMenuService
{
    public bool IsSupported => false;

    public bool IsEnabled() => false;

    public void SetEnabled(bool enabled) =>
        throw new PlatformNotSupportedException($"An applications menu entry is only created on Linux, not on {FallbackCapabilityService.CurrentPlatformName}.");
}

public sealed class FallbackAdminShortcutService : IAdminShortcutService
{
    public bool IsSupported => false;

    public Task<LaunchResult> SetEnabledAsync(bool enabled, CancellationToken cancellationToken) =>
        Task.FromResult(LaunchResult.Failed($"Shortcuts in administrator apps are only needed on Windows, not on {FallbackCapabilityService.CurrentPlatformName}."));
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
        new(CapabilityIds.WindowSwitcher, "Switch between open windows", CapabilityStatus.NotImplemented),
        new(CapabilityIds.AutoStart, "Launch at login", CapabilityStatus.NotImplemented),
        new(CapabilityIds.Tray, "Tray icon", CapabilityStatus.Limited, "Shown where the desktop provides a tray; otherwise use the Quit Keynova command or keynova --quit."),
        new(CapabilityIds.OpenFiles, "Open files, folders and links", CapabilityStatus.Available, OperatingSystem.IsMacOS() ? "open" : "xdg-open"),
        new(CapabilityIds.Power, "Lock, sleep, restart and shut down", CapabilityStatus.NotImplemented),
        new(CapabilityIds.Processes, "Quit and force quit apps", CapabilityStatus.NotImplemented),
        new(CapabilityIds.ClipboardHistory, "Clipboard history", CapabilityStatus.NotImplemented),
        new(CapabilityIds.Paste, "Paste into the previous app", CapabilityStatus.NotImplemented),
        new(CapabilityIds.AlertSound, "Sound for timers and reminders", CapabilityStatus.NotImplemented),
    ];
}

public sealed class FallbackAlertSoundService : IAlertSoundService
{
    public bool IsSupported => false;

    public void Play()
    {
    }
}

public sealed class FallbackPowerService : ISystemPowerService
{
    public bool IsSupported(PowerAction action) => false;

    public Task<LaunchResult> ExecuteAsync(PowerAction action, CancellationToken cancellationToken) =>
        Task.FromResult(LaunchResult.Failed("System commands are not available on this platform yet."));
}

public sealed class FallbackClipboardMonitor : IClipboardMonitor
{
    public bool IsSupported => false;

    public bool IsRunning => false;

    public event EventHandler<ClipboardTextCopied>? TextCopied
    {
        add { }
        remove { }
    }

    public bool Start() => false;

    public void Stop()
    {
    }

    public void Dispose()
    {
    }
}

public sealed class FallbackPasteService : IPasteService
{
    public bool IsSupported => false;

    public Task<LaunchResult> PasteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(LaunchResult.Failed("Pasting into other apps is not available on this platform yet."));
}

public sealed class FallbackSecretStore : ISecretStore
{
    public string Name => "Credential store";

    public bool IsSupported => false;

    public Task<string?> GetAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task SetAsync(string name, string secret, CancellationToken cancellationToken) =>
        Task.FromException(new SecretStoreException("Saving secrets is not available on this platform yet."));

    public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken) => Task.FromResult(false);
}
