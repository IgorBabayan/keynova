using Keynova.Application.Actions;
using Keynova.Application.Catalog;
using Keynova.Application.Search;
using Keynova.Domain.Applications;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Application;

[TestClass]
public sealed class ActionServiceTests
{
    private readonly FakeLauncher _launcher = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly InMemorySettingsService _settings = new();

    private readonly FakeActivation _activation = new();

    private ActionService CreateService() => new(_launcher, TestOpeners.Create(_launcher, _activation), _clipboard, _settings);

    private static SearchItem AppItem(AppEntry app) => new()
    {
        Id = ApplicationCatalog.ItemIdFor(app),
        Title = app.DisplayName,
        Kind = SearchItemKind.Application,
        Payload = app,
    };

    private static SearchItem CommandItem(IKeynovaCommand command) => new()
    {
        Id = ApplicationCatalog.ItemIdFor(command),
        Title = command.Title,
        Kind = SearchItemKind.Command,
        Payload = command,
    };

    [TestMethod]
    public void ApplicationActions_ListOpenFirstAndRunAsAdministratorSecond()
    {
        var actions = CreateService().GetActions(AppItem(TestApps.Sample[0]));

        CollectionAssert.AreEqual(
            new[] { ActionIds.Open, ActionIds.RunAsAdministrator, ActionIds.OpenNewInstance, ActionIds.OpenLocation, ActionIds.CopyPath, ActionIds.CopyName, ActionIds.CopyId, ActionIds.AddFavorite },
            actions.Select(a => a.Id).ToArray());
        Assert.AreEqual(ActionService.PrimaryShortcut, actions[0].Shortcut);
        Assert.AreEqual(ActionService.SecondaryShortcut, actions[1].Shortcut);
        Assert.IsNull(actions[2].Shortcut);
    }

    [TestMethod]
    public void UnsupportedActions_AreHidden()
    {
        _launcher.Elevatable = false;
        _launcher.Revealable = false;

        var ids = CreateService().GetActions(AppItem(TestApps.Sample[0])).Select(a => a.Id).ToList();

        CollectionAssert.DoesNotContain(ids, ActionIds.RunAsAdministrator);
        CollectionAssert.DoesNotContain(ids, ActionIds.OpenLocation);
    }

    [TestMethod]
    public async Task Open_LaunchesWithoutElevation()
    {
        var app = TestApps.Sample[1];
        var outcome = await CreateService().GetActions(AppItem(app))[0].Execute(CancellationToken.None);

        Assert.AreEqual(ActionStatus.Success, outcome.Status);
        Assert.AreEqual((app, false), _launcher.Launches.Single());
    }

    [TestMethod]
    public async Task RunAsAdministrator_LaunchesElevated()
    {
        var app = TestApps.Sample[1];
        var action = CreateService().GetActions(AppItem(app)).Single(a => a.Id == ActionIds.RunAsAdministrator);

        await action.Execute(CancellationToken.None);

        Assert.IsTrue(_launcher.Launches.Single().Elevated);
    }

    [TestMethod]
    public async Task CancelledElevation_IsReportedAsCancelled()
    {
        _launcher.NextResult = LaunchResult.Cancelled;
        var action = CreateService().GetActions(AppItem(TestApps.Sample[1])).Single(a => a.Id == ActionIds.RunAsAdministrator);

        Assert.AreEqual(ActionStatus.Cancelled, (await action.Execute(CancellationToken.None)).Status);
    }

    [TestMethod]
    public async Task LaunchFailures_CarryTheError()
    {
        _launcher.NextResult = LaunchResult.Failed("File not found");

        var outcome = await CreateService().GetActions(AppItem(TestApps.Sample[1]))[0].Execute(CancellationToken.None);

        Assert.AreEqual(ActionStatus.Failed, outcome.Status);
        Assert.AreEqual("File not found", outcome.Message);
    }

    [TestMethod]
    public async Task OpenLocation_RevealsTheApplication()
    {
        var app = TestApps.Sample[2];
        await CreateService().GetActions(AppItem(app)).Single(a => a.Id == ActionIds.OpenLocation).Execute(CancellationToken.None);

        Assert.AreSame(app, _launcher.Reveals.Single());
    }

