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
        Assert.IsNull(await new FallbackIconProvider().GetIconAsync(app, 32, CancellationToken.None));
        Assert.IsNull(new FallbackWindowPlacementService().GetCursorPosition());
        Assert.IsTrue(new FallbackCapabilityService().GetCapabilities().All(c => c.Status == CapabilityStatus.NotImplemented));
    }
}
