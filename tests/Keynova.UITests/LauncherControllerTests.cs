using Keynova.Platform.Abstractions.Fallback;
using Keynova.Presentation.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UITests;

[TestClass]
public sealed class LauncherControllerTests
{
    [TestMethod]
    public void HidingTheLauncher_HandsFocusBack() => HeadlessSetup.Run(() =>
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
        Assert.AreEqual(1, ui.Activation.FocusReturns, "on macOS this hides Keynova so the previous app is active again");

        controller.Hide();
        LauncherUi.Pump();
        Assert.AreEqual(1, ui.Activation.FocusReturns, "only when a visible launcher was hidden");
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
}