    [TestMethod]
    public async Task CopyActions_PutPathOrNameOnTheClipboard()
    {
        var app = TestApps.Sample[5];
        var actions = CreateService().GetActions(AppItem(app));

        await actions.Single(a => a.Id == ActionIds.CopyPath).Execute(CancellationToken.None);
        Assert.AreEqual(app.ExecutablePath, _clipboard.Text);

        await actions.Single(a => a.Id == ActionIds.CopyName).Execute(CancellationToken.None);
        Assert.AreEqual("Visual Studio Code", _clipboard.Text);
    }

    [TestMethod]
    public async Task CopyId_CopiesTheIdentifierUsedByTheCommandLine()
    {
        var app = TestApps.Sample[3];
        await CreateService().GetActions(AppItem(app)).Single(a => a.Id == ActionIds.CopyId).Execute(CancellationToken.None);

        Assert.AreEqual(app.Id, _clipboard.Text);
    }

    [TestMethod]
    public async Task CopyPath_FallsBackToTheLaunchTarget()
    {
        var app = TestApps.Create("Advertised App");
        await CreateService().GetActions(AppItem(app)).Single(a => a.Id == ActionIds.CopyPath).Execute(CancellationToken.None);

        Assert.AreEqual(app.LaunchTarget, _clipboard.Text);
    }

    [TestMethod]
    public async Task Favorites_CanBeAddedAndRemoved()
    {
        var item = AppItem(TestApps.Sample[0]);
        var service = CreateService();

        await service.GetActions(item).Single(a => a.Id == ActionIds.AddFavorite).Execute(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { item.Id }, _settings.Current.Favorites.ToArray());

        var remove = service.GetActions(item).Single(a => a.Id == ActionIds.RemoveFavorite);
        Assert.IsFalse(remove.HidesLauncher);
        await remove.Execute(CancellationToken.None);
        Assert.IsEmpty(_settings.Current.Favorites);
    }

    [TestMethod]
    public async Task FavoriteActions_CarryTheFavoriteShortcutAndReportTheChange()
    {
        var item = AppItem(TestApps.Sample[0]);
        var service = CreateService();

        var add = service.GetActions(item).Single(a => a.Id == ActionIds.AddFavorite);
        Assert.AreEqual(ActionService.FavoriteShortcut, add.Shortcut);
        Assert.AreEqual("D", ActionService.FavoriteShortcut.Key);
        Assert.AreEqual(new ActionOutcome(ActionStatus.Success, "Added to Favorites."), await add.Execute(CancellationToken.None));

        var remove = service.GetActions(item).Single(a => a.Id == ActionIds.RemoveFavorite);
        Assert.AreEqual(ActionService.FavoriteShortcut, remove.Shortcut);
        Assert.AreEqual(new ActionOutcome(ActionStatus.Success, "Removed from Favorites."), await remove.Execute(CancellationToken.None));
    }

    [TestMethod]
    public void FavoriteShortcut_IsNotReplacedByTheSecondaryShortcut()
    {
        var command = new FakeCommand("test.cmd", "Do Things");
        var actions = CreateService().GetActions(CommandItem(command));

        Assert.AreEqual(ActionIds.AddFavorite, actions[1].Id);
        Assert.AreEqual(ActionService.FavoriteShortcut, actions[1].Shortcut);
    }

    [TestMethod]
    public async Task CommandActions_RunTheCommand()
    {
        var command = new FakeCommand("test.cmd", "Do Things", hidesLauncher: false) { Result = CommandResult.Success("Done!") };
        var actions = CreateService().GetActions(CommandItem(command));

        Assert.AreEqual(ActionIds.RunCommand, actions[0].Id);
        Assert.IsFalse(actions[0].HidesLauncher);
        var outcome = await actions[0].Execute(CancellationToken.None);

        Assert.AreEqual(1, command.Runs);
        Assert.AreEqual(new ActionOutcome(ActionStatus.Success, "Done!"), outcome);
    }

    [TestMethod]
    public async Task FailedCommands_AreReportedAsFailures()
    {
        var command = new FakeCommand("test.fail", "Fail") { Result = CommandResult.Failed("Nope") };

        var outcome = await CreateService().GetActions(CommandItem(command))[0].Execute(CancellationToken.None);

        Assert.AreEqual(ActionOutcome.Failed("Nope"), outcome);
    }
}
