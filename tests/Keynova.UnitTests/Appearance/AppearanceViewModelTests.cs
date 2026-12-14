using Keynova.Application.Settings;
using Keynova.Application.Updates;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Tests.Shared;
using Keynova.UnitTests.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Appearance;

[TestClass]
public sealed class AppearanceViewModelTests
{
    private sealed class FixedChecker(UpdateCheckResult result) : IUpdateChecker
    {
        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(result);
    }

    private static SettingsViewModel Create(SettingsFixture f, UpdateService? updates = null) =>
        new(f.Settings, f.AutoStart, f.Catalog, new Keynova.Application.Catalog.CatalogRefresher(), f.AppShortcuts, f.LauncherHotkey,
            new Keynova.Platform.Abstractions.Fallback.FallbackCapabilityService(), new FakeDirectories(f.Root),
            new Keynova.UnitTests.Presentation.ImmediateUiDispatcher(), NullLogger<SettingsViewModel>.Instance, updates: updates)
        {
            Shell = f.Shell,
        };

    [TestMethod]
    public void EveryChoice_HasAnIconAndSaves()
    {
        using var f = new SettingsFixture();
        var vm = f.ViewModel;

        Assert.IsTrue(vm.Themes.Concat<IChoice>(vm.Positions).Concat(vm.Monitors).Concat(vm.Sizes).Concat(vm.Densities).Concat(vm.LogLevels).Concat(vm.ActivationModes)
            .All(c => c.IconKey != "dot" && c.Label.Length > 0));

        vm.SelectedMonitor = vm.Monitors.Single(m => m.Value == LauncherMonitor.Primary);
        vm.SelectedSize = vm.Sizes.Single(s => s.Value == InterfaceSize.Larger);
        vm.SelectedDensity = vm.Densities.Single(d => d.Value == ResultDensity.Compact);
        vm.SelectedLogLevel = vm.LogLevels.Single(l => l.Value == LoggingLevel.Warnings);
        vm.FollowSystemMotion = false;
        vm.ShowInTaskbar = true;

        var appearance = f.Settings.Current.Appearance;
        Assert.AreEqual((LauncherMonitor.Primary, InterfaceSize.Larger, ResultDensity.Compact, false, true),
            (appearance.Monitor, appearance.Size, appearance.Density, appearance.FollowSystemMotion, appearance.ShowInTaskbar));
        Assert.AreEqual(LoggingLevel.Warnings, f.Settings.Current.Diagnostics.LogLevel);
    }

    [TestMethod]
    public void AccentSelection_StaysSelectedAcrossRebuilds()
    {
        using var f = new SettingsFixture();
        var vm = f.ViewModel;

        vm.SelectedAccent = vm.Accents.Single(a => a.Value == AccentColor.Pink);

        Assert.AreEqual(AccentColor.Pink, f.Settings.Current.Appearance.Accent);
        CollectionAssert.Contains(vm.Accents.ToList(), vm.SelectedAccent, "a fresh list still contains the selection");
        Assert.AreEqual("Pink", vm.AccentName);
        Assert.IsTrue(vm.Accents.Single(a => a.Value == AccentColor.System).IsSystem);
    }

    [TestMethod]
    public async Task CheckingForUpdates_ShowsTheAnswerAndTheDownloadLink()
    {
        using var f = new SettingsFixture();
        var updates = new UpdateService(new FixedChecker(new UpdateCheckResult(UpdateStatus.Available, "Keynova 0.2.0 is available (you have 0.1.0).", "0.2.0", new Uri("https://github.com/IgorBabayan/keynova/releases/tag/v0.2.0"))));
        using var vm = Create(f, updates);
        Assert.IsTrue(vm.CanCheckForUpdates);
        Assert.IsFalse(vm.HasUpdateStatus);

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.AreEqual("Keynova 0.2.0 is available (you have 0.1.0).", vm.UpdateStatus);
        Assert.IsTrue(vm.IsUpdateAvailable);
        await vm.OpenDownloadPageCommand.ExecuteAsync(null);
        Assert.AreEqual("https://github.com/IgorBabayan/keynova/releases/tag/v0.2.0", f.Shell.OpenedUris.Single().AbsoluteUri);

        vm.CheckForUpdatesAutomatically = true;
        Assert.IsTrue(f.Settings.Current.Updates.CheckAutomatically);
    }

