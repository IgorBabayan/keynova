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

/// <summary>
/// System-wide shortcuts. Only the registered combinations are acted on; no other input is recorded or kept.
/// </summary>
public interface IGlobalHotkeyService : IDisposable
{
    bool IsSupported { get; }

    /// <summary>Registers (or replaces) the shortcut identified by <paramref name="id"/>. The callback runs on a background thread.</summary>
    HotkeyRegistration Register(string id, Shortcut shortcut, Action callback);

    bool Unregister(string id);

    /// <summary>
    /// While a shortcut is being recorded, takes combinations the system would otherwise handle itself before
    /// the window sees them (Win+Space switches the keyboard layout on Windows) and reports them to
    /// <paramref name="onPressed"/> on a background thread. Dispose the result to stop. Null where the window
    /// already receives every combination.
    /// </summary>
    IDisposable? CaptureSystemShortcuts(Action<Shortcut> onPressed) => null;
}

/// <summary>Brings an already running application's window to the front.</summary>
public interface IWindowActivationService
{
    bool IsSupported { get; }

    /// <summary>Activates a top-level window of <paramref name="entry"/>; false when none is running or it cannot be activated.</summary>
    bool TryActivate(AppEntry entry);

    /// <summary>
    /// Called after the launcher is shown, with its native window handle. Where the window manager's focus-stealing
    /// prevention can refuse the app's own activation request (X11), asks again as the user's action so typing
    /// goes straight to the search box; elsewhere the system already focused it.
    /// </summary>
    void FocusLauncher(nint window)
    {
    }
}

/// <summary>A top-level window of another application, as listed by the window switcher.</summary>
/// <param name="Handle">The platform's window handle (HWND on Windows, the window id on X11).</param>
/// <param name="Title">The window's title; never empty.</param>
/// <param name="ProcessId">The process that owns the window.</param>
/// <param name="ExecutablePath">The owning program, when it can be read.</param>
/// <param name="ApplicationName">A short name for the owning program (file name, X11 window class), when known.</param>
/// <param name="IsMinimized">Minimized (Windows) or hidden (X11).</param>
public sealed record OpenWindow(nint Handle, string Title, int ProcessId, string? ExecutablePath, string? ApplicationName, bool IsMinimized = false);

/// <summary>Lists the windows the user can switch to, brings one to the front or asks it to close.</summary>
public interface IWindowSwitcherService
{
    /// <summary>Cheap: never opens a connection or enumerates anything.</summary>
    bool IsSupported { get; }

    /// <summary>
    /// The windows a taskbar would show, most recently used first, without Keynova's own.
    /// Talks to the window system: call it off the UI thread.
    /// </summary>
    IReadOnlyList<OpenWindow> GetWindows();

    /// <summary>Restores the window if it is minimized and brings it to the front; false when it is gone or the system refused.</summary>
    bool Activate(OpenWindow window);

    /// <summary>Asks the window to close, as its close button does; the application may still ask to save first.</summary>
    bool Close(OpenWindow window);
}

/// <summary>Starts Keynova when the user signs in. The OS registration is the source of truth.</summary>
public interface IAutoStartService
{
    bool IsSupported { get; }

    bool IsEnabled();

    /// <summary>Registers or removes the per-user login item. Never requires administrator rights.</summary>
    void SetEnabled(bool enabled);
}

/// <summary>
/// Lists Keynova in the desktop's applications menu for the current user, for copies that weren't installed by a
/// package (an AppImage or an unpacked build). The entry on disk is the source of truth.
/// </summary>
public interface IApplicationMenuService
{
    bool IsSupported { get; }

    bool IsEnabled();

    /// <summary>Adds or removes the per-user menu entry. Never requires administrator rights.</summary>
    void SetEnabled(bool enabled);
}

/// <summary>
/// Windows hides keys typed into apps running as administrator from programs that are not, so global
/// shortcuts Keynova has to watch for itself (Win+Space) stop working while such an app is in front.
/// A small helper that Keynova starts as administrator (without a prompt, through a task set up once) watches
/// for them instead, and quits with Keynova.
/// </summary>
public interface IAdminShortcutService
{
    bool IsSupported { get; }

    /// <summary>
    /// Installs (and starts) or removes the helper. Asks for administrator permission, so it may be
    /// <see cref="LaunchStatus.Cancelled"/>.
    /// </summary>
    Task<LaunchResult> SetEnabledAsync(bool enabled, CancellationToken cancellationToken);

    /// <summary>
    /// Starts the helper set up earlier, in the background and without a prompt, when it isn't running yet.
    /// Called once Keynova is ready when the setting is on.
    /// </summary>
    void StartHelper()
    {
    }
}

public readonly record struct ScreenPoint(int X, int Y);

/// <summary>A monitor's area without taskbars, in physical pixels, and its scale factor (1.0 = 96 DPI).</summary>
public readonly record struct MonitorArea(int X, int Y, int Width, int Height, double Scaling);

public interface IWindowPlacementService
{
    /// <summary>The mouse cursor position in physical screen pixels, when the platform exposes it.</summary>
    ScreenPoint? GetCursorPosition();

    /// <summary>The centre of another application's window that is in front, in physical pixels; null when unknown.</summary>
    ScreenPoint? GetActiveWindowCenter() => null;

    /// <summary>
    /// The monitor at (or nearest to) <paramref name="point"/>, or the primary one when it is null, as the system
    /// reports it right now; null when the platform leaves this to the UI framework.
    /// </summary>
    MonitorArea? GetMonitorArea(ScreenPoint? point) => null;
}

/// <summary>User preferences the operating system exposes to applications.</summary>
public interface ISystemPreferences
{
    /// <summary>True when the user turned animations off system-wide (Windows: "Animation effects").</summary>
    bool PrefersReducedMotion { get; }

