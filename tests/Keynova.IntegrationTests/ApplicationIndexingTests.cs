using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class ApplicationIndexingTests
{
    [TestMethod]
    public async Task DiscoveredApplications_AreSearchableAfterRefresh()
    {
        using var catalog = Create(out _);
        var search = new SearchService(catalog);

        Assert.IsEmpty(search.Search("code", 5).Where(h => h.Item.Kind == SearchItemKind.Application));
        await catalog.RefreshAsync();

        Assert.AreEqual("Visual Studio Code", search.Search("code", 5)[0].Item.Title);
    }

    [TestMethod]
    public async Task Refresh_AnnouncesIndexingStartAndEnd()
    {
        using var catalog = Create(out _);
        var states = new List<bool>();
        catalog.IndexChanged += (_, _) => states.Add(catalog.IsIndexing);

        await catalog.RefreshAsync();

        CollectionAssert.AreEqual(new[] { true, false }, states);
    }

    [TestMethod]
    public async Task InstalledApplicationChanges_TriggerAReindex()
    {
        using var catalog = Create(out var discovery);
        await catalog.RefreshAsync();
        var reindexed = new TaskCompletionSource();
        catalog.IndexChanged += (_, _) =>
        {
            if (!catalog.IsIndexing && catalog.Applications.Count == 1)
            {
                reindexed.TrySetResult();
            }
        };

        discovery.Apps = [TestApps.Create("Brand New App", "new.exe")];
        discovery.RaiseChanged();

        await reindexed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("Brand New App", new SearchService(catalog).Search("brand", 1)[0].Item.Title);
    }

    [TestMethod]
    public async Task RemovedApplications_DisappearFromSearch()
    {
        using var catalog = Create(out var discovery);
        await catalog.RefreshAsync();

        discovery.Apps = discovery.Apps.Where(a => a.DisplayName != "Discord").ToList();
        await catalog.RefreshAsync();

        Assert.IsNull(catalog.FindItem("app:test:discord"));
        Assert.IsEmpty(new SearchService(catalog).Search("discord", 5));
    }

    [TestMethod]
    public async Task ConcurrentRefreshes_DoNotOverlap()
    {
        using var catalog = Create(out var discovery);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => catalog.RefreshAsync()));

        Assert.AreEqual(5, discovery.Calls);
        Assert.IsFalse(catalog.IsIndexing);
    }

    private static ApplicationCatalog Create(out FakeDiscoveryService discovery)
    {
        discovery = new FakeDiscoveryService();
        return new ApplicationCatalog(
            discovery,
            new CommandRegistry([new FakeCommand("keynova.reindex", "Rebuild Application Index")]),
            new InMemorySettingsService(),
            new CatalogRefresher(),
            NullLogger<ApplicationCatalog>.Instance);
    }
}
