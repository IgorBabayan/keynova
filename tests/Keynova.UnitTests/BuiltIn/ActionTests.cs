using Keynova.Application.Actions;
using Keynova.Application.Catalog;
using Keynova.Application.Search;
using Keynova.Application.Storage;
using Keynova.Extensions.Abstractions;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class ListItemActionTests
{
    private static ListItem Item(Func<CancellationToken, Task<CommandResult>> run) => new()
    {
        Id = "x",
        Title = "X",
        Actions = [new ItemAction("open", "Open X", "link", run), new ItemAction("copy", "Copy X", "copy", run, HidesLauncher: false)],
    };

    [TestMethod]
    public async Task TransientResults_HaveTheirOwnActionsOnly()
    {
        var settings = new InMemorySettingsService();
        var service = new ActionService(new FakeLauncher(), TestOpeners.Create(new FakeLauncher()), new FakeClipboard(), settings);
        var item = SearchItems.FromListItem(Item(_ => Task.FromResult(CommandResult.ReplaceQuery("gh "))));

        var actions = service.GetActions(item);

        CollectionAssert.AreEqual(new[] { "open", "copy" }, actions.Select(a => a.Id).ToArray(), "no favorites for a calculation");
        Assert.IsTrue(actions[0].HidesLauncher);
        Assert.IsFalse(actions[1].HidesLauncher);
        Assert.IsNotNull(actions[0].Shortcut);
        Assert.AreEqual("gh ", (await actions[0].Execute(CancellationToken.None)).Query);
    }

    [TestMethod]
    public async Task IndexedLinks_CanBeFavoritesAndCountTowardsRanking()
    {
        var settings = new InMemorySettingsService();
        var usage = new InMemoryUsageStore();
        var service = new ActionService(new FakeLauncher(), TestOpeners.Create(new FakeLauncher()), new FakeClipboard(), settings, usage);
        var item = new SearchItem { Id = ApplicationCatalog.LinkIdPrefix + "x", Title = "X", Kind = SearchItemKind.Link, Payload = Item(_ => Task.FromResult(CommandResult.Done)) };

        var actions = service.GetActions(item);
        await actions[0].Execute(CancellationToken.None);
        await actions[1].Execute(CancellationToken.None);

        Assert.AreEqual(ActionIds.AddFavorite, actions[^1].Id);
        Assert.AreEqual(1, usage.Snapshot["link:x"].Count, "opening counts, copying does not");
    }
}
