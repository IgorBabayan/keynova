using Avalonia.Headless;
using Avalonia.Input;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Launcher;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Abstractions.Fallback;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Presentation.Views;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UITests;

/// <summary>A settings window wired to test doubles, shown in the headless platform.</summary>
internal sealed class SettingsUi : IDisposable
{
    private sealed class NoLauncher : ILauncherController
    {
        public void Show()
        {
        }

        public void Hide()
        {
        }

        public void Toggle()
        {
        }
    }

    private sealed class Directories : IAppDirectories
    {
        // Fixed on every OS so screenshots are identical everywhere; nothing opens these paths in UI tests.
        public string SettingsFile => "/home/igor/.config/keynova/settings.json";

        public string LogDirectory => "/home/igor/.local/state/keynova/logs";
    }

    private sealed class SupportedAutoStart : IAutoStartService
    {
        public bool Enabled { get; set; } = true;

        public bool IsSupported => true;

        public bool IsEnabled() => Enabled;

        public void SetEnabled(bool enabled) => Enabled = enabled;
    }

    private sealed class WindowsLikeCapabilities : IPlatformCapabilityService
    {
        public string PlatformName => "Windows";

        public IReadOnlyList<PlatformCapability> GetCapabilities() =>
        [
            new(CapabilityIds.ApplicationDiscovery, "Application discovery", CapabilityStatus.Available, "Start Menu shortcuts and configured folders"),
            new(CapabilityIds.StoreApplications, "Microsoft Store apps", CapabilityStatus.NotImplemented, "Packaged apps without a Start Menu shortcut are not indexed yet."),
            new(CapabilityIds.GlobalHotkeys, "Global shortcuts", CapabilityStatus.Available, "RegisterHotKey"),
        ];
    }

    public SettingsUi(Func<IAutoStartService>? autoStart = null)
    {
        var refresher = new CatalogRefresher();
        Catalog = new ApplicationCatalog(Discovery, new CommandRegistry([]), Settings, refresher, NullLogger<ApplicationCatalog>.Instance);
        Catalog.RefreshAsync().GetAwaiter().GetResult();
        AppShortcuts = new ApplicationShortcutManager(Hotkeys, Settings, Catalog, TestOpeners.Create(new FakeLauncher()), NullLogger<ApplicationShortcutManager>.Instance);
        AppShortcuts.Start();
        LauncherHotkey = new LauncherHotkeyCoordinator(Hotkeys, Settings, new NoLauncher(), NullLogger<LauncherHotkeyCoordinator>.Instance);
        LauncherHotkey.Start();
        AutoStart = autoStart?.Invoke() ?? new SupportedAutoStart();
        ViewModel = new SettingsViewModel(Settings, AutoStart, Catalog, refresher, AppShortcuts, LauncherHotkey,
            new WindowsLikeCapabilities(), new Directories(), new AvaloniaUiDispatcher(), NullLogger<SettingsViewModel>.Instance,
            new CommandRegistry(
            [
                new FakeCommand("keynova.settings", "Open Settings", "settings"),
                new FakeCommand("keynova.reindex", "Rebuild Application Index", "refresh"),
                new FakeCommand("keynova.toggle-launch-at-login", "Toggle Launch at Login", "power"),
                new FakeCommand("keynova.quit", "Quit Keynova", "power"),
            ]),
            Usage,
            Aliases);
        Window = new SettingsWindow(ViewModel);
        Window.Closed += (_, _) => _closed = true;
        Window.Show();
        LauncherUi.Pump();
    }

    public FakeDiscoveryService Discovery { get; } = new();

    public InMemorySettingsService Settings { get; } = new();

    public FakeHotkeyService Hotkeys { get; } = new();

    public Keynova.Application.Storage.InMemoryUsageStore Usage { get; } = new();

    public Keynova.Application.Storage.InMemoryAliasStore Aliases { get; } = new();

    public IAutoStartService AutoStart { get; }

    public ApplicationCatalog Catalog { get; }

    public ApplicationShortcutManager AppShortcuts { get; }

    public LauncherHotkeyCoordinator LauncherHotkey { get; }

    public SettingsViewModel ViewModel { get; }

    public SettingsWindow Window { get; }

    public void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.KeyPressQwerty(key, modifiers);
        if (!_closed)
        {
            // The key press may have closed the window (Escape).
            Window.KeyReleaseQwerty(key, modifiers);
        }

        LauncherUi.Pump();
    }

    public void Show(SettingsSection section)
    {
        ViewModel.Navigate(section);
        LauncherUi.Pump();
    }

    private bool _closed;

    public void Dispose()
    {
        if (!_closed)
        {
            Window.Close();
        }

        AppShortcuts.Dispose();
        LauncherHotkey.Dispose();
        Catalog.Dispose();
        LauncherUi.Pump();
    }
}
