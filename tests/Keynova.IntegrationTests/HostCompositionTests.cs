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
            typeof(IWindowActivationService), typeof(IWindowSwitcherService), typeof(IProcessService), typeof(IAutoStartService), typeof(Keynova.Application.Applications.ApplicationShortcutManager),
            typeof(Keynova.Application.Applications.ApplicationOpener), typeof(ShortcutRecorderViewModel), typeof(TrayController),
            typeof(Keynova.Application.Launcher.ISettingsWindow), typeof(SettingsWindowController), typeof(Keynova.Presentation.ViewModels.Settings.SettingsViewModel),
            typeof(Keynova.Application.Launcher.IAppDirectories), typeof(Keynova.Application.Storage.IUsageStore),
            typeof(Keynova.Application.Storage.IAliasStore), typeof(Keynova.Application.Storage.IApplicationCache),
            typeof(ISecretStore), typeof(Keynova.Application.Ai.AiService), typeof(Keynova.Application.Ai.ApiKeyResolver),
            typeof(Keynova.Extensions.BuiltIn.SnippetPaster), typeof(Keynova.Extensions.BuiltIn.EmojiLibrary), typeof(Keynova.Application.Reminders.ReminderService), typeof(Keynova.Application.Reminders.IReminderStore),
            typeof(Keynova.Application.Conversion.ExchangeRates), typeof(Keynova.Application.Conversion.IExchangeRateSource),
            typeof(Keynova.Application.Ai.IAiClient), typeof(Keynova.Application.Ai.IKeePassXCClient), typeof(Keynova.Application.Ai.IKeyCommandRunner),
            typeof(ISystemSettingsService), typeof(Keynova.Extensions.BuiltIn.SystemSettingsLibrary),
            typeof(Keynova.Application.Updates.UpdateService), typeof(Keynova.Application.Updates.IUpdateInstaller),
        ];

        foreach (var type in required)
        {
            Assert.IsNotNull(services.GetRequiredService(type), type.Name);
        }
    }

    [TestMethod]
    public void ABuildFromSource_DoesNotOfferToInstallUpdates()
    {
        using var temp = new TempDirectory();
        using var host = Program.BuildHost([], new AppPaths(temp.Combine("config"), temp.Combine("data"), temp.Combine("logs")));

        Assert.IsFalse(host.Services.GetRequiredService<Keynova.Application.Updates.UpdateService>().CanInstall, "the test host is neither installed nor an AppImage");
    }

    [TestMethod]
    public void BuiltInCommands_AreRegistered()
    {
        using var temp = new TempDirectory();
        using var host = Program.BuildHost([], new AppPaths(temp.Combine("config"), temp.Combine("data"), temp.Combine("logs")));

        var ids = host.Services.GetRequiredService<ICommandRegistry>().Commands.Select(c => c.Id).ToArray();

        CollectionAssert.AreEquivalent(
            new[]
            {
                "keynova.settings", "keynova.reindex", "keynova.toggle-launch-at-login", "keynova.quit",
                "keynova.search-files", "keynova.clipboard-history", "keynova.system-information", "keynova.switch-windows",
                "keynova.search-snippets", "keynova.create-snippet", "keynova.search-emoji", "keynova.kill-process", "keynova.timers-reminders",
                "keynova.system-settings",
                "keynova.lock", "keynova.sleep", "keynova.sign-out", "keynova.restart", "keynova.shut-down",
                "keynova.ask-ai",
            },
            ids);

        var providers = host.Services.GetRequiredService<Keynova.Application.Search.InlineResultService>().Providers.Select(p => p.Id).ToArray();
        CollectionAssert.AreEqual(
            new[] { "keynova.calculator", "keynova.unit-converter", "keynova.currency-converter", "keynova.emoji-shortcodes", "keynova.timers", "keynova.colors", "keynova.open-url", "keynova.search-shortcuts", "keynova.quick-links", "keynova.web-search", "keynova.ask-ai-search" },
            providers,
            "calculation first, then unit and currency conversions and emoji shortcodes; search shortcuts before Quick Links; the web search stays the first fallback, Ask AI comes after it");
        Assert.IsInstanceOfType<Keynova.Presentation.Services.LauncherController>(host.Services.GetRequiredService<Keynova.Application.Launcher.ICommandPresenter>());
        Assert.AreEqual(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || (OperatingSystem.IsLinux() && Keynova.Platform.Linux.LinuxSession.Current.IsX11), host.Services.GetRequiredService<Keynova.Platform.Abstractions.IPasteService>().IsSupported);
        Assert.IsNotNull(host.Services.GetRequiredService<Keynova.Platform.Abstractions.IAlertSoundService>(), "timers and reminders can play the system's sound");
    }

    [TestMethod]
    public void OnThisPlatform_UnsupportedCommandsAreHiddenNotFaked()
    {
        using var temp = new TempDirectory();
        using var host = Program.BuildHost([], new AppPaths(temp.Combine("config"), temp.Combine("data"), temp.Combine("logs")));
        var commands = host.Services.GetRequiredService<ICommandRegistry>().Commands;
        var catalog = host.Services.GetRequiredService<Keynova.Application.Catalog.ApplicationCatalog>();

        foreach (var command in commands)
        {
            var indexed = catalog.FindItem(Keynova.Application.Catalog.ApplicationCatalog.ItemIdFor(command)) is not null;
            Assert.AreEqual(command.IsAvailable, indexed, command.Id);
            if (!command.IsAvailable)
            {
                Assert.IsFalse(string.IsNullOrEmpty(command.UnavailableReason), command.Id);
            }
        }

        Assert.AreEqual(OperatingSystem.IsWindows() || (OperatingSystem.IsLinux() && Keynova.Platform.Linux.LinuxSession.Current.IsX11),
            commands.Single(c => c.Id == "keynova.switch-windows").IsAvailable, "Windows and X11 only, for now");
        Assert.AreEqual(OperatingSystem.IsWindows() || OperatingSystem.IsLinux(), commands.Single(c => c.Id == "keynova.kill-process").IsAvailable, "Windows and Linux, for now");

        if (OperatingSystem.IsMacOS())
        {
            Assert.IsTrue(commands.Single(c => c.Id == "keynova.shut-down").IsAvailable, "asks loginwindow through osascript");
            Assert.IsTrue(commands.Single(c => c.Id == "keynova.clipboard-history").IsAvailable);
        }

        if (OperatingSystem.IsLinux())
        {
            Assert.AreEqual(Directory.Exists("/run/systemd/system"), commands.Single(c => c.Id == "keynova.shut-down").IsAvailable, "power actions go through systemd");
            Assert.AreEqual(Keynova.Platform.Linux.LinuxSession.Current.IsX11, commands.Single(c => c.Id == "keynova.clipboard-history").IsAvailable, "clipboard history needs X11");
        }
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

        StringAssert.StartsWith(
            platform.PlatformName,
            OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux");
        if (OperatingSystem.IsLinux())
        {
            Assert.IsInstanceOfType<Keynova.Platform.Linux.LinuxCapabilityService>(platform);
            Assert.IsInstanceOfType<Keynova.Platform.Linux.LinuxApplicationDiscoveryService>(host.Services.GetRequiredService<IApplicationDiscoveryService>());
            Assert.IsInstanceOfType<Keynova.Platform.Linux.LinuxSecretStore>(host.Services.GetRequiredService<ISecretStore>());
        }

        if (OperatingSystem.IsWindows())
        {
            Assert.IsInstanceOfType<Keynova.Platform.Windows.WindowsSecretStore>(host.Services.GetRequiredService<ISecretStore>());
        }

        if (OperatingSystem.IsMacOS())
        {
            Assert.IsInstanceOfType<Keynova.Platform.MacOS.MacCapabilityService>(platform);
            Assert.IsInstanceOfType<Keynova.Platform.MacOS.MacApplicationDiscoveryService>(host.Services.GetRequiredService<IApplicationDiscoveryService>());
            Assert.IsInstanceOfType<Keynova.Platform.MacOS.MacSecretStore>(host.Services.GetRequiredService<ISecretStore>());
        }
    }
}
