using Avalonia;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Abstractions.Fallback;
using Keynova.Platform.Windows;
using Keynova.Platform.Windows.Discovery;
using Keynova.Presentation.Controls;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Windows;

[TestClass]
public sealed class PackagedAppTests
{
    [TestMethod]
    [DataRow("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")]
    [DataRow("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App")]
    [DataRow("windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel")]
    [DataRow("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify")]
    public void PackagedAppIds_AreRecognised(string id)
    {
        Assert.IsTrue(PackagedApps.IsPackagedAppId(id));
    }

    [TestMethod]
    [DataRow("{6D809377-6AF0-444B-8957-A3773F02200E}\\Git\\git-bash.exe", DisplayName = "desktop apps are found via the Start Menu")]
    [DataRow("Microsoft.Windows.Explorer")]
    [DataRow("Chrome")]
    [DataRow("Foo_8wekyb3d8bbwe!App\" --evil")]
    [DataRow("Foo_8wekyb3d8bbwe!App & calc")]
    [DataRow("Foo_8wekyb3d8bbwe!App\\..\\x")]
    [DataRow("Foo_short!App")]
    [DataRow("")]
    [DataRow(null)]
    public void OtherIds_AreRejected(string? id)
    {
        Assert.IsFalse(PackagedApps.IsPackagedAppId(id));
        Assert.IsNull(PackagedApps.ToEntry("Name", id));
    }

    [TestMethod]
    public void Entries_LaunchThroughTheAppsFolder()
    {
        var entry = PackagedApps.ToEntry(" Calculator ", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")!;

        Assert.AreEqual("msix:microsoft.windowscalculator_8wekyb3d8bbwe!app", entry.Id);
        Assert.AreEqual("Calculator", entry.DisplayName);
        Assert.AreEqual(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", entry.LaunchTarget);
        Assert.AreEqual(ApplicationSource.Store, entry.Source);
        CollectionAssert.AreEqual(new[] { "Microsoft", "WindowsCalculator" }, entry.Keywords.ToArray());
        Assert.IsNull(entry.ExecutablePath, "packaged apps are never matched to windows by path");
        Assert.IsNull(PackagedApps.ToEntry("  ", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"));
    }

    [TestMethod]
    public void Merging_PrefersStartMenuEntriesWithTheSameName()
    {
        var startMenu = new[] { new AppEntry { Id = "win:a", DisplayName = "Windows Terminal", LaunchTarget = "a.lnk" } };
        var packaged = new[]
        {
            PackagedApps.ToEntry("windows terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App")!,
            PackagedApps.ToEntry("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")!,
            PackagedApps.ToEntry("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")!,
        };

        var merged = PackagedApps.Merge(startMenu, packaged);

        CollectionAssert.AreEqual(new[] { "Windows Terminal", "Calculator" }, merged.Select(a => a.DisplayName).ToArray());
        Assert.AreSame(startMenu, PackagedApps.Merge(startMenu, []));
    }

    [TestMethod]
    public void PackagedApps_AreNeverElevatedOrRevealed()
    {
        var launcher = new WindowsApplicationLauncher(NullLogger<WindowsApplicationLauncher>.Instance);
        var entry = PackagedApps.ToEntry("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")!;

        Assert.IsFalse(launcher.CanElevate(entry));
        Assert.IsFalse(launcher.CanRevealLocation(entry));
    }

    [TestMethod]
    public void ShellImages_AreUnpremultiplied()
    {
        // BGRA: a half-transparent pure red pixel stored premultiplied, plus opaque and empty pixels.
        var premultiplied = new byte[] { 0, 0, 128, 128, 10, 20, 30, 255, 0, 0, 0, 0 };
        var straight = IconPixels.Unpremultiply(premultiplied);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 128, 10, 20, 30, 255, 0, 0, 0, 0 }, straight);

        var alreadyStraight = new byte[] { 0, 0, 255, 128 };
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 128 }, IconPixels.Unpremultiply(alreadyStraight), "colour above alpha means straight already");
    }

    [TestMethod]
    public async Task Fallback_CannotPaste()
    {
        var paste = new FallbackPasteService();

        Assert.IsFalse(paste.IsSupported);
        Assert.AreEqual(LaunchStatus.Failed, (await paste.PasteAsync(CancellationToken.None)).Status);
    }
}

[TestClass]
public sealed class IconCenteringTests
{
    [TestMethod]
    public void NarrowIcons_AreCentredInTheirBox()
    {
        // The calculator outline: 13 wide, 17 tall, drawn in a 15 × 15 box.
        var matrix = IconPath.Fit(new Rect(5.5, 3.5, 13, 17), new Size(15, 15));
        var topLeft = new Point(5.5, 3.5).Transform(matrix);
        var bottomRight = new Point(18.5, 20.5).Transform(matrix);

        Assert.AreEqual(0, topLeft.Y, 1e-9);
        Assert.AreEqual(15, bottomRight.Y, 1e-9);
        Assert.AreEqual(15 - bottomRight.X, topLeft.X, 1e-9, "equal space left and right");
        Assert.IsGreaterThan(1, topLeft.X);
    }

    [TestMethod]
    public void SquareIcons_FillTheBoxAsBefore()
    {
        var matrix = IconPath.Fit(new Rect(3.5, 3.5, 17, 17), new Size(16, 16));

        Assert.AreEqual(new Point(0, 0), new Point(3.5, 3.5).Transform(matrix));
        Assert.AreEqual(16, new Point(20.5, 20.5).Transform(matrix).X, 1e-9);
    }

    [TestMethod]
    public void EmptyBounds_LeaveTheGeometryAlone()
    {
        Assert.AreEqual(Matrix.Identity, IconPath.Fit(default, new Size(16, 16)));
        Assert.AreEqual(Matrix.Identity, IconPath.Fit(new Rect(0, 0, 10, 10), default));
    }
}

[TestClass]
public sealed class MonitorAreaTests
{
    [TestMethod]
    public void WorkAreaAndDpi_AreConverted()
    {
        var work = new Keynova.Platform.Windows.Native.WindowNative.RECT { Left = -2560, Top = 40, Right = 0, Bottom = 1440 };

        Assert.AreEqual(new MonitorArea(-2560, 40, 2560, 1400, 1.5), WindowsWindowPlacementService.ToMonitorArea(work, 144));
        Assert.AreEqual(1.0, WindowsWindowPlacementService.ToMonitorArea(work, 0)!.Value.Scaling, "unknown DPI");
    }

    [TestMethod]
    public void EmptyWorkArea_IsNoMonitor()
    {
        Assert.IsNull(WindowsWindowPlacementService.ToMonitorArea(default, 96));
    }

    [TestMethod]
    public void OnWindows_AMonitorIsAlwaysFound()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Reads the monitors of Windows.");
            return;
        }

        var placement = new WindowsWindowPlacementService();
        Assert.IsNotNull(placement.GetMonitorArea(null), "the primary monitor");
        Assert.IsNotNull(placement.GetMonitorArea(new ScreenPoint(-100_000, -100_000)), "the nearest one to a point outside every monitor");
    }
}
