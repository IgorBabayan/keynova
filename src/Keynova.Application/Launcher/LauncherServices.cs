using Keynova.Application.Settings;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;

namespace Keynova.Application.Launcher;

/// <summary>Shows and hides the launcher window. Implemented by the presentation layer; safe to call from any thread.</summary>
public interface ILauncherController
{
    void Show();

    void Hide();

    void Toggle();
}

/// <summary>
/// Shows the launcher and runs a command the way the launcher would: a list command opens its list and a
/// command that needs confirmation asks first. Implemented by the presentation layer; safe from any thread.
/// </summary>
public interface ICommandPresenter
{
    void Present(Keynova.Extensions.Abstractions.IKeynovaCommand command);
}

/// <summary>Opens the settings window. Implemented by the presentation layer; safe to call from any thread.</summary>
public interface ISettingsWindow
{
    void Show();
}

/// <summary>Where Keynova keeps its files, for "open folder" style actions.</summary>
public interface IAppDirectories
{
    string SettingsFile { get; }

    string LogDirectory { get; }
}

/// <summary>Ends the background process (as opposed to hiding the launcher).</summary>
public interface IAppLifetime
{
    void Shutdown();
}

/// <summary>
/// Keeps the launcher activation shortcut registered according to the settings and reports the outcome,
/// so a failed registration is always visible to the user instead of being silently ignored.
/// </summary>
public sealed class LauncherHotkeyCoordinator : IDisposable
{
    public const string HotkeyId = "keynova.launcher";

    private readonly IGlobalHotkeyService _hotkeys;
    private readonly ISettingsService _settings;
    private readonly ILauncherController _launcher;
    private readonly ILogger<LauncherHotkeyCoordinator> _logger;
    private readonly Lock _gate = new();
    private string? _registeredText;
    private bool _registeredEnabled;
    private bool _started;
    private bool _suspended;

    public LauncherHotkeyCoordinator(
        IGlobalHotkeyService hotkeys,
        ISettingsService settings,
        ILauncherController launcher,
        ILogger<LauncherHotkeyCoordinator> logger)
    {
        _hotkeys = hotkeys;
        _settings = settings;
        _launcher = launcher;
        _logger = logger;
    }

    public event EventHandler<HotkeyRegistration?>? StatusChanged;

    /// <summary>Null when the shortcut is disabled.</summary>
    public HotkeyRegistration? Status { get; private set; }

    public void Start()
    {
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _settings.Changed += OnSettingsChanged;
        }

        Apply(_settings.Current.Shortcuts);
    }

    /// <summary>Releases the launcher shortcut temporarily, e.g. while the user records a shortcut.</summary>
    public void Suspend()
    {
        lock (_gate)
        {
            _suspended = true;
            _registeredText = null;
            _hotkeys.Unregister(HotkeyId);
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            _suspended = false;
        }

        Apply(_settings.Current.Shortcuts);
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        _hotkeys.Unregister(HotkeyId);
    }

    private void OnSettingsChanged(object? sender, KeynovaSettings settings) => Apply(settings.Shortcuts);

    private void Apply(ShortcutSettings shortcuts)
    {
        HotkeyRegistration? status;
        lock (_gate)
        {
            if (_suspended)
            {
                return;
            }

            if (_registeredText == shortcuts.LauncherShortcut && _registeredEnabled == shortcuts.LauncherShortcutEnabled && Status is not null)
            {
                return;
            }

            _registeredText = shortcuts.LauncherShortcut;
            _registeredEnabled = shortcuts.LauncherShortcutEnabled;
            if (!shortcuts.LauncherShortcutEnabled)
            {
                _hotkeys.Unregister(HotkeyId);
                status = null;
            }
            else if (!Shortcut.TryParse(shortcuts.LauncherShortcut, out var shortcut) || !shortcut.IsValidGlobalShortcut)
            {
                _hotkeys.Unregister(HotkeyId);
                status = new HotkeyRegistration(HotkeyId, default, HotkeyRegistrationStatus.Invalid,
                    $"\"{shortcuts.LauncherShortcut}\" is not a valid global shortcut. Use at least one modifier key.");
            }
            else
            {
                status = _hotkeys.Register(HotkeyId, shortcut, _launcher.Toggle);
            }

            Status = status;
        }

        if (status is { IsRegistered: false })
        {
            _logger.LogWarning("Launcher shortcut {Shortcut} not registered: {Status} {Error}", shortcuts.LauncherShortcut, status.Status, status.Error);
        }
        else if (status is not null)
        {
            _logger.LogInformation("Launcher shortcut {Shortcut} registered", status.Shortcut);
        }

        StatusChanged?.Invoke(this, status);
    }
}
