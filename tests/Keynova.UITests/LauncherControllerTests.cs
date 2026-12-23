using Avalonia;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Abstractions.Fallback;
using Keynova.Presentation.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UITests;

[TestClass]
public sealed class LauncherControllerTests
{
    [TestMethod]
    public void HidingTheLauncher_HidesItsWindow() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        using var controller = new LauncherController(
            ui.ViewModel, ui.Settings, new FallbackWindowPlacementService(), ui.Catalog, new SyntheticIconCache(),
            new AvaloniaUiDispatcher(), NullLogger<LauncherController>.Instance, ui.Activation);
        controller.Initialize(show: true);
        LauncherUi.Pump();

        controller.Hide();
        LauncherUi.Pump();
        Assert.IsFalse(controller.Window!.IsVisible);

        controller.Hide();
        LauncherUi.Pump();
        Assert.IsFalse(controller.Window.IsVisible, "hiding it again changes nothing");
        controller.Window.Close();
    });

    [TestMethod]
    public void ShowingTheLauncher_AsksThePlatformToFocusIt() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        using var controller = new LauncherController(
            ui.ViewModel, ui.Settings, new FallbackWindowPlacementService(), ui.Catalog, new SyntheticIconCache(),
            new AvaloniaUiDispatcher(), NullLogger<LauncherController>.Instance, ui.Activation);
        controller.Initialize(show: false);
        LauncherUi.Pump();
        Assert.IsEmpty(ui.Activation.FocusRequests, "nothing to focus while hidden");

        controller.Show();
        LauncherUi.Pump();
        Assert.HasCount(1, ui.Activation.FocusRequests, "on X11 the window manager may refuse Avalonia's own activation");
        Assert.AreEqual(controller.Window!.TryGetPlatformHandle()?.Handle ?? 0, ui.Activation.FocusRequests[0]);

        controller.Hide();
        LauncherUi.Pump();
        controller.Toggle();
        LauncherUi.Pump();
        Assert.HasCount(2, ui.Activation.FocusRequests, "every time it is shown");
        controller.Window.Close();
    });

    [TestMethod]
    public void ShowingTheLauncher_CentresItOnTheMonitorThePlatformReports() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var placement = new FakePlacement { Cursor = new ScreenPoint(3000, 500), Area = new MonitorArea(2560, 0, 2560, 1392, 1) };
        using var controller = Create(ui, placement);
        controller.Initialize(show: true);
        LauncherUi.Pump();

        var window = controller.Window!;
        Assert.AreEqual(new ScreenPoint(3000, 500), placement.Asked, "the monitor with the cursor");
        Assert.AreEqual(2560 + ((2560 - (int)window.Width) / 2), window.Position.X);

        // The displays changed while the launcher was hidden.
        controller.Hide();
        LauncherUi.Pump();
        placement.Area = new MonitorArea(0, 0, 1920, 1032, 1);
        controller.Show();
        LauncherUi.Pump();
        Assert.AreEqual((1920 - (int)window.Width) / 2, window.Position.X);
        window.Close();
    });

    [TestMethod]
    public void LauncherMovedWhileItIsShown_IsPutBackInPlace() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        using var controller = Create(ui, new FakePlacement { Area = new MonitorArea(0, 0, 2560, 1392, 1) });
        controller.Initialize(show: false);
        var window = controller.Window!;
        var moved = false;
        window.Opened += (_, _) =>
        {
            moved = true;
            window.Position = new PixelPoint(208, 208);
        };

        controller.Show();
        LauncherUi.Pump();

        Assert.IsTrue(moved);
        Assert.AreEqual((2560 - (int)window.Width) / 2, window.Position.X);
        window.Close();
    });

    [TestMethod]
    public void WithoutAMonitorFromThePlatform_TheUiFrameworksScreenIsUsed() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        using var controller = Create(ui, new FakePlacement());
        controller.Initialize(show: true);
        LauncherUi.Pump();

        var window = controller.Window!;
        var workArea = window.Screens.Primary!.WorkingArea;
        Assert.AreEqual(workArea.X + ((workArea.Width - (int)window.Width) / 2), window.Position.X);
        window.Close();
    });

    private static LauncherController Create(LauncherUi ui, IWindowPlacementService placement) => new(
        ui.ViewModel, ui.Settings, placement, ui.Catalog, new SyntheticIconCache(),
        new AvaloniaUiDispatcher(), NullLogger<LauncherController>.Instance, ui.Activation);

    private sealed class FakePlacement : IWindowPlacementService
    {
        public ScreenPoint? Cursor { get; init; }

        public MonitorArea? Area { get; set; }

        public ScreenPoint? Asked { get; private set; }

        public ScreenPoint? GetCursorPosition() => Cursor;

        public MonitorArea? GetMonitorArea(ScreenPoint? point)
        {
            Asked = point;
            return Area;
        }
    }
}
