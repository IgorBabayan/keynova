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

    [TestMethod]
    public void WithoutAnUpdateService_TheSectionIsHidden()
    {
        using var f = new SettingsFixture();

        Assert.IsFalse(f.ViewModel.CanCheckForUpdates);
    }
}
