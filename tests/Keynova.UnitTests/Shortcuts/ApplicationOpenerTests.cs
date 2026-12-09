using Keynova.Application.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Shortcuts;

[TestClass]
public sealed class ApplicationOpenerTests
{
    private readonly FakeLauncher _launcher = new();
    private readonly FakeActivation _activation = new();
    private readonly Keynova.Domain.Applications.AppEntry _app = TestApps.Create("Visual Studio Code", "Code.exe");

    [TestMethod]
    public async Task RunningApplications_AreActivatedInsteadOfStartedAgain()
    {
        _activation.Running.Add(_app.Id);

        var result = await TestOpeners.Create(_launcher, _activation).OpenAsync(_app, new OpenOptions(PreferExistingWindow: true));

        Assert.AreEqual(LaunchResult.Success, result);
        Assert.AreSame(_app, _activation.Activated.Single());
        Assert.IsEmpty(_launcher.Launches);
    }

    [TestMethod]
    public async Task NotRunning_Launches()
    {
        await TestOpeners.Create(_launcher, _activation).OpenAsync(_app, new OpenOptions(true));

        Assert.AreEqual((_app, false), _launcher.Launches.Single());
    }

    [TestMethod]
    public async Task NewInstance_IgnoresRunningWindows()
    {
        _activation.Running.Add(_app.Id);

        await TestOpeners.Create(_launcher, _activation).OpenAsync(_app, new OpenOptions(PreferExistingWindow: false));

        Assert.IsEmpty(_activation.Activated);
        Assert.HasCount(1, _launcher.Launches);
    }

    [TestMethod]
    public async Task Elevation_AlwaysStartsANewElevatedInstance()
    {
        _activation.Running.Add(_app.Id);

        await TestOpeners.Create(_launcher, _activation).OpenAsync(_app, new OpenOptions(true, Elevated: true));

        Assert.IsEmpty(_activation.Activated);
        Assert.IsTrue(_launcher.Launches.Single().Elevated);
    }

    [TestMethod]
    public async Task Arguments_GoToTheExecutableSeparately()
    {
        _activation.Running.Add(_app.Id);

        await TestOpeners.Create(_launcher, _activation).OpenAsync(_app, new OpenOptions(true, Arguments: " --new-window \"C:\\My Project\" "));

        var launched = _launcher.Launches.Single().Entry;
        Assert.AreEqual(_app.ExecutablePath, launched.LaunchTarget);
        Assert.AreEqual("--new-window \"C:\\My Project\"", launched.Arguments);
        Assert.IsEmpty(_activation.Activated);
    }

    [TestMethod]
    public void Arguments_WithoutAKnownExecutable_KeepTheLaunchTarget()
    {
        var advertised = TestApps.Create("Excel");

        var entry = ApplicationOpener.WithArguments(advertised, "book.xlsx");

        Assert.AreEqual(advertised.LaunchTarget, entry.LaunchTarget);
        Assert.AreEqual("book.xlsx", entry.Arguments);
        Assert.AreSame(advertised, ApplicationOpener.WithArguments(advertised, "  "));
    }

    [TestMethod]
    public async Task WithoutActivationSupport_EverythingLaunches()
    {
        _activation.IsSupported = false;
        _activation.Running.Add(_app.Id);
        var opener = TestOpeners.Create(_launcher, _activation);

        await opener.OpenAsync(_app, new OpenOptions(true));

        Assert.IsFalse(opener.CanActivateExisting);
        Assert.HasCount(1, _launcher.Launches);
    }
}
