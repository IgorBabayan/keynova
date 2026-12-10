using Keynova.Application.Catalog;
using Keynova.Application.Settings;
using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;

namespace Keynova.Application.Applications;

/// <summary>
/// Keeps per-application global shortcuts registered according to the settings and opens the application
/// when one is pressed — without showing the launcher. Registration problems are reported, never ignored.
/// </summary>
public sealed class ApplicationShortcutManager : IDisposable
{
    public const string HotkeyIdPrefix = "app-shortcut:";

    private readonly IGlobalHotkeyService _hotkeys;
    private readonly ISettingsService _settings;
    private readonly ApplicationCatalog _catalog;
    private readonly ApplicationOpener _opener;
    private readonly ILogger<ApplicationShortcutManager> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (ApplicationShortcut Entry, HotkeyRegistration Status)> _registered = new(StringComparer.Ordinal);
    private bool _started;
    private bool _suspended;

    public ApplicationShortcutManager(
        IGlobalHotkeyService hotkeys,
        ISettingsService settings,
        ApplicationCatalog catalog,
        ApplicationOpener opener,
        ILogger<ApplicationShortcutManager> logger)
    {
        _hotkeys = hotkeys;
        _settings = settings;
        _catalog = catalog;
        _opener = opener;
        _logger = logger;
    }

    /// <summary>Raised after registrations change.</summary>
    public event EventHandler? StatusChanged;

    /// <summary>Raised (on a background thread) when a pressed shortcut could not open its application.</summary>
    public event EventHandler<string>? OpenFailed;

    public static TimeSpan IndexWait { get; set; } = TimeSpan.FromSeconds(10);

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

        Apply(_settings.Current);
    }

    /// <summary>Registration result for <paramref name="applicationId"/>, or null when it has no active shortcut.</summary>
    public HotkeyRegistration? StatusFor(string applicationId)
    {
        lock (_gate)
        {
            return _registered.TryGetValue(applicationId, out var registered) ? registered.Status : null;
        }
    }

    public IReadOnlyList<HotkeyRegistration> Statuses
    {
        get
        {
            lock (_gate)
            {
                return _registered.Values.Select(r => r.Status).ToArray();
            }
        }
    }

    /// <summary>
    /// Describes what already uses <paramref name="shortcut"/> ("the Keynova launcher", an application name),
    /// or null when it is free. The application being edited is ignored.
    /// </summary>
    public static string? FindConflict(KeynovaSettings settings, Shortcut shortcut, string? exceptApplicationId, Func<string, string?> displayName, bool includeLauncher = true)
    {
        if (includeLauncher
            && settings.Shortcuts.LauncherShortcutEnabled
            && Shortcut.TryParse(settings.Shortcuts.LauncherShortcut, out var launcher)
            && launcher == shortcut)
        {
            return "the Keynova launcher";
        }

        foreach (var entry in settings.Shortcuts.Applications)
        {
            if (entry.Enabled
                && entry.ApplicationId != exceptApplicationId
                && Shortcut.TryParse(entry.Shortcut, out var other)
                && other == shortcut)
            {
                return displayName(entry.ApplicationId) ?? entry.ApplicationId;
            }
        }

        return null;
    }

    /// <summary>Temporarily releases every application shortcut, e.g. while the user records a new one.</summary>
    public void Suspend()
    {
        lock (_gate)
        {
            _suspended = true;
            foreach (var id in _registered.Keys)
            {
                _hotkeys.Unregister(HotkeyIdPrefix + id);
            }

            _registered.Clear();
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Resume()
    {
        lock (_gate)
        {
            _suspended = false;
        }

        Apply(_settings.Current);
    }

    /// <summary>Opens the application bound to <paramref name="applicationId"/> as configured.</summary>
    public async Task TriggerAsync(string applicationId)
    {
        var entry = _settings.Current.Shortcuts.Applications.FirstOrDefault(a => a.ApplicationId == applicationId);
        if (entry is null)
        {
            return;
        }

        try
        {
            if (!_catalog.HasIndexedOnce)
            {
                using var timeout = new CancellationTokenSource(IndexWait);
                await _catalog.WhenIndexedAsync(timeout.Token).ConfigureAwait(false);
            }

            var app = _catalog.FindApplication(applicationId);
            if (app is null)
            {
                Report($"{Label(entry)} is assigned to an application that is no longer installed.");
                return;
            }

            var result = await _opener.OpenAsync(app, new OpenOptions(entry.ActivateExisting, entry.RunAsAdministrator, entry.Arguments)).ConfigureAwait(false);
            if (result.Status == LaunchStatus.Failed)
            {
                Report(result.Error ?? $"Couldn't open {app.DisplayName}.");
            }
        }
        catch (OperationCanceledException)
        {
            Report("Applications are still being indexed. Try the shortcut again in a moment.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Application shortcut for {Application} failed", applicationId);
            Report(ex.Message);
        }
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        lock (_gate)
        {
            foreach (var id in _registered.Keys)
            {
                _hotkeys.Unregister(HotkeyIdPrefix + id);
            }

            _registered.Clear();
        }
    }

    private static string Label(ApplicationShortcut entry) =>
        Shortcut.TryParse(entry.Shortcut, out var shortcut) ? shortcut.ToDisplayString(Shortcut.CurrentPlatform) : entry.Shortcut;

    private void Report(string message)
    {
        _logger.LogWarning("Application shortcut: {Message}", message);
        OpenFailed?.Invoke(this, message);
    }

    private void OnSettingsChanged(object? sender, KeynovaSettings settings) => Apply(settings);

    private void Apply(KeynovaSettings settings)
    {
        var changed = false;
        lock (_gate)
        {
            if (!_started || _suspended)
            {
                return;
            }

            var desired = settings.Shortcuts.Applications.Where(a => a.Enabled).ToDictionary(a => a.ApplicationId, StringComparer.Ordinal);
            foreach (var (id, current) in _registered.ToArray())
            {
                if (!desired.TryGetValue(id, out var wanted) || wanted.Shortcut != current.Entry.Shortcut)
                {
                    _hotkeys.Unregister(HotkeyIdPrefix + id);
                    _registered.Remove(id);
                    changed = true;
                }
                else
                {
                    // Launch options may change without re-registering.
                    _registered[id] = (wanted, current.Status);
                }
            }

            foreach (var (id, entry) in desired)
            {
                if (_registered.ContainsKey(id))
                {
                    continue;
                }

                HotkeyRegistration status;
                if (!Shortcut.TryParse(entry.Shortcut, out var shortcut) || !shortcut.IsValidGlobalShortcut)
                {
                    status = new HotkeyRegistration(HotkeyIdPrefix + id, default, HotkeyRegistrationStatus.Invalid,
                        $"\"{entry.Shortcut}\" is not a valid global shortcut. Use at least one modifier key.");
                }
                else
                {
                    var applicationId = id;
                    status = _hotkeys.Register(HotkeyIdPrefix + id, shortcut, () => _ = TriggerAsync(applicationId));
                }

                if (!status.IsRegistered)
                {
                    _logger.LogWarning("Shortcut {Shortcut} for {Application} not registered: {Status} {Error}", entry.Shortcut, id, status.Status, status.Error);
                }

                _registered[id] = (entry, status);
                changed = true;
            }
        }

        if (changed)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
