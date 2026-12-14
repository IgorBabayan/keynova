using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Launcher;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Application.Storage;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace Keynova.Presentation.ViewModels.Settings;

/// <summary>File pickers, folders and links, provided by the settings window.</summary>
public interface ISettingsShell
{
    Task OpenFolderAsync(string path);

    Task OpenUriAsync(Uri uri);

    Task<string?> PickFolderAsync(string title);

    Task<string?> PickSaveFileAsync(string suggestedName);

    Task<string?> PickOpenFileAsync();
}

/// <summary>
/// Every Keynova setting. Changes apply immediately; continuous controls (sliders) are written once the user
/// pauses, so dragging does not rewrite the file and rebuild the index on every pixel.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    public static readonly Uri RepositoryUri = new("https://github.com/IgorBabayan/keynova");
    public static TimeSpan SliderDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    private readonly ISettingsService _settings;
    private readonly ISystemPreferences _systemPreferences;
    private readonly IAutoStartService _autoStart;
    private readonly IAdminShortcutService _adminShortcuts;
    private readonly IApplicationMenuService _applicationMenu;
    private readonly ApplicationCatalog _catalog;
    private readonly CatalogRefresher _refresher;
    private readonly ApplicationShortcutManager _appShortcuts;
    private readonly LauncherHotkeyCoordinator _launcherHotkey;
    private readonly IAppDirectories _directories;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly IUsageStore _usage;
    private readonly IAliasStore _aliases;
    private readonly Timer _sliderTimer;
    private readonly Lock _sliderGate = new();
    private bool _sliderPending;
    private double _windowWidth;
    private double _maxWindowHeight;
    private double _verticalOffsetPercent;
    private double _opacityPercent;

    private readonly Keynova.Application.Updates.UpdateService? _updates;
    private readonly IColorSchemeProvider? _schemes;

    /// <summary>Settings → Extensions → Installed.</summary>
    public ExtensionsSettingsViewModel Extensions { get; }

    /// <summary>Settings → Extensions → Ask AI.</summary>
    public AiSettingsViewModel Ai { get; }

    /// <summary>"Keynova" plus the dark colour schemes extensions add.</summary>
    public IReadOnlyList<Choice<string>> DarkSchemes => SchemeChoices(dark: true);

    /// <summary>"Keynova" plus the light colour schemes extensions add.</summary>
    public IReadOnlyList<Choice<string>> LightSchemes => SchemeChoices(dark: false);

    public Choice<string> SelectedDarkScheme
    {
        get => DarkSchemes.FirstOrDefault(c => c.Value == (_settings.Current.Appearance.DarkScheme ?? string.Empty)) ?? DarkSchemes[0];
        set
        {
            if (value is not null && value.Value != (_settings.Current.Appearance.DarkScheme ?? string.Empty))
            {
                Update(s => s with { Appearance = s.Appearance with { DarkScheme = value.Value.Length == 0 ? null : value.Value } });
                OnPropertyChanged(nameof(AccentName));
            }
        }
    }

    public Choice<string> SelectedLightScheme
    {
        get => LightSchemes.FirstOrDefault(c => c.Value == (_settings.Current.Appearance.LightScheme ?? string.Empty)) ?? LightSchemes[0];
        set
        {
            if (value is not null && value.Value != (_settings.Current.Appearance.LightScheme ?? string.Empty))
            {
                Update(s => s with { Appearance = s.Appearance with { LightScheme = value.Value.Length == 0 ? null : value.Value } });
                OnPropertyChanged(nameof(AccentName));
            }
        }
    }

    private IReadOnlyList<Choice<string>> SchemeChoices(bool dark) =>
    [
        new(string.Empty, "Keynova", dark ? "moon" : "sun"),
        .. (_schemes?.Schemes ?? []).Where(s => s.IsDark == dark).Select(s => new Choice<string>(s.Id, s.Name, "palette")),
    ];

    private void OnSchemesChanged(object? sender, EventArgs e) => RunOnUi(() =>
    {
        OnPropertyChanged(nameof(DarkSchemes));
        OnPropertyChanged(nameof(LightSchemes));
        OnPropertyChanged(nameof(SelectedDarkScheme));
        OnPropertyChanged(nameof(SelectedLightScheme));
        OnPropertyChanged(nameof(AccentName));
    });

    public SettingsViewModel(
        ISettingsService settings,
        IAutoStartService autoStart,
        ApplicationCatalog catalog,
        CatalogRefresher refresher,
        ApplicationShortcutManager appShortcuts,
        LauncherHotkeyCoordinator launcherHotkey,
        IPlatformCapabilityService capabilities,
        IAppDirectories directories,
        IUiDispatcher ui,
        ILogger<SettingsViewModel> logger,
        ICommandRegistry? commands = null,
        IUsageStore? usage = null,
        IAliasStore? aliases = null,
        InlineResultService? inline = null,
        Keynova.Application.Updates.UpdateService? updates = null,
        Keynova.Application.Extensions.IExtensionManager? extensions = null,
        IColorSchemeProvider? schemes = null,
        ISecretStore? secrets = null,
        Keynova.Application.Ai.ApiKeyResolver? keys = null,
        Keynova.Application.Ai.IKeePassXCClient? keePass = null,
        ISystemPreferences? systemPreferences = null,
        IAdminShortcutService? adminShortcuts = null,
        IApplicationMenuService? applicationMenu = null)
    {
        _applicationMenu = applicationMenu ?? new Keynova.Platform.Abstractions.Fallback.FallbackApplicationMenuService();
        _adminShortcuts = adminShortcuts ?? new Keynova.Platform.Abstractions.Fallback.FallbackAdminShortcutService();
        _systemPreferences = systemPreferences ?? new NoSystemPreferences();
        _updates = updates;
        _schemes = schemes;
        if (schemes is not null)
        {
            schemes.Changed += OnSchemesChanged;
        }

        Extensions = new ExtensionsSettingsViewModel(extensions, ui, () => Shell, logger);
        if (updates is not null)
        {
            if (updates.Last is { } last)
            {
                ShowUpdate(last);
            }

            updates.Changed += OnUpdateChecked;
        }

        _usage = usage ?? new InMemoryUsageStore();
        _aliases = aliases ?? new InMemoryAliasStore();
        var rows = (commands?.Commands ?? [])
            .Select(c => new CommandRow(c.Id, c.Title, c.IconKey, c.IsAvailable ? null : c.UnavailableReason ?? "Not available on this platform yet.", c.IsAvailable))
            .Concat((inline?.Providers ?? []).Select(p => new CommandRow(p.Id, p.Title, p.IconKey, p.Description)));
        foreach (var row in rows)
        {
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CommandRow.Enabled) && !_loading)
                {
                    var enabled = row.Enabled;
                    Update(s => s with
                    {
                        DisabledCommands = enabled
                            ? s.DisabledCommands.Where(id => id != row.Id).ToArray()
                            : [.. s.DisabledCommands.Where(id => id != row.Id), row.Id],
                    }, nameof(Commands));
                }
            };
            Commands.Add(row);
        }

        _settings = settings;
        secrets ??= new Keynova.Platform.Abstractions.Fallback.FallbackSecretStore();
        keePass ??= new AiSettingsViewModel.UnavailableKeePassXC();
        Ai = new AiSettingsViewModel(
            settings,
            secrets,
            keys ?? new Keynova.Application.Ai.ApiKeyResolver(settings, secrets, new Keynova.Application.Ai.KeyCommandRunner(), keePass),
            keePass,
            RunOnUi);
        _autoStart = autoStart;
        _catalog = catalog;
        _refresher = refresher;
        _appShortcuts = appShortcuts;
        _launcherHotkey = launcherHotkey;
        _directories = directories;
        _ui = ui;
        _logger = logger;
        _sliderTimer = new Timer(_ => FlushSliders());

        SelectedSection = Sections[0];
        StatusMessage = string.Empty;
        IndexStatus = string.Empty;
        PlatformName = capabilities.PlatformName;
        CommandSettings = new CommandSettingsViewModel(
            settings,
            capabilities.GetCapabilities().Any(c => c.Id == CapabilityIds.ClipboardHistory && c.Status is CapabilityStatus.Available or CapabilityStatus.Limited),
            title => Shell?.PickFolderAsync(title) ?? Task.FromResult<string?>(null),
            (message, error) => RunOnUi(() => ShowStatus(message, error)));
        Capabilities = capabilities.GetCapabilities()
            .Select(c => new CapabilityRow(c.Name, CapabilityLabels.For(c.Status), c.Detail, c.Status is CapabilityStatus.Available or CapabilityStatus.Limited))
            .ToArray();

        LauncherShortcut = new ShortcutEditorViewModel(
            settings.Current.Shortcuts.LauncherShortcut,
            s => ApplicationShortcutManager.FindConflict(_settings.Current, s, null, AppName, includeLauncher: false),
            SaveLauncherShortcutAsync);
        Track(LauncherShortcut);
        LauncherShortcut.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShortcutEditorViewModel.Error))
            {
                OnLauncherShortcutErrorChanged();
            }
        };

        LoadFromSettings(settings.Current);
        _settings.Changed += OnSettingsChanged;
        _appShortcuts.StatusChanged += OnShortcutStatusChanged;
        _launcherHotkey.StatusChanged += OnLauncherStatusChanged;
        _catalog.IndexChanged += OnIndexChanged;
        _usage.Changed += OnStorageChanged;
        _aliases.Changed += OnStorageChanged;
    }

    /// <summary>A shortcut field started recording: global shortcuts should be suspended.</summary>
    public event EventHandler? RecordingStarted;

    /// <summary>Recording ended: global shortcuts should be restored.</summary>
    public event EventHandler? RecordingEnded;

    public ISettingsShell? Shell { get; set; }

    // ── Navigation ────────────────────────────────────────────────────────────

    public IReadOnlyList<SettingsNavItem> Sections { get; } =
    [
        new(SettingsSection.General, "General", "settings"),
        new(SettingsSection.Appearance, "Appearance", "palette"),
        new(SettingsSection.Shortcuts, "Shortcuts", "keyboard"),
        new(SettingsSection.Applications, "Applications", "grid"),
        new(SettingsSection.Extensions, "Extensions", "puzzle"),
        new(SettingsSection.Advanced, "Advanced", "sliders"),
        new(SettingsSection.About, "About", "info"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneral), nameof(IsAppearance), nameof(IsShortcuts), nameof(IsApplications), nameof(IsExtensions), nameof(IsAdvanced), nameof(IsAbout))]
    public partial SettingsNavItem SelectedSection { get; set; }

    public bool IsGeneral => SelectedSection.Section == SettingsSection.General;

    public bool IsAppearance => SelectedSection.Section == SettingsSection.Appearance;

    public bool IsShortcuts => SelectedSection.Section == SettingsSection.Shortcuts;

    public bool IsApplications => SelectedSection.Section == SettingsSection.Applications;

    public bool IsExtensions => SelectedSection.Section == SettingsSection.Extensions;

    public bool IsAdvanced => SelectedSection.Section == SettingsSection.Advanced;

    public bool IsAbout => SelectedSection.Section == SettingsSection.About;

    public void Navigate(SettingsSection section) => SelectedSection = Sections.Single(s => s.Section == section);

    /// <summary>The shortcut field currently recording, which receives the window's key presses.</summary>
    public ShortcutEditorViewModel? ActiveRecorder =>
        LauncherShortcut.IsRecording ? LauncherShortcut : ApplicationShortcuts.Select(r => r.Editor).FirstOrDefault(e => e.IsRecording);

    // ── Status line ───────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string StatusMessage { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    // ── General ───────────────────────────────────────────────────────────────

    public bool LaunchAtLoginSupported => _autoStart.IsSupported;

    public string LaunchAtLoginDetail => _autoStart.IsSupported
        ? "Start Keynova in the background when you sign in."
        : $"Not available on {PlatformName} yet.";

    public bool LaunchAtLogin
    {
        get
        {
            try
            {
                return _autoStart.IsSupported && _autoStart.IsEnabled();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                return false;
            }
        }

        set
        {
            if (!_autoStart.IsSupported || value == LaunchAtLogin)
            {
                return;
            }

            try
            {
                _autoStart.SetEnabled(value);
                ShowStatus(value ? "Keynova will start in the background when you sign in." : "Keynova will no longer start when you sign in.");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or PlatformNotSupportedException)
            {
                ShowStatus($"The startup setting could not be changed: {ex.Message}", error: true);
            }

            OnPropertyChanged();
        }
    }

    public bool ApplicationMenuSupported => _applicationMenu.IsSupported;

    public bool ShowInApplicationsMenu
    {
        get
        {
            try
            {
                return _applicationMenu.IsSupported && _applicationMenu.IsEnabled();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                return false;
            }
        }

        set
        {
            if (!_applicationMenu.IsSupported || value == ShowInApplicationsMenu)
            {
                return;
            }

            try
            {
                _applicationMenu.SetEnabled(value);
                ShowStatus(value ? "Keynova is now in your applications menu." : "Keynova was removed from your applications menu.");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or PlatformNotSupportedException)
            {
                ShowStatus($"The applications menu entry could not be changed: {ex.Message}", error: true);
            }

            OnPropertyChanged();
        }
    }

    public bool AdminShortcutsSupported => _adminShortcuts.IsSupported;

    /// <summary>True while the administrator permission prompt or the setup is running.</summary>
    [ObservableProperty]
    public partial bool AdminShortcutsBusy { get; private set; }

    public bool AdminShortcuts
    {
        get => _adminShortcuts.IsSupported && _settings.Current.General.AdminShortcuts;
        set
        {
            if (!_adminShortcuts.IsSupported || AdminShortcutsBusy || value == AdminShortcuts)
            {
                return;
            }

            _ = SetAdminShortcutsAsync(value);
        }
    }

    /// <summary>Installs or removes the administrator helper, then records the choice.</summary>
    internal async Task SetAdminShortcutsAsync(bool enabled)
    {
        AdminShortcutsBusy = true;
        try
        {
            var result = await _adminShortcuts.SetEnabledAsync(enabled, CancellationToken.None).ConfigureAwait(false);
            switch (result.Status)
            {
                case LaunchStatus.Success:
                    await _settings.UpdateAsync(s => s with { General = s.General with { AdminShortcuts = enabled } }).ConfigureAwait(false);
                    RunOnUi(() => ShowStatus(enabled
                        ? "Win shortcuts now also work while an app running as administrator is in front."
                        : "Win shortcuts no longer work while an app running as administrator is in front."));
                    break;
                case LaunchStatus.Cancelled:
                    RunOnUi(() => ShowStatus("Nothing was changed: administrator permission was not given."));
                    break;
                default:
                    RunOnUi(() => ShowStatus(result.Error ?? "The administrator setting could not be changed.", error: true));
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Changing shortcuts in administrator apps failed");
            RunOnUi(() => ShowStatus($"The administrator setting could not be changed: {ex.Message}", error: true));
        }
        finally
        {
            RunOnUi(() =>
            {
                AdminShortcutsBusy = false;
                OnPropertyChanged(nameof(AdminShortcuts));
            });
        }
    }

    public bool StartHidden
    {
        get => _settings.Current.General.StartHidden;
        set => Update(s => s with { General = s.General with { StartHidden = value } });
    }

    public bool ShowTrayIcon
    {
        get => _settings.Current.General.ShowTrayIcon;
        set => Update(s => s with { General = s.General with { ShowTrayIcon = value } });
    }

    public bool HideOnFocusLoss
    {
        get => _settings.Current.General.HideOnFocusLoss;
        set => Update(s => s with { General = s.General with { HideOnFocusLoss = value } });
    }

    public bool HideAfterExecute
    {
        get => _settings.Current.General.HideAfterExecute;
        set => Update(s => s with { General = s.General with { HideAfterExecute = value } });
    }

    public bool ClearSearchOnOpen
    {
        get => _settings.Current.General.ClearSearchOnOpen;
        set => Update(s => s with { General = s.General with { ClearSearchOnOpen = value } });
    }

    public bool TrackUsage
    {
        get => _settings.Current.General.TrackUsage;
        set => Update(s => s with { General = s.General with { TrackUsage = value } });
    }

    public IReadOnlyList<Choice<ActivationMode>> ActivationModes { get; } =
    [
        new(ActivationMode.ActivateExisting, "Switch to the open window", "window"),
        new(ActivationMode.LaunchNew, "Start a new instance", "plus"),
    ];

    public Choice<ActivationMode> SelectedActivationMode
    {
        get => ActivationModes.Single(c => c.Value == _settings.Current.General.ActivationMode);
        set
        {
            if (value is not null)
            {
                Update(s => s with { General = s.General with { ActivationMode = value.Value } });
            }
        }
    }

    // ── Appearance ────────────────────────────────────────────────────────────

    public IReadOnlyList<Choice<ThemeMode>> Themes { get; } =
    [
        new(ThemeMode.System, "System", "monitor"),
        new(ThemeMode.Dark, "Dark", "moon"),
        new(ThemeMode.Light, "Light", "sun"),
        new(ThemeMode.HighContrast, "High contrast", "contrast"),
    ];

    public Choice<ThemeMode> SelectedTheme
    {
        get => Themes.Single(c => c.Value == _settings.Current.Appearance.Theme);
        set
        {
            if (value is not null)
            {
                Update(s => s with { Appearance = s.Appearance with { Theme = value.Value } });
            }
        }
    }

    public IReadOnlyList<Choice<LauncherPosition>> Positions { get; } =
    [
        new(LauncherPosition.TopCenter, "Top", "layout-top"),
        new(LauncherPosition.ScreenCenter, "Center", "layout-center"),
    ];

    public Choice<LauncherPosition> SelectedPosition
    {
        get => Positions.Single(c => c.Value == _settings.Current.Appearance.Position);
        set
        {
            if (value is not null)
            {
                Update(s => s with { Appearance = s.Appearance with { Position = value.Value } });
                OnPropertyChanged(nameof(IsTopCenter));
            }
        }
    }

    public bool IsTopCenter => _settings.Current.Appearance.Position == LauncherPosition.TopCenter;

    public double MinWindowWidth => AppearanceSettings.MinWidth;

    public double MaxWindowWidth => AppearanceSettings.MaxWidth;

    public double MinWindowHeight => AppearanceSettings.MinHeight;

    public double MaxWindowHeightLimit => AppearanceSettings.MaxHeight;

    public double WindowWidth
    {
        get => _windowWidth;
        set => SetSlider(ref _windowWidth, Math.Round(value));
    }

    public double MaxWindowHeight
    {
        get => _maxWindowHeight;
        set => SetSlider(ref _maxWindowHeight, Math.Round(value));
    }

    public double VerticalOffsetPercent
    {
        get => _verticalOffsetPercent;
        set => SetSlider(ref _verticalOffsetPercent, Math.Round(value));
    }

    public double OpacityPercent
    {
        get => _opacityPercent;
        set => SetSlider(ref _opacityPercent, Math.Round(value));
    }

    public bool EnableAnimations
    {
        get => _settings.Current.Appearance.EnableAnimations;
        set => Update(s => s with { Appearance = s.Appearance with { EnableAnimations = value } });
    }

    /// <summary>Whether Settings itself animates (the sidebar's gliding highlight and hover fade), as the launcher does.</summary>
    public bool AnimationsEnabled => LauncherViewModel.AnimationsAllowed(_settings.Current.Appearance, _systemPreferences);

    public bool EnableBlur
    {
        get => _settings.Current.Appearance.EnableBlur;
        set => Update(s => s with { Appearance = s.Appearance with { EnableBlur = value } });
    }

    public bool AlwaysOnTop
    {
        get => _settings.Current.Appearance.AlwaysOnTop;
        set => Update(s => s with { Appearance = s.Appearance with { AlwaysOnTop = value } });
    }

    public IReadOnlyList<Choice<LauncherMonitor>> Monitors { get; } =
    [
        new(LauncherMonitor.Cursor, "Monitor with the mouse cursor", "cursor"),
        new(LauncherMonitor.ActiveWindow, "Monitor with the active window", "window"),
        new(LauncherMonitor.Primary, "Primary monitor", "monitor"),
    ];

    public Choice<LauncherMonitor> SelectedMonitor
    {
        get => Monitors.Single(c => c.Value == _settings.Current.Appearance.Monitor);
        set
        {
            if (value is not null)
            {
                Update(s => s with { Appearance = s.Appearance with { Monitor = value.Value } });
            }
        }
    }

    public IReadOnlyList<AccentSwatch> Accents => Enum.GetValues<AccentColor>()
        .Select(a => new AccentSwatch(a, AccentPalette.Name(a), new Avalonia.Media.SolidColorBrush(AccentPalette.For(a, IsDarkTheme, SystemAccent())), a == AccentColor.System))
        .ToArray();

    public AccentSwatch SelectedAccent
    {
        get => Accents.Single(a => a.Value == _settings.Current.Appearance.Accent);
        set
        {
            if (value is not null && value.Value != _settings.Current.Appearance.Accent)
            {
                Update(s => s with { Appearance = s.Appearance with { Accent = value.Value } });
            }
        }
    }

    public string AccentName
    {
        get
        {
            var name = AccentPalette.Name(_settings.Current.Appearance.Accent);
            var appearance = _settings.Current.Appearance;
            var own = (_schemes?.Schemes ?? [])
                .Where(s => (s.Id == appearance.DarkScheme && s.IsDark) || (s.Id == appearance.LightScheme && !s.IsDark))
                .Where(s => s.Colors.ContainsKey("Accent"))
                .Select(s => s.Name)
                .ToArray();
            return own.Length == 0 ? name : $"{name} · {string.Join(" and ", own)} {(own.Length == 1 ? "uses its" : "use their")} own";
        }
    }

    public IReadOnlyList<Choice<InterfaceSize>> Sizes { get; } =
    [
        new(InterfaceSize.Small, "Small", "text-size"),
        new(InterfaceSize.Default, "Default", "text-size"),
        new(InterfaceSize.Large, "Large", "text-size"),
        new(InterfaceSize.Larger, "Larger", "text-size"),
    ];

    public Choice<InterfaceSize> SelectedSize
    {
        get => Sizes.Single(c => c.Value == _settings.Current.Appearance.Size);
        set
        {
            if (value is not null)
            {
                Update(s => s with { Appearance = s.Appearance with { Size = value.Value } });
            }
        }
    }

    public IReadOnlyList<Choice<ResultDensity>> Densities { get; } =
    [
        new(ResultDensity.Comfortable, "Comfortable", "rows"),
        new(ResultDensity.Compact, "Compact", "rows-compact"),
    ];

    public Choice<ResultDensity> SelectedDensity
    {
        get => Densities.Single(c => c.Value == _settings.Current.Appearance.Density);
        set
        {
            if (value is not null)
            {
                Update(s => s with { Appearance = s.Appearance with { Density = value.Value } });
            }
        }
    }

    public bool FollowSystemMotion
    {
        get => _settings.Current.Appearance.FollowSystemMotion;
        set => Update(s => s with { Appearance = s.Appearance with { FollowSystemMotion = value } });
    }

    public bool ShowInTaskbar
    {
        get => _settings.Current.Appearance.ShowInTaskbar;
        set => Update(s => s with { Appearance = s.Appearance with { ShowInTaskbar = value } });
    }

    public IReadOnlyList<Choice<LoggingLevel>> LogLevels { get; } =
    [
        new(LoggingLevel.Warnings, "Warnings and errors", "warning"),
        new(LoggingLevel.Normal, "Normal", "document"),
        new(LoggingLevel.Detailed, "Detailed (troubleshooting)", "search"),
    ];

    public Choice<LoggingLevel> SelectedLogLevel
    {
        get => LogLevels.Single(c => c.Value == _settings.Current.Diagnostics.LogLevel);
        set
        {
            if (value is not null)
            {
                Update(s => s with { Diagnostics = s.Diagnostics with { LogLevel = value.Value } });
            }
        }
    }

    private bool IsDarkTheme => _settings.Current.Appearance.Theme switch
    {
        ThemeMode.Dark => true,
        ThemeMode.Light => false,
        _ => Avalonia.Application.Current?.ActualThemeVariant != Avalonia.Styling.ThemeVariant.Light,
    };

    private static Avalonia.Media.Color? SystemAccent() =>
        Avalonia.Application.Current?.PlatformSettings?.GetColorValues().AccentColor1 is { A: > 0 } color ? color : null;

    // ── Shortcuts ─────────────────────────────────────────────────────────────

    public ShortcutEditorViewModel LauncherShortcut { get; }

    public bool LauncherShortcutEnabled
    {
        get => _settings.Current.Shortcuts.LauncherShortcutEnabled;
        set => Update(s => s with { Shortcuts = s.Shortcuts with { LauncherShortcutEnabled = value } });
    }

    public string LauncherShortcutStatus => _launcherHotkey.Status switch
    {
        null => "Disabled",
        { IsRegistered: true } => "Registered",
        { } status => status.Error ?? status.Status.ToString(),
    };

    /// <summary>
    /// A problem to fix. Where the desktop owns global shortcuts (Wayland) the status is guidance instead:
    /// the chosen combination is kept and bound in the desktop's keyboard settings.
    /// </summary>
    public bool LauncherShortcutHasProblem => _launcherHotkey.Status is { IsRegistered: false, Status: not HotkeyRegistrationStatus.Unsupported };

    /// <summary>The recording error, unless the status line already says the same thing.</summary>
    public string? LauncherShortcutError =>
        LauncherShortcut.HasError && !string.Equals(LauncherShortcut.Error, LauncherShortcutStatus, StringComparison.Ordinal) ? LauncherShortcut.Error : null;

    public bool HasLauncherShortcutError => LauncherShortcutError is not null;

    public ObservableCollection<ApplicationShortcutRow> ApplicationShortcuts { get; } = [];

    public bool HasApplicationShortcuts => ApplicationShortcuts.Count > 0;

    [ObservableProperty]
    public partial IReadOnlyList<ApplicationChoice> AssignableApplications { get; private set; } = [];

    public IReadOnlyList<ShortcutDiagnosticRow> ShortcutDiagnostics
    {
        get
        {
            var rows = new List<ShortcutDiagnosticRow>();
            var launcher = _settings.Current.Shortcuts;
            rows.Add(new ShortcutDiagnosticRow("Open Keynova", Label(launcher.LauncherShortcut), LauncherShortcutStatus, _launcherHotkey.Status?.IsRegistered ?? false));
            foreach (var entry in launcher.Applications)
            {
                var status = _appShortcuts.StatusFor(entry.ApplicationId);
                rows.Add(new ShortcutDiagnosticRow(
                    AppName(entry.ApplicationId) ?? entry.ApplicationId,
                    Label(entry.Shortcut),
                    !entry.Enabled ? "Disabled" : status is null ? "Not registered" : status.IsRegistered ? "Registered" : status.Error ?? status.Status.ToString(),
                    status?.IsRegistered ?? false));
            }

            return rows;
        }
    }

    // ── Applications ──────────────────────────────────────────────────────────

    public ObservableCollection<string> AdditionalDirectories { get; } = [];

    public bool HasAdditionalDirectories => AdditionalDirectories.Count > 0;

    public ObservableCollection<FavoriteRow> Favorites { get; } = [];

    public bool HasFavorites => Favorites.Count > 0;

    [ObservableProperty]
    public partial string IndexStatus { get; private set; }

    public string UsageSummary => _usage.Snapshot.Count switch
    {
        0 => "Nothing remembered yet.",
        1 => "1 application or command remembered.",
        var n => $"{n} applications and commands remembered.",
    };

    public bool HasUsage => _usage.Snapshot.Count > 0;

    public ObservableCollection<AliasRow> AliasRows { get; } = [];

    public bool HasAliases => AliasRows.Count > 0;

    // ── Extensions ────────────────────────────────────────────────────────────

    public ObservableCollection<CommandRow> Commands { get; } = [];

    public CommandSettingsViewModel CommandSettings { get; }

    [ObservableProperty]
    public partial bool IsIndexing { get; private set; }

    // ── Advanced ──────────────────────────────────────────────────────────────

    public string PlatformName { get; }

    public IReadOnlyList<CapabilityRow> Capabilities { get; }

    public string SettingsFile => _directories.SettingsFile;

    public string LogDirectory => _directories.LogDirectory;

    [ObservableProperty]
    public partial bool IsConfirmingReset { get; private set; }

    // ── About ─────────────────────────────────────────────────────────────────

    public string Version { get; } =
        (Assembly.GetEntryAssembly() ?? typeof(SettingsViewModel).Assembly)
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "unknown";

    public string Runtime => $".NET {Environment.Version}, Avalonia {typeof(Avalonia.Application).Assembly.GetName().Version?.ToString(3)}";

    // ── Updates ───────────────────────────────────────────────────────────────

    public bool CanCheckForUpdates => _updates is not null;

    public bool CheckForUpdatesAutomatically
    {
        get => _settings.Current.Updates.CheckAutomatically;
        set => Update(s => s with { Updates = s.Updates with { CheckAutomatically = value } });
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateStatus))]
    public partial string? UpdateStatus { get; private set; }

    public bool HasUpdateStatus => !string.IsNullOrEmpty(UpdateStatus);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstallUpdate), nameof(ShowDownloadPage))]
    public partial bool IsUpdateAvailable { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand), nameof(InstallUpdateCommand))]
    public partial bool IsCheckingForUpdates { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand), nameof(InstallUpdateCommand))]
    public partial bool IsInstallingUpdate { get; private set; }

    /// <summary>This copy can replace itself, so "Download and install" is offered instead of the release page.</summary>
    public bool CanInstallUpdate => _updates?.CanInstall == true;

    public bool ShowInstallUpdate => IsUpdateAvailable && CanInstallUpdate;

    /// <summary>A portable or development copy still gets the release page.</summary>
    public bool ShowDownloadPage => IsUpdateAvailable && !CanInstallUpdate;

    private Uri? _downloadPage;

    [RelayCommand(CanExecute = nameof(CanRunUpdateCheck))]
    private async Task CheckForUpdatesAsync()
    {
        if (_updates is null)
        {
            return;
        }

        IsCheckingForUpdates = true;
        UpdateStatus = "Checking…";
        try
        {
            ShowUpdate(await _updates.CheckNowAsync());
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private bool CanRunUpdateCheck() => !IsCheckingForUpdates && !IsInstallingUpdate;

    [RelayCommand]
    private Task OpenDownloadPageAsync() => _downloadPage is { } page ? OpenUriAsync(page) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanRunUpdateCheck))]
    private async Task InstallUpdateAsync()
    {
        if (_updates is null)
        {
            return;
        }

        var version = _updates.Last?.LatestVersion;
        IsInstallingUpdate = true;
        UpdateStatus = $"Downloading Keynova {version}…";
        try
        {
            // The installer reports only when the whole percent changes: at most 101 UI updates per download.
            var progress = new UpdateProgress(percent => RunOnUi(() => UpdateStatus = $"Downloading Keynova {version}… {percent}%"));
            var result = await _updates.InstallAsync(progress);
            UpdateStatus = result.Message;
            if (result.Succeeded)
            {
                // Keynova is quitting; the buttons stay disabled until it does.
                return;
            }
        }
        catch (OperationCanceledException)
        {
            UpdateStatus = "The update was cancelled.";
        }

        IsInstallingUpdate = false;
    }

    private sealed class UpdateProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private void ShowUpdate(Keynova.Application.Updates.UpdateCheckResult result)
    {
        UpdateStatus = result.Message;
        IsUpdateAvailable = result.Status == Keynova.Application.Updates.UpdateStatus.Available;
        _downloadPage = result.DownloadPage;
    }

    private void OnUpdateChecked(object? sender, Keynova.Application.Updates.UpdateCheckResult result) => RunOnUi(() => ShowUpdate(result));

    // ── Commands ──────────────────────────────────────────────────────────────

    [RelayCommand]
    private void RemoveApplicationShortcut(ApplicationShortcutRow row)
    {
        row.Editor.Cancel();
        ApplicationShortcuts.Remove(row);
        OnPropertyChanged(nameof(HasApplicationShortcuts));
        if (row.IsSaved)
        {
            Update(s => s with { Shortcuts = s.Shortcuts with { Applications = s.Shortcuts.Applications.Where(a => a.ApplicationId != row.ApplicationId).ToArray() } });
        }
    }

    [RelayCommand]
    private async Task AddDirectoryAsync()
    {
        if (Shell is null || await Shell.PickFolderAsync("Choose a folder with applications") is not { } folder)
        {
            return;
        }

        if (_settings.Current.AdditionalApplicationDirectories.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            ShowStatus("That folder is already in the list.");
            return;
        }

        await _settings.UpdateAsync(s => s with { AdditionalApplicationDirectories = [.. s.AdditionalApplicationDirectories, folder] });
        await RebuildIndexAsync();
    }

    [RelayCommand]
    private async Task RemoveDirectoryAsync(string folder)
    {
        await _settings.UpdateAsync(s => s with { AdditionalApplicationDirectories = s.AdditionalApplicationDirectories.Where(d => d != folder).ToArray() });
        await RebuildIndexAsync();
    }

    [RelayCommand]
    private void MoveFavoriteUp(FavoriteRow row) => MoveFavorite(row, -1);

    [RelayCommand]
    private void MoveFavoriteDown(FavoriteRow row) => MoveFavorite(row, 1);

    [RelayCommand]
    private void RemoveFavorite(FavoriteRow row) =>
        Update(s => s with { Favorites = s.Favorites.Where(f => f != row.Id).ToArray() });

    [RelayCommand]
    private async Task ClearUsageHistoryAsync()
    {
        await _usage.ClearAsync();
        ShowStatus("Usage history cleared.");
    }

    [RelayCommand]
    private async Task RemoveAliasAsync(AliasRow row)
    {
        await _aliases.SetAsync(row.ItemId, null);
        ShowStatus($"Removed the alias \"{row.Alias}\".");
    }

    [RelayCommand]
    private async Task RebuildIndexAsync()
    {
        IsIndexing = true;
        try
        {
            var count = await _refresher.RefreshAsync();
            ShowStatus(count == 1 ? "Indexed 1 application." : $"Indexed {count} applications.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Reindexing from settings failed");
            ShowStatus($"Indexing failed: {ex.Message}", error: true);
        }
        finally
        {
            IsIndexing = false;
            UpdateIndexStatus();
        }
    }

    [RelayCommand]
    private Task OpenLogFolderAsync() => OpenFolderAsync(LogDirectory);

    [RelayCommand]
    private Task OpenSettingsFolderAsync() => OpenFolderAsync(Path.GetDirectoryName(SettingsFile)!);

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Shell is null || await Shell.PickSaveFileAsync("keynova-settings.json") is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, SettingsJson.Serialize(_settings.Current));
            ShowStatus($"Settings exported to {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"Export failed: {ex.Message}", error: true);
        }
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (Shell is null || await Shell.PickOpenFileAsync() is not { } path)
        {
            return;
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"Import failed: {ex.Message}", error: true);
            return;
        }

        await ImportJsonAsync(json);
    }

    /// <summary>Replaces all settings with <paramref name="json"/> when it is a valid Keynova settings file.</summary>
    public async Task<bool> ImportJsonAsync(string json)
    {
        if (SettingsJson.Deserialize(json) is not { } imported)
        {
            ShowStatus("That file is not a valid Keynova settings file. Nothing was changed.", error: true);
            return false;
        }

        await _settings.UpdateAsync(current => imported with { Ai = imported.Ai.KeepApprovalsFrom(current.Ai) });
        ShowStatus("Settings imported.");
        return true;
    }

    [RelayCommand]
    private void BeginReset() => IsConfirmingReset = true;

    [RelayCommand]
    private void CancelReset() => IsConfirmingReset = false;

    [RelayCommand]
    private async Task ConfirmResetAsync()
    {
        IsConfirmingReset = false;
        await _settings.UpdateAsync(_ => new KeynovaSettings());
        ShowStatus("All settings were reset to their defaults.");
    }

    [RelayCommand]
    private Task OpenRepositoryAsync() => OpenUriAsync(RepositoryUri);

    [RelayCommand]
    private Task OpenLicenseAsync() => OpenUriAsync(new Uri(RepositoryUri, "keynova/blob/development/LICENSE"));

    [RelayCommand]
    private Task OpenThirdPartyNoticesAsync() => OpenUriAsync(new Uri(RepositoryUri, "keynova/blob/development/THIRD-PARTY-NOTICES.txt"));

    public void Dispose()
    {
        FlushSliders();
        _sliderTimer.Dispose();
        LauncherShortcut.Cancel();
        foreach (var row in ApplicationShortcuts)
        {
            row.Editor.Cancel();
        }

        _settings.Changed -= OnSettingsChanged;
        Extensions.Dispose();
        Ai.Dispose();
        if (_schemes is not null)
        {
            _schemes.Changed -= OnSchemesChanged;
        }

        if (_updates is not null)
        {
            _updates.Changed -= OnUpdateChecked;
        }

        _appShortcuts.StatusChanged -= OnShortcutStatusChanged;
        _launcherHotkey.StatusChanged -= OnLauncherStatusChanged;
        _catalog.IndexChanged -= OnIndexChanged;
        _usage.Changed -= OnStorageChanged;
        _aliases.Changed -= OnStorageChanged;
    }

    /// <summary>Writes pending slider values now.</summary>
    public void FlushSliders()
    {
        double width, height, offset, opacity;
        lock (_sliderGate)
        {
            if (!_sliderPending)
            {
                return;
            }

            _sliderPending = false;
            (width, height, offset, opacity) = (_windowWidth, _maxWindowHeight, _verticalOffsetPercent, _opacityPercent);
        }

        _ = _settings.UpdateAsync(s => s with
        {
            Appearance = s.Appearance with
            {
                WindowWidth = width,
                MaxWindowHeight = height,
                VerticalOffset = offset / 100,
                Opacity = opacity / 100,
            },
        });
    }

    // ── Internals ─────────────────────────────────────────────────────────────

    private void Update(Func<KeynovaSettings, KeynovaSettings> change, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        _ = UpdateCoreAsync(change);
        OnPropertyChanged(property);
    }

    private async Task UpdateCoreAsync(Func<KeynovaSettings, KeynovaSettings> change)
    {
        try
        {
            await _settings.UpdateAsync(change);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving settings failed");
            RunOnUi(() => ShowStatus($"Settings could not be saved: {ex.Message}", error: true));
        }
    }

    private void SetSlider(ref double field, double value, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        lock (_sliderGate)
        {
            if (field.Equals(value))
            {
                return;
            }

            field = value;
            _sliderPending = true;
        }

        OnPropertyChanged(property);
        _sliderTimer.Change(SliderDelay, Timeout.InfiniteTimeSpan);
    }

    private void MoveFavorite(FavoriteRow row, int delta) => Update(s =>
    {
        var list = s.Favorites.ToList();
        var index = list.IndexOf(row.Id);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= list.Count)
        {
            return s;
        }

        (list[index], list[target]) = (list[target], list[index]);
        return s with { Favorites = list };
    });

    private async Task OpenFolderAsync(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            if (Shell is not null)
            {
                await Shell.OpenFolderAsync(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"Couldn't open {path}: {ex.Message}", error: true);
        }
    }

    private async Task OpenUriAsync(Uri uri)
    {
        if (Shell is not null)
        {
            await Shell.OpenUriAsync(uri);
        }
    }

    private void ShowStatus(string message, bool error = false)
    {
        StatusMessage = message;
        StatusIsError = error;
    }

    private string? AppName(string applicationId) => _catalog.FindApplication(applicationId)?.DisplayName;

    private static string Label(string text) =>
        Shortcut.TryParse(text, out var shortcut) ? shortcut.ToDisplayString(Shortcut.CurrentPlatform) : text;

    private async Task<string?> SaveLauncherShortcutAsync(Shortcut shortcut)
    {
        var previous = _settings.Current.Shortcuts.LauncherShortcut;
        await _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { LauncherShortcut = shortcut.ToString(), LauncherShortcutEnabled = true } });
        if (_launcherHotkey.Status is { IsRegistered: true })
        {
            ShowStatus($"{shortcut.ToDisplayString(Shortcut.CurrentPlatform)} now opens Keynova.");
            return null;
        }

        if (_launcherHotkey.Status is { Status: HotkeyRegistrationStatus.Unsupported })
        {
            // Apps can't register shortcuts here (Wayland); keep the choice, the status line says how to bind it.
            return null;
        }

        var error = _launcherHotkey.Status?.Error ?? "The shortcut could not be registered.";
        await _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { LauncherShortcut = previous } });
        return error;
    }

    private async Task<string?> SaveApplicationShortcutAsync(ApplicationShortcutRow row, Shortcut shortcut)
    {
        var previous = _settings.Current.Shortcuts.Applications.FirstOrDefault(a => a.ApplicationId == row.ApplicationId);
        var entry = (previous ?? new ApplicationShortcut
        {
            ApplicationId = row.ApplicationId,
            ActivateExisting = row.ActivateExisting,
            RunAsAdministrator = row.RunAsAdministrator,
            Arguments = row.Arguments,
        }) with { Shortcut = shortcut.ToString(), Enabled = true };

        await _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = ReplaceEntry(s.Shortcuts.Applications, row.ApplicationId, entry) } });
        if (_appShortcuts.StatusFor(row.ApplicationId) is { IsRegistered: true })
        {
            ShowStatus($"{shortcut.ToDisplayString(Shortcut.CurrentPlatform)} now opens {row.Name}.");
            return null;
        }

        var error = _appShortcuts.StatusFor(row.ApplicationId)?.Error ?? "The shortcut could not be registered.";
        await _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = ReplaceEntry(s.Shortcuts.Applications, row.ApplicationId, previous) } });
        return error;
    }

    private static IReadOnlyList<ApplicationShortcut> ReplaceEntry(IReadOnlyList<ApplicationShortcut> entries, string applicationId, ApplicationShortcut? replacement)
    {
        var list = entries.Where(e => e.ApplicationId != applicationId).ToList();
        if (replacement is not null)
        {
            list.Add(replacement);
        }

        return list;
    }

    private void UpdateEntry(string applicationId, Func<ApplicationShortcut, ApplicationShortcut> change) =>
        _ = UpdateCoreAsync(s => s with
        {
            Shortcuts = s.Shortcuts with
            {
                Applications = s.Shortcuts.Applications.Select(a => a.ApplicationId == applicationId ? change(a) : a).ToArray(),
            },
        });

    /// <summary>Adds a row for <paramref name="choice"/> (or reuses its row) and starts recording its shortcut.</summary>
    public void AddApplicationShortcut(ApplicationChoice choice)
    {
        var existing = ApplicationShortcuts.FirstOrDefault(r => r.ApplicationId == choice.Id);
        if (existing is not null)
        {
            existing.Editor.Begin();
            return;
        }

        var row = CreateRow(choice.Id, choice.Name, null);
        row.Enabled = true;
        row.ActivateExisting = true;
        ApplicationShortcuts.Add(row);
        OnPropertyChanged(nameof(HasApplicationShortcuts));
        row.Editor.Begin();
    }

    private ApplicationShortcutRow CreateRow(string applicationId, string name, ApplicationShortcut? entry)
    {
        ApplicationShortcutRow? row = null;
        var editor = new ShortcutEditorViewModel(
            entry?.Shortcut,
            s => ApplicationShortcutManager.FindConflict(_settings.Current, s, applicationId, AppName),
            s => SaveApplicationShortcutAsync(row!, s));
        row = new ApplicationShortcutRow(applicationId, name, editor);
        Track(editor);
        ApplyEntry(row, entry);
        editor.Ended += (_, _) =>
        {
            // A new row that never got a shortcut is dropped when recording is cancelled.
            if (!row.IsSaved && editor.Current is null)
            {
                ApplicationShortcuts.Remove(row);
                OnPropertyChanged(nameof(HasApplicationShortcuts));
            }
        };
        row.PropertyChanged += (_, e) =>
        {
            if (!row.IsSaved || _loading)
            {
                return;
            }

            switch (e.PropertyName)
            {
                case nameof(ApplicationShortcutRow.Enabled):
                    UpdateEntry(row.ApplicationId, a => a with { Enabled = row.Enabled });
                    break;
                case nameof(ApplicationShortcutRow.ActivateExisting):
                    UpdateEntry(row.ApplicationId, a => a with { ActivateExisting = row.ActivateExisting });
                    break;
                case nameof(ApplicationShortcutRow.RunAsAdministrator):
                    UpdateEntry(row.ApplicationId, a => a with { RunAsAdministrator = row.RunAsAdministrator });
                    break;
                case nameof(ApplicationShortcutRow.Arguments):
                    var arguments = string.IsNullOrWhiteSpace(row.Arguments) ? null : row.Arguments.Trim();
                    UpdateEntry(row.ApplicationId, a => a with { Arguments = arguments });
                    break;
            }
        };
        return row;
    }

    private bool _loading;

    private void ApplyEntry(ApplicationShortcutRow row, ApplicationShortcut? entry)
    {
        _loading = true;
        try
        {
            row.IsSaved = entry is not null;
            if (entry is not null)
            {
                row.Enabled = entry.Enabled;
                row.ActivateExisting = entry.ActivateExisting;
                row.RunAsAdministrator = entry.RunAsAdministrator;
                row.Arguments = entry.Arguments;
                row.Editor.Reset(entry.Shortcut);
            }

            var status = _appShortcuts.StatusFor(row.ApplicationId);
            row.IsRegistered = status?.IsRegistered ?? false;
            row.Status = entry is null ? "Press a key combination" : !entry.Enabled ? "Disabled"
                : status is null ? "Not registered" : status.IsRegistered ? "Registered" : status.Error ?? "Not registered";
        }
        finally
        {
            _loading = false;
        }
    }

    private void Track(ShortcutEditorViewModel editor)
    {
        editor.Started += (_, _) =>
        {
            // Only one field records at a time. Snapshot first: cancelling an unsaved row removes it.
            foreach (var other in ApplicationShortcuts.Select(r => r.Editor).Append(LauncherShortcut).Where(e => e != editor).ToArray())
            {
                other.Cancel();
            }

            RecordingStarted?.Invoke(this, EventArgs.Empty);
            OnPropertyChanged(nameof(ActiveRecorder));
        };
        editor.Ended += (_, _) =>
        {
            RecordingEnded?.Invoke(this, EventArgs.Empty);
            OnPropertyChanged(nameof(ActiveRecorder));
        };
    }

    private void LoadFromSettings(KeynovaSettings settings)
    {
        lock (_sliderGate)
        {
            if (!_sliderPending)
            {
                _windowWidth = settings.Appearance.WindowWidth;
                _maxWindowHeight = settings.Appearance.MaxWindowHeight;
                _verticalOffsetPercent = Math.Round(settings.Appearance.VerticalOffset * 100);
                _opacityPercent = Math.Round(settings.Appearance.Opacity * 100);
            }
        }

        LauncherShortcut.Reset(settings.Shortcuts.LauncherShortcut);

        // Shortcut rows: update in place so a row being recorded keeps its state.
        var entries = settings.Shortcuts.Applications.ToDictionary(a => a.ApplicationId, StringComparer.Ordinal);
        foreach (var row in ApplicationShortcuts.ToArray())
        {
            if (entries.TryGetValue(row.ApplicationId, out var entry))
            {
                ApplyEntry(row, entry);
            }
            else if (row.IsSaved)
            {
                ApplicationShortcuts.Remove(row);
            }
        }

        foreach (var entry in settings.Shortcuts.Applications)
        {
            if (ApplicationShortcuts.All(r => r.ApplicationId != entry.ApplicationId))
            {
                ApplicationShortcuts.Add(CreateRow(entry.ApplicationId, AppName(entry.ApplicationId) ?? entry.ApplicationId, entry));
            }
        }

        _loading = true;
        try
        {
            var disabled = new HashSet<string>(settings.DisabledCommands, StringComparer.Ordinal);
            foreach (var row in Commands)
            {
                row.Enabled = !disabled.Contains(row.Id);
            }
        }
        finally
        {
            _loading = false;
        }

        LoadStorageRows();
        CommandSettings?.Load(settings);
        Replace(AdditionalDirectories, settings.AdditionalApplicationDirectories);
        Replace(Favorites, settings.Favorites.Select(id => new FavoriteRow(id, _catalog.FindItem(id)?.Title ?? id)));
        AssignableApplications = _catalog.Applications
            .Select(a => new ApplicationChoice(a.Id, a.DisplayName))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        UpdateIndexStatus();

        // Every simple property reads straight from the settings.
        OnPropertyChanged(string.Empty);
    }

    private void LoadStorageRows()
    {
        Replace(AliasRows, _aliases.Snapshot
            .Select(p => new AliasRow(p.Key, _catalog.FindItem(p.Key)?.Title ?? p.Key, p.Value))
            .OrderBy(r => r.Alias, StringComparer.Ordinal));
        OnPropertyChanged(nameof(HasAliases));
        OnPropertyChanged(nameof(UsageSummary));
        OnPropertyChanged(nameof(HasUsage));
    }

    private void OnStorageChanged(object? sender, EventArgs e) => RunOnUi(LoadStorageRows);

    private void UpdateIndexStatus() =>
        IndexStatus = !_catalog.HasIndexedOnce ? "Indexing…"
            : _catalog.Applications.Count == 1 ? "1 application indexed" : $"{_catalog.Applications.Count} applications indexed";

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        var list = items.ToList();
        if (target.SequenceEqual(list))
        {
            return;
        }

        target.Clear();
        foreach (var item in list)
        {
            target.Add(item);
        }
    }

    private void OnSettingsChanged(object? sender, KeynovaSettings settings) => RunOnUi(() => LoadFromSettings(settings));

    private void OnShortcutStatusChanged(object? sender, EventArgs e) => RunOnUi(() =>
    {
        foreach (var row in ApplicationShortcuts)
        {
            ApplyEntry(row, _settings.Current.Shortcuts.Applications.FirstOrDefault(a => a.ApplicationId == row.ApplicationId));
        }

        OnPropertyChanged(nameof(ShortcutDiagnostics));
    });

    private void OnLauncherStatusChanged(object? sender, HotkeyRegistration? status) => RunOnUi(() =>
    {
        OnPropertyChanged(nameof(LauncherShortcutStatus));
        OnPropertyChanged(nameof(LauncherShortcutHasProblem));
        OnLauncherShortcutErrorChanged();
        OnPropertyChanged(nameof(ShortcutDiagnostics));
    });

    private void OnLauncherShortcutErrorChanged()
    {
        OnPropertyChanged(nameof(LauncherShortcutError));
        OnPropertyChanged(nameof(HasLauncherShortcutError));
    }

    private void OnIndexChanged(object? sender, EventArgs e) => RunOnUi(() => LoadFromSettings(_settings.Current));

    private void RunOnUi(Action action)
    {
        if (_ui.CheckAccess())
        {
            action();
        }
        else
        {
            _ui.Post(action);
        }
    }
}