    /// <summary>The system asks for high contrast (Windows contrast themes, GNOME high contrast).</summary>
    bool PrefersHighContrast => false;

    /// <summary>The colours the user chose for high contrast, where the system has them (Windows); otherwise null.</summary>
    HighContrastPalette? HighContrastColors => null;
}

/// <summary>High-contrast colours as 0xAARRGGBB; Keynova maps its tokens onto them.</summary>
/// <param name="Background">Window background.</param>
/// <param name="Text">Window text, also used for borders.</param>
/// <param name="Highlight">Selection and focus.</param>
/// <param name="HighlightText">Text on a highlight.</param>
/// <param name="Disabled">Disabled and secondary text.</param>
/// <param name="Link">Links and accents.</param>
public sealed record HighContrastPalette(uint Background, uint Text, uint Highlight, uint HighlightText, uint Disabled, uint Link);

/// <summary>
/// Plays the operating system's own alert sound when a timer or reminder is due, so it follows the user's sound
/// scheme, volume and mute.
/// </summary>
public interface IAlertSoundService
{
    bool IsSupported { get; }

    /// <summary>Starts the sound and returns at once without waiting for it to finish. Never throws.</summary>
    void Play();
}

public sealed class NoSystemPreferences : ISystemPreferences
{
    public bool PrefersReducedMotion => false;
}

public interface IClipboardService
{
    Task SetTextAsync(string text, CancellationToken cancellationToken);

    /// <summary>The clipboard's text, or null when it holds none (or can't be read here).</summary>
    Task<string?> GetTextAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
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
    public const string WindowSwitcher = "window.switcher";
    public const string AutoStart = "system.autostart";
    public const string Tray = "system.tray";
    public const string OpenFiles = "system.open-files";
    public const string Power = "system.power";
    public const string Processes = "system.processes";
    public const string ClipboardHistory = "system.clipboard-history";
    public const string Paste = "input.paste";
    public const string AlertSound = "system.alert-sound";
}

public interface IPlatformCapabilityService
{
    string PlatformName { get; }

    IReadOnlyList<PlatformCapability> GetCapabilities();
}

/// <summary>Opens URLs, files and folders with the user's default applications.</summary>
public interface IShellService
{
    /// <summary>Opens <paramref name="url"/> in the default handler. Callers decide which schemes are allowed.</summary>
    Task<LaunchResult> OpenUrlAsync(Uri url, CancellationToken cancellationToken);

    /// <summary>Opens an existing file with its default application, or a folder in the file manager.</summary>
    Task<LaunchResult> OpenPathAsync(string path, CancellationToken cancellationToken);

    /// <summary>Shows the file manager with <paramref name="path"/> selected where the platform allows it.</summary>
    Task<LaunchResult> RevealPathAsync(string path, CancellationToken cancellationToken);
}

public enum PowerAction
{
    Lock,
    Sleep,
    SignOut,
    Restart,
    ShutDown,
}

/// <summary>Locks, suspends or ends the session. Never asks for or stores administrator credentials.</summary>
public interface ISystemPowerService
{
    bool IsSupported(PowerAction action);

    Task<LaunchResult> ExecuteAsync(PowerAction action, CancellationToken cancellationToken);
}

/// <param name="SourceApplication">Executable name of the clipboard owner, when the platform reports it.</param>
public sealed record ClipboardTextCopied(string Text, string? SourceApplication, DateTimeOffset When);

/// <summary>
/// Observes text copied to the clipboard, only while started (clipboard history is opt-in). Content that
/// password managers mark as private (the standard "exclude from clipboard history" formats) is never reported.
/// </summary>
public interface IClipboardMonitor : IDisposable
{
    bool IsSupported { get; }

    bool IsRunning { get; }

    /// <summary>Raised on a background thread.</summary>
    event EventHandler<ClipboardTextCopied>? TextCopied;

    /// <summary>Starts observing; false when the platform refused.</summary>
    bool Start();

    void Stop();
}

/// <summary>
/// Pastes the clipboard into the application the user was in before the launcher appeared, by sending the
/// platform's paste shortcut once that application is in front again. Only ever on an explicit user action.
/// </summary>
public interface IPasteService
{
    bool IsSupported { get; }

    Task<LaunchResult> PasteAsync(CancellationToken cancellationToken);
}

public sealed record SystemInfoEntry(string Section, string Label, string Value);

public interface ISystemInfoService
{
    /// <summary>Collects the information; may read from disk, so call it off the UI thread.</summary>
    IReadOnlyList<SystemInfoEntry> GetInfo();
}

/// <summary>A secret could not be read, saved or removed (the store is locked, missing or refused).</summary>
public sealed class SecretStoreException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The operating system's store for secrets of the signed-in user: Windows Credential Manager or the Secret Service
/// (GNOME Keyring, KWallet, KeePassXC). Calls may block on an unlock prompt: never call them on the
/// UI thread.
/// </summary>
public interface ISecretStore
{
    /// <summary>Shown to the user, e.g. "Windows Credential Manager".</summary>
    string Name { get; }

    bool IsSupported { get; }

    /// <summary>The secret saved under <paramref name="name"/>, or null when there is none.</summary>
    /// <exception cref="SecretStoreException">The store couldn't be read.</exception>
    Task<string?> GetAsync(string name, CancellationToken cancellationToken);

    /// <exception cref="SecretStoreException">The secret couldn't be saved.</exception>
    Task SetAsync(string name, string secret, CancellationToken cancellationToken);

    /// <summary>Removes the secret; true when there was one.</summary>
    /// <exception cref="SecretStoreException">The secret couldn't be removed.</exception>
    Task<bool> DeleteAsync(string name, CancellationToken cancellationToken);
}
