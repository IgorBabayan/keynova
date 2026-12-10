using Avalonia.Controls;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Launcher;
using Keynova.Presentation.Services;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UITests;

[TestClass]
public sealed class TrayControllerTests
{
    private sealed class RecordingLauncher : ILauncherController
    {
        public int Shows { get; private set; }

        public void Show() => Shows++;

        public void Hide()
        {
        }

        public void Toggle()
        {
        }
    }

    private sealed class RecordingLifetime : IAppLifetime
    {
        public int Shutdowns { get; private set; }

        public void Shutdown() => Shutdowns++;
    }

    private sealed record Fixture(TrayController Tray, RecordingLauncher Launcher, RecordingLifetime Lifetime, FakeDiscoveryService Discovery, InMemorySettingsService Settings, ApplicationCatalog Catalog, FakeSettingsWindow SettingsWindow) : IDisposable
    {
        public void Dispose()
        {
            Tray.Dispose();
            Catalog.Dispose();
        }
    }

    private static Fixture Create()
    {
        var discovery = new FakeDiscoveryService();
        var settings = new InMemorySettingsService();
        var refresher = new CatalogRefresher();
        var catalog = new ApplicationCatalog(discovery, new CommandRegistry([]), settings, refresher, NullLogger<ApplicationCatalog>.Instance);
        var launcher = new RecordingLauncher();
        var lifetime = new RecordingLifetime();
        var settingsWindow = new FakeSettingsWindow();
        var tray = new TrayController(launcher, refresher, lifetime, settingsWindow, settings, new AvaloniaUiDispatcher(), NullLogger<TrayController>.Instance);
        return new Fixture(tray, launcher, lifetime, discovery, settings, catalog, settingsWindow);
    }

    private static NativeMenuItem Item(TrayController tray, string header) =>
        tray.Menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == header);

    [TestMethod]
    public void Menu_OffersOnlyWorkingItems() => HeadlessSetup.Run(() =>
    {
        using var f = Create();

        var headers = f.Tray.Menu.Items.Select(i => i is NativeMenuItemSeparator ? "-" : ((NativeMenuItem)i).Header).ToArray();

        CollectionAssert.AreEqual(new[] { TrayController.OpenHeader, TrayController.SettingsHeader, TrayController.ReindexHeader, "-", TrayController.QuitHeader }, headers);
    });

    [TestMethod]
    public void Open_ShowsTheLauncher() => HeadlessSetup.Run(() =>
    {
        using var f = Create();

        Item(f.Tray, TrayController.OpenHeader).Command!.Execute(null);

        Assert.AreEqual(1, f.Launcher.Shows);
    });

    [TestMethod]
    public void Settings_OpensTheSettingsWindow() => HeadlessSetup.Run(() =>
    {
        using var f = Create();

        Item(f.Tray, TrayController.SettingsHeader).Command!.Execute(null);

        Assert.AreEqual(1, f.SettingsWindow.Shows);
    });

    [TestMethod]
    public void Quit_EndsTheProcess() => HeadlessSetup.Run(() =>
    {
        using var f = Create();

        Item(f.Tray, TrayController.QuitHeader).Command!.Execute(null);

        Assert.AreEqual(1, f.Lifetime.Shutdowns);
    });

    [TestMethod]
    public void Reindex_RediscoversApplications() => HeadlessSetup.Run(async () =>
    {
        using var f = Create();

        var command = (CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)Item(f.Tray, TrayController.ReindexHeader).Command!;
        await command.ExecuteAsync(null);

        Assert.AreEqual(1, f.Discovery.Calls);
        Assert.HasCount(f.Discovery.Apps.Count, f.Catalog.Applications);
    });

    [TestMethod]
    public void Attach_CreatesAVisibleIconThatFollowsTheSetting() => HeadlessSetup.Run(async () =>
    {
        using var f = Create();

        f.Tray.Attach(Avalonia.Application.Current!);
        Assert.IsNotNull(f.Tray.Icon);
        Assert.IsTrue(f.Tray.Icon.IsVisible);
        Assert.AreEqual("Keynova", f.Tray.Icon.ToolTipText);
        Assert.IsNotNull(f.Tray.Icon.Icon, "the icon asset is embedded");

        await f.Settings.UpdateAsync(s => s with { General = s.General with { ShowTrayIcon = false } });
        LauncherUi.Pump();
        Assert.IsFalse(f.Tray.Icon.IsVisible);
    });

    [TestMethod]
    public void Dispose_IsIdempotentAndHidesTheIcon() => HeadlessSetup.Run(() =>
    {
        var f = Create();
        f.Tray.Attach(Avalonia.Application.Current!);

        f.Tray.Dispose();
        f.Tray.Dispose();

        Assert.IsFalse(f.Tray.Icon!.IsVisible);
        f.Catalog.Dispose();
    });
}
