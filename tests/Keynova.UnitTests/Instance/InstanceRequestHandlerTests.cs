using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Instance;
using Keynova.Application.Launcher;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Instance;

[TestClass]
public sealed class InstanceRequestHandlerTests
{
    private sealed class RecordingLauncher : ILauncherController
    {
        public List<string> Calls { get; } = [];

        public void Show() => Calls.Add("show");

        public void Hide() => Calls.Add("hide");

        public void Toggle() => Calls.Add("toggle");
    }

    private sealed class RecordingLifetime : IAppLifetime
    {
        public int Shutdowns { get; private set; }

        public void Shutdown() => Shutdowns++;
    }

    private readonly RecordingLauncher _window = new();
    private readonly RecordingLifetime _lifetime = new();
    private readonly FakeLauncher _apps = new();
    private readonly FakeDiscoveryService _discovery = new();
    private readonly FakeCommand _command = new("test.hello", "Hello") { Result = CommandResult.Success("Hello!") };
    private ApplicationCatalog _catalog = null!;

    [TestInitialize]
    public void Setup() =>
        _catalog = new ApplicationCatalog(_discovery, new CommandRegistry([_command]), new InMemorySettingsService(), new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance);

    [TestCleanup]
    public void Cleanup() => _catalog.Dispose();

    private readonly FakeActivation _activation = new();
    private readonly InMemorySettingsService _settings = new();

    private readonly FakeSettingsWindow _settingsWindow = new();

    private InstanceRequestHandler Handler() =>
        new(_window, _catalog, TestOpeners.Create(_apps, _activation), _settings, new CommandRegistry([_command]), _lifetime, _settingsWindow, NullLogger<InstanceRequestHandler>.Instance);

    private Task<InstanceReply> Send(InstanceAction action, string? argument = null) =>
        Handler().HandleAsync(new InstanceRequest(action, argument), CancellationToken.None);

    [TestMethod]
    public async Task WindowRequests_ReachTheLauncher()
    {
        await Send(InstanceAction.Start);
        await Send(InstanceAction.Show);
        await Send(InstanceAction.Toggle);
        await Send(InstanceAction.Hide);

        CollectionAssert.AreEqual(new[] { "show", "show", "toggle", "hide" }, _window.Calls);
    }

    [TestMethod]
    public async Task Quit_ShutsDown()
    {
        var reply = await Send(InstanceAction.Quit);

        Assert.IsTrue(reply.Ok);
        Assert.AreEqual(1, _lifetime.Shutdowns);
    }

    [TestMethod]
    public async Task Reindex_ReportsTheCount()
    {
        var reply = await Send(InstanceAction.Reindex);

        Assert.AreEqual(new InstanceReply(true, $"Indexed {_discovery.Apps.Count} applications."), reply);
    }

    [TestMethod]
    public async Task Run_LaunchesByIdentifierWithoutShowingTheLauncher()
    {
        await _catalog.RefreshAsync();

        var reply = await Send(InstanceAction.Run, "test:firefox");

        Assert.IsTrue(reply.Ok, reply.Message);
        Assert.AreEqual("Firefox", _apps.Launches.Single().Entry.DisplayName);
        Assert.IsFalse(_apps.Launches.Single().Elevated);
        Assert.IsEmpty(_window.Calls);
    }

    [TestMethod]
    public async Task Run_AcceptsSearchItemIdsAndExactNames()
    {
        await _catalog.RefreshAsync();

        await Send(InstanceAction.Run, "app:test:terminal");
        await Send(InstanceAction.Run, "visual studio code");

        CollectionAssert.AreEqual(new[] { "Terminal", "Visual Studio Code" }, _apps.Launches.Select(l => l.Entry.DisplayName).ToArray());
    }

    [TestMethod]
    [DataRow("org.gnome.Calculator")]
    [DataRow("org.gnome.Calculator.desktop")]
    [DataRow("xdg:org.gnome.Calculator.desktop")]
    [DataRow("ORG.GNOME.CALCULATOR")]
    public void FindApplication_AcceptsDesktopFileIds(string key)
    {
        var apps = new[] { TestApps.Create("Calculator", "gnome-calculator") with { Id = "xdg:org.gnome.Calculator.desktop" } };

        Assert.AreEqual("Calculator", InstanceRequestHandler.FindApplication(apps, key)?.DisplayName);
    }

    [TestMethod]
    public void FindApplication_RefusesAmbiguousNames()
    {
        var apps = new[] { TestApps.Create("Python", "py312.exe") with { Id = "a" }, TestApps.Create("Python", "py313.exe") with { Id = "b" } };

        Assert.IsNull(InstanceRequestHandler.FindApplication(apps, "Python"));
        Assert.AreEqual("b", InstanceRequestHandler.FindApplication(apps, "B")!.Id);
    }

