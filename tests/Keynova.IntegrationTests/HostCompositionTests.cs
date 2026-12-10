using Keynova.Application.Actions;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Launcher;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Desktop;
using Keynova.Infrastructure;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class HostCompositionTests
{
    [TestMethod]
    public void EveryServiceResolves_WithoutCycles()
    {
        using var temp = new TempDirectory();
        using var host = Program.BuildHost([], new AppPaths(temp.Combine("config"), temp.Combine("data"), temp.Combine("logs")));
        var services = host.Services;

        Type[] required =
        [
            typeof(ISettingsService), typeof(ApplicationCatalog), typeof(ISearchService), typeof(ICommandRegistry),
            typeof(IActionService), typeof(LauncherHotkeyCoordinator), typeof(ILauncherController), typeof(IAppLifetime),
            typeof(IApplicationDiscoveryService), typeof(IApplicationLauncher), typeof(IApplicationIconProvider),
            typeof(IGlobalHotkeyService), typeof(IWindowPlacementService), typeof(IPlatformCapabilityService),
            typeof(IClipboardService), typeof(LauncherViewModel), typeof(LauncherController), typeof(IIconCache),
            typeof(IWindowActivationService), typeof(IAutoStartService), typeof(Keynova.Application.Applications.ApplicationShortcutManager),
            typeof(Keynova.Application.Applications.ApplicationOpener), typeof(ShortcutRecorderViewModel), typeof(TrayController),
            typeof(Keynova.Application.Launcher.ISettingsWindow), typeof(SettingsWindowController), typeof(Keynova.Presentation.ViewModels.Settings.SettingsViewModel),
            typeof(Keynova.Application.Launcher.IAppDirectories), typeof(Keynova.Application.Storage.IUsageStore),
            typeof(Keynova.Application.Storage.IAliasStore), typeof(Keynova.Application.Storage.IApplicationCache),
        ];

        foreach (var type in required)
        {
            Assert.IsNotNull(services.GetRequiredService(type), type.Name);
        }
    }

    [TestMethod]
    public void BuiltInCommands_AreRegistered()
    {
        using var temp = new TempDirectory();
        using var host = Program.BuildHost([], new AppPaths(temp.Combine("config"), temp.Combine("data"), temp.Combine("logs")));

        var ids = host.Services.GetRequiredService<ICommandRegistry>().Commands.Select(c => c.Id).ToArray();

        CollectionAssert.AreEquivalent(new[] { "keynova.settings", "keynova.reindex", "keynova.toggle-launch-at-login", "keynova.quit" }, ids);
    }

    [TestMethod]
    public void Storage_IsOneDatabaseBehindAllStores()
    {
        using var temp = new TempDirectory();
        using var host = Program.BuildHost([], new AppPaths(temp.Combine("config"), temp.Combine("data"), temp.Combine("logs")));
        var services = host.Services;

        var database = services.GetRequiredService<Keynova.Infrastructure.Storage.KeynovaDatabase>();
        Assert.AreSame(database, services.GetRequiredService<Keynova.Application.Storage.IUsageStore>());
        Assert.AreSame(database, services.GetRequiredService<Keynova.Application.Storage.IAliasStore>());
        Assert.AreSame(database, services.GetRequiredService<Keynova.Application.Storage.IApplicationCache>());
    }

    [TestMethod]
    public void TheMatchingPlatformIsRegistered()
    {
        using var temp = new TempDirectory();
        using var host = Program.BuildHost([], new AppPaths(temp.Combine("config"), temp.Combine("data"), temp.Combine("logs")));

        var platform = host.Services.GetRequiredService<IPlatformCapabilityService>();

        Assert.AreEqual(
            OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux",
            platform.PlatformName);
    }
}
