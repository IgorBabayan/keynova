using Keynova.Domain.Applications;
using Keynova.Domain.Input;

namespace Keynova.Platform.Abstractions;

/// <summary>Finds installed applications.</summary>
public interface IApplicationDiscoveryService
{
    /// <summary>Raised (on any thread, already debounced) when installed applications may have changed.</summary>
    event EventHandler? ApplicationsChanged;

    Task<IReadOnlyList<AppEntry>> DiscoverAsync(IReadOnlyList<string> additionalDirectories, CancellationToken cancellationToken);
}

public enum LaunchStatus
{
    Success,
    /// <summary>The user dismissed an elevation or confirmation prompt.</summary>
    Cancelled,
    Failed,
}

public readonly record struct LaunchResult(LaunchStatus Status, string? Error = null)
{
    public static LaunchResult Success { get; } = new(LaunchStatus.Success);

    public static LaunchResult Cancelled { get; } = new(LaunchStatus.Cancelled);

    public static LaunchResult Failed(string error) => new(LaunchStatus.Failed, error);
}

/// <summary>Launches applications through the platform's intended mechanism.</summary>
public interface IApplicationLauncher
{
    /// <summary>Whether <paramref name="entry"/> can be started with administrator privileges.</summary>
    bool CanElevate(AppEntry entry);

    /// <summary>Whether the location of <paramref name="entry"/> can be shown in the file manager.</summary>
    bool CanRevealLocation(AppEntry entry);

    Task<LaunchResult> LaunchAsync(AppEntry entry, bool elevated, CancellationToken cancellationToken);

    Task<LaunchResult> RevealLocationAsync(AppEntry entry, CancellationToken cancellationToken);
}

/// <summary>Straight (unpremultiplied) BGRA8888 pixels.</summary>
public sealed record IconImage(int Width, int Height, byte[] Pixels);

public interface IApplicationIconProvider
{
    /// <summary>Returns the icon closest to <paramref name="size"/> pixels, or null when none is available.</summary>
    Task<IconImage?> GetIconAsync(AppEntry entry, int size, CancellationToken cancellationToken);
}

public enum HotkeyRegistrationStatus
{
    Registered,
    /// <summary>Another application or the OS already owns the combination.</summary>
    Conflict,
    Invalid,
    Unsupported,
    Failed,
}

public sealed record HotkeyRegistration(string Id, Shortcut Shortcut, HotkeyRegistrationStatus Status, string? Error = null)
{
    public bool IsRegistered => Status == HotkeyRegistrationStatus.Registered;
}

/// <summary>System-wide shortcuts. Only the registered combinations are observed; no other input is read.</summary>
public interface IGlobalHotkeyService : IDisposable
{
    bool IsSupported { get; }

    /// <summary>Registers (or replaces) the shortcut identified by <paramref name="id"/>. The callback runs on a background thread.</summary>
    HotkeyRegistration Register(string id, Shortcut shortcut, Action callback);

    bool Unregister(string id);
}

/// <summary>Brings an already running application's window to the front.</summary>
public interface IWindowActivationService
{
    bool IsSupported { get; }

    /// <summary>Activates a top-level window of <paramref name="entry"/>; false when none is running or it cannot be activated.</summary>
    bool TryActivate(AppEntry entry);
}

/// <summary>Starts Keynova when the user signs in. The OS registration is the source of truth.</summary>
public interface IAutoStartService
{
    bool IsSupported { get; }

    bool IsEnabled();

    /// <summary>Registers or removes the per-user login item. Never requires administrator rights.</summary>
    void SetEnabled(bool enabled);
}

public readonly record struct ScreenPoint(int X, int Y);

public interface IWindowPlacementService
{
    /// <summary>The mouse cursor position in physical screen pixels, when the platform exposes it.</summary>
    ScreenPoint? GetCursorPosition();
}

public interface IClipboardService
{
    Task SetTextAsync(string text, CancellationToken cancellationToken);
}

public enum CapabilityStatus
{
    Available,
    /// <summary>Works with limitations described in <see cref="PlatformCapability.Detail"/>.</summary>
    Limited,
    /// <summary>The platform supports it but Keynova does not implement it yet.</summary>
    NotImplemented,
    /// <summary>The platform or environment does not allow it.</summary>
    Unavailable,
}

public sealed record PlatformCapability(string Id, string Name, CapabilityStatus Status, string? Detail = null);

public static class CapabilityIds
{
    public const string ApplicationDiscovery = "applications.discovery";
    public const string StoreApplications = "applications.store";
    public const string ApplicationIcons = "applications.icons";
    public const string Elevation = "applications.elevation";
    public const string GlobalHotkeys = "input.global-hotkeys";
    public const string CursorMonitor = "window.cursor-monitor";
    public const string WindowActivation = "window.activation";
    public const string AutoStart = "system.autostart";
    public const string Tray = "system.tray";
}

public interface IPlatformCapabilityService
{
    string PlatformName { get; }

    IReadOnlyList<PlatformCapability> GetCapabilities();
}