    [TestMethod]
    public async Task Run_ExplainsUnknownApplications()
    {
        await _catalog.RefreshAsync();

        var reply = await Send(InstanceAction.Run, "nope");

        Assert.IsFalse(reply.Ok);
        StringAssert.Contains(reply.Message, "Copy Application ID");
    }

    [TestMethod]
    public async Task Run_WaitsForTheFirstIndex()
    {
        var pending = Send(InstanceAction.Run, "test:discord");
        Assert.IsFalse(pending.IsCompleted);

        await _catalog.RefreshAsync();
        var reply = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(reply.Ok, reply.Message);
    }

    [TestMethod]
    public async Task Run_GivesUpWhenIndexingTakesTooLong()
    {
        var previous = InstanceRequestHandler.IndexWait;
        InstanceRequestHandler.IndexWait = TimeSpan.FromMilliseconds(50);
        try
        {
            var reply = await Send(InstanceAction.Run, "test:discord");

            Assert.IsFalse(reply.Ok);
            StringAssert.Contains(reply.Message, "still being indexed");
        }
        finally
        {
            InstanceRequestHandler.IndexWait = previous;
        }
    }

    [TestMethod]
    public async Task Run_ReportsLaunchFailures()
    {
        await _catalog.RefreshAsync();
        _apps.NextResult = LaunchResult.Failed("Couldn't open Discord: access denied");

        var reply = await Send(InstanceAction.Run, "test:discord");

        Assert.AreEqual(InstanceReply.Fail("Couldn't open Discord: access denied"), reply);
    }

    [TestMethod]
    public async Task Command_RunsByIdentifier()
    {
        var reply = await Send(InstanceAction.Command, "test.hello");
        var prefixed = await Send(InstanceAction.Command, "cmd:test.hello");

        Assert.AreEqual(new InstanceReply(true, "Hello!"), reply);
        Assert.IsTrue(prefixed.Ok);
        Assert.AreEqual(2, _command.Runs);
    }

    [TestMethod]
    public async Task UnknownCommands_ListTheAvailableOnes()
    {
        var reply = await Send(InstanceAction.Command, "nope");

        Assert.IsFalse(reply.Ok);
        StringAssert.Contains(reply.Message, "test.hello");
    }

    [TestMethod]
    public async Task Settings_OpensTheSettingsWindow()
    {
        var reply = await Send(InstanceAction.Settings);

        Assert.IsTrue(reply.Ok);
        Assert.AreEqual(1, _settingsWindow.Shows);
        Assert.IsEmpty(_window.Calls, "the launcher stays hidden");
    }

    [TestMethod]
    public async Task HandlerFailures_BecomeReplies()
    {
        var reply = await new InstanceRequestHandler(new ThrowingLauncher(), _catalog, TestOpeners.Create(_apps), _settings, new CommandRegistry([]), _lifetime, _settingsWindow, NullLogger<InstanceRequestHandler>.Instance)
            .HandleAsync(new InstanceRequest(InstanceAction.Show), CancellationToken.None);

        Assert.AreEqual(InstanceReply.Fail("boom"), reply);
    }

    private sealed class ThrowingLauncher : ILauncherController
    {
        public void Show() => throw new InvalidOperationException("boom");

        public void Hide()
        {
        }

        public void Toggle()
        {
        }
    }
}

[TestClass]
public sealed class InstanceRunActivationTests
{
    [TestMethod]
    public async Task Run_BringsARunningApplicationForward()
    {
        var discovery = new FakeDiscoveryService();
        var settings = new InMemorySettingsService();
        using var catalog = new ApplicationCatalog(discovery, new CommandRegistry([]), settings, new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance);
        await catalog.RefreshAsync();
        var launcher = new FakeLauncher();
        var activation = new FakeActivation();
        activation.Running.Add("test:terminal");
        var handler = new InstanceRequestHandler(new NoWindow(), catalog, TestOpeners.Create(launcher, activation), settings, new CommandRegistry([]), new NoLifetime(), new FakeSettingsWindow(), NullLogger<InstanceRequestHandler>.Instance);

        var reply = await handler.HandleAsync(new InstanceRequest(InstanceAction.Run, "test:terminal"), CancellationToken.None);

        Assert.IsTrue(reply.Ok);
        Assert.HasCount(1, activation.Activated);
        Assert.IsEmpty(launcher.Launches);
    }

    private sealed class NoWindow : ILauncherController
    {
        public void Show()
        {
        }

        public void Hide()
        {
        }

        public void Toggle()
        {
        }
    }

    private sealed class NoLifetime : IAppLifetime
    {
        public void Shutdown()
        {
        }
    }
}
