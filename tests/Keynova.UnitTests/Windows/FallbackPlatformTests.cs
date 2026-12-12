using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Abstractions.Fallback;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Windows;

[TestClass]
public sealed class FallbackPlatformTests
{
    [TestMethod]
    public async Task Fallbacks_ReportUnsupportedInsteadOfPretending()
    {
        var app = TestApps.Sample[0];
        var launcher = new FallbackLauncher();
        using var hotkeys = new FallbackHotkeyService();

        Assert.IsEmpty(await new FallbackDiscoveryService().DiscoverAsync([], CancellationToken.None));
        Assert.AreEqual(LaunchStatus.Failed, (await launcher.LaunchAsync(app, false, CancellationToken.None)).Status);
        Assert.IsFalse(launcher.CanElevate(app));
        Assert.IsFalse(hotkeys.IsSupported);
        Assert.AreEqual(HotkeyRegistrationStatus.Unsupported, hotkeys.Register("x", Shortcut.Parse("Alt+Space"), () => { }).Status);
        Assert.IsNull(((IGlobalHotkeyService)hotkeys).CaptureSystemShortcuts(_ => { }), "the window already receives every combination");
        Assert.IsNull(await new FallbackIconProvider().GetIconAsync(app, 32, CancellationToken.None));
        Assert.IsNull(new FallbackWindowPlacementService().GetCursorPosition());
        var capabilities = new FallbackCapabilityService().GetCapabilities();
        Assert.IsTrue(capabilities.Where(c => c.Id is not CapabilityIds.Tray and not CapabilityIds.OpenFiles).All(c => c.Status == CapabilityStatus.NotImplemented));
        Assert.AreEqual(CapabilityStatus.Available, capabilities.Single(c => c.Id == CapabilityIds.OpenFiles).Status, "the shell opens files and links everywhere");
        var power = new FallbackPowerService();
        Assert.IsFalse(Enum.GetValues<PowerAction>().Any(power.IsSupported));
        Assert.AreEqual(LaunchStatus.Failed, (await power.ExecuteAsync(PowerAction.ShutDown, CancellationToken.None)).Status);
        using var clipboard = new FallbackClipboardMonitor();
        Assert.IsFalse(clipboard.IsSupported);
        Assert.IsFalse(clipboard.Start());
        var tray = capabilities.Single(c => c.Id == CapabilityIds.Tray);
        Assert.AreEqual(CapabilityStatus.Limited, tray.Status);
        StringAssert.Contains(tray.Detail, "keynova --quit");
        var sound = new FallbackAlertSoundService();
        Assert.IsFalse(sound.IsSupported);
        sound.Play();
        Assert.AreEqual(CapabilityStatus.NotImplemented, capabilities.Single(c => c.Id == CapabilityIds.AlertSound).Status);
        var adminShortcuts = new FallbackAdminShortcutService();
        Assert.IsFalse(adminShortcuts.IsSupported);
        Assert.AreEqual(LaunchStatus.Failed, (await adminShortcuts.SetEnabledAsync(true, CancellationToken.None)).Status);
    }
}
