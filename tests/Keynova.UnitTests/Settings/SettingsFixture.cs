using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Launcher;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Abstractions.Fallback;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Tests.Shared;
using Keynova.UnitTests.Presentation;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Settings;

internal sealed class FakeAutoStart : IAutoStartService
{
    public bool Enabled { get; set; }

    public bool IsSupported { get; set; } = true;

    public Exception? Failure { get; set; }

    public bool IsEnabled() => Enabled;

    public void SetEnabled(bool enabled)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Enabled = enabled;
    }
}

internal sealed class FakeApplicationMenu : IApplicationMenuService
{
    public bool Enabled { get; set; }

    public bool IsSupported { get; set; } = true;

    public Exception? Failure { get; set; }

    public bool IsEnabled() => Enabled;

    public void SetEnabled(bool enabled)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Enabled = enabled;
    }
}

internal sealed class FakeAdminShortcuts : IAdminShortcutService
{
    public bool IsSupported { get; set; } = true;

    public LaunchResult Result { get; set; } = LaunchResult.Success;

    public List<bool> Requests { get; } = [];

    public Task<LaunchResult> SetEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        Requests.Add(enabled);
        return Task.FromResult(Result);
    }
}

internal sealed class FakeShell : ISettingsShell
{
    public List<string> OpenedFolders { get; } = [];

    public List<Uri> OpenedUris { get; } = [];

    public string? FolderToPick { get; set; }

    public string? SavePath { get; set; }

    public string? OpenPath { get; set; }

    public Task OpenFolderAsync(string path)
    {
        OpenedFolders.Add(path);
        return Task.CompletedTask;
    }

    public Task OpenUriAsync(Uri uri)
    {
        OpenedUris.Add(uri);
        return Task.CompletedTask;
    }

    public Task<string?> PickFolderAsync(string title) => Task.FromResult(FolderToPick);

    public Task<string?> PickSaveFileAsync(string suggestedName) => Task.FromResult(SavePath);

    public Task<string?> PickOpenFileAsync() => Task.FromResult(OpenPath);
}

internal sealed class FakeDirectories(string root) : IAppDirectories
{
    public string SettingsFile => Path.Combine(root, "config", "settings.json");

    public string LogDirectory => Path.Combine(root, "logs");
}

internal sealed class SettingsFixture : IDisposable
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

    public SettingsFixture(bool index = true)
    {
        Root = Path.Combine(Path.GetTempPath(), "keynova-settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        var refresher = new CatalogRefresher();
        Catalog = new ApplicationCatalog(Discovery, new CommandRegistry([]), Settings, refresher, NullLogger<ApplicationCatalog>.Instance);
        if (index)
        {
            Catalog.RefreshAsync().GetAwaiter().GetResult();
        }

        AppShortcuts = new ApplicationShortcutManager(Hotkeys, Settings, Catalog, TestOpeners.Create(new FakeLauncher()), NullLogger<ApplicationShortcutManager>.Instance);
        AppShortcuts.Start();
        LauncherHotkey = new LauncherHotkeyCoordinator(Hotkeys, Settings, new NoLauncher(), NullLogger<LauncherHotkeyCoordinator>.Instance);
        LauncherHotkey.Start();
        ViewModel = new SettingsViewModel(Settings, AutoStart, Catalog, refresher, AppShortcuts, LauncherHotkey,
            new FallbackCapabilityService(), new FakeDirectories(Root), new ImmediateUiDispatcher(), NullLogger<SettingsViewModel>.Instance,
            adminShortcuts: AdminShortcuts, applicationMenu: ApplicationMenu)
        {
            Shell = Shell,
        };
        ViewModel.RecordingStarted += (_, _) => RecordingStarts++;
        ViewModel.RecordingEnded += (_, _) => RecordingEnds++;
    }

    public string Root { get; }

    public FakeDiscoveryService Discovery { get; } = new();

    public InMemorySettingsService Settings { get; } = new();

    public FakeHotkeyService Hotkeys { get; } = new();

    public FakeAutoStart AutoStart { get; } = new();

    public FakeAdminShortcuts AdminShortcuts { get; } = new();

    public FakeApplicationMenu ApplicationMenu { get; } = new();

    public FakeShell Shell { get; } = new();

    public ApplicationCatalog Catalog { get; }

    public ApplicationShortcutManager AppShortcuts { get; }

    public LauncherHotkeyCoordinator LauncherHotkey { get; }

    public SettingsViewModel ViewModel { get; }

    public int RecordingStarts { get; private set; }

    public int RecordingEnds { get; private set; }

    public void Dispose()
    {
        ViewModel.Dispose();
        AppShortcuts.Dispose();
        LauncherHotkey.Dispose();
        Catalog.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