    private sealed class Installer(UpdateInstallResult result, bool canInstall = true) : IUpdateInstaller
    {
        public bool CanInstall => canInstall;

        public List<string> Statuses { get; } = [];

        public SettingsViewModel? ViewModel { get; set; }

        public Task<UpdateInstallResult> InstallAsync(string version, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            progress?.Report(42);
            Statuses.Add(ViewModel!.UpdateStatus!);
            Statuses.Add(ViewModel.CheckForUpdatesCommand.CanExecute(null) ? "check enabled" : "check disabled");
            return Task.FromResult(result);
        }
    }

    private sealed class Lifetime : Keynova.Application.Launcher.IAppLifetime
    {
        public int Shutdowns { get; private set; }

        public void Shutdown() => Shutdowns++;
    }

    private static UpdateService Available(IUpdateInstaller? installer, Keynova.Application.Launcher.IAppLifetime? lifetime = null) =>
        new(new FixedChecker(new UpdateCheckResult(UpdateStatus.Available, "Keynova 0.3.7 is available (you have 0.3.5).", "0.3.7", new Uri("https://github.com/IgorBabayan/keynova/releases/tag/v0.3.7"))),
            installer: installer, lifetime: lifetime);

    [TestMethod]
    public async Task AnInstallableCopy_OffersDownloadAndInstall_InsteadOfTheReleasePage()
    {
        using var f = new SettingsFixture();
        using var installable = Create(f, Available(new Installer(new(true, "ok"))));
        using var portable = Create(f, Available(new Installer(new(true, "ok"), canInstall: false)));
        Assert.IsFalse(installable.ShowInstallUpdate, "nothing found yet");

        await installable.CheckForUpdatesCommand.ExecuteAsync(null);
        await portable.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.IsTrue(installable.ShowInstallUpdate);
        Assert.IsFalse(installable.ShowDownloadPage);
        Assert.IsFalse(portable.ShowInstallUpdate);
        Assert.IsTrue(portable.ShowDownloadPage);
    }

    [TestMethod]
    public async Task DownloadAndInstall_ShowsProgress_ThenKeynovaQuits()
    {
        using var f = new SettingsFixture();
        var installer = new Installer(new(true, "Installing Keynova 0.3.7. Keynova restarts when it's done."));
        var lifetime = new Lifetime();
        using var vm = Create(f, Available(installer, lifetime));
        installer.ViewModel = vm;
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        await vm.InstallUpdateCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { "Downloading Keynova 0.3.7… 42%", "check disabled" }, installer.Statuses);
        Assert.AreEqual("Installing Keynova 0.3.7. Keynova restarts when it's done.", vm.UpdateStatus);
        Assert.AreEqual(1, lifetime.Shutdowns);
        Assert.IsTrue(vm.IsInstallingUpdate, "stays busy while Keynova quits");
        Assert.IsFalse(vm.InstallUpdateCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task AFailedInstall_IsShown_AndCanBeTriedAgain()
    {
        using var f = new SettingsFixture();
        var lifetime = new Lifetime();
        var installer = new Installer(new(false, "The download of Keynova 0.3.7 is damaged (its checksum doesn't match). Please try again."));
        using var vm = Create(f, Available(installer, lifetime));
        installer.ViewModel = vm;
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        await vm.InstallUpdateCommand.ExecuteAsync(null);

        StringAssert.Contains(vm.UpdateStatus, "damaged");
        Assert.AreEqual(0, lifetime.Shutdowns);
        Assert.IsFalse(vm.IsInstallingUpdate);
        Assert.IsTrue(vm.InstallUpdateCommand.CanExecute(null));
        Assert.IsTrue(vm.CheckForUpdatesCommand.CanExecute(null));
    }

    [TestMethod]
    public void WithoutAnUpdateService_TheSectionIsHidden()
    {
        using var f = new SettingsFixture();

        Assert.IsFalse(f.ViewModel.CanCheckForUpdates);
        Assert.IsFalse(f.ViewModel.CanInstallUpdate);
    }
}
