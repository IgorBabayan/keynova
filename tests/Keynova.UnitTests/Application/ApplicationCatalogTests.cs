using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Application;

[TestClass]
public sealed class ApplicationCatalogTests
{
    [TestMethod]
    public void BeforeDiscovery_TheIndexHoldsOnlyCommands()
    {
        using var catalog = Create(out _, out _);

        Assert.IsFalse(catalog.HasIndexedOnce);
        Assert.IsTrue(catalog.Index.Items.All(i => i.Kind == SearchItemKind.Command));
    }

    [TestMethod]
    public void ItemIds_ArePrefixedByKind()
    {
        Assert.AreEqual("app:test:firefox", ApplicationCatalog.ItemIdFor(TestApps.Sample[1]));
        Assert.AreEqual("cmd:x.y", ApplicationCatalog.ItemIdFor(new FakeCommand("x.y", "X")));
    }

    [TestMethod]
    public async Task Refresh_IndexesApplicationsAndCommands()
    {
        using var catalog = Create(out var discovery, out _);

        var count = await catalog.RefreshAsync();

        Assert.AreEqual(discovery.Apps.Count, count);
        Assert.AreEqual(discovery.Apps.Count + 1, catalog.Index.Count);
        Assert.IsTrue(catalog.HasIndexedOnce);
        Assert.IsFalse(catalog.IsIndexing);
        Assert.IsNotNull(catalog.FindItem("app:test:terminal"));
        Assert.AreEqual("rider64", catalog.FindItem("app:test:jetbrains-rider")!.ExecutableName);
    }

    [TestMethod]
    public async Task Refresh_PassesConfiguredDirectories()
    {
        using var catalog = Create(out var discovery, out var settings);
        await settings.UpdateAsync(s => s with { AdditionalApplicationDirectories = [@"D:\Tools"] });

        await catalog.RefreshAsync();

        CollectionAssert.AreEqual(new[] { @"D:\Tools" }, discovery.LastDirectories!.ToArray());
    }

    [TestMethod]
    public async Task Favorites_AreBoosted()
    {
        using var catalog = Create(out _, out var settings);
        await catalog.RefreshAsync();

        await settings.UpdateAsync(s => s with { Favorites = ["app:test:visual-studio-code"] });

        Assert.AreEqual(40, catalog.FindItem("app:test:visual-studio-code")!.Boost);
        Assert.AreEqual(0, catalog.FindItem("app:test:visual-studio")!.Boost);
    }

    [TestMethod]
    public async Task CatalogRefresher_DelegatesToTheCatalog()
    {
        var refresher = new CatalogRefresher();
        using var catalog = Create(out var discovery, out _, refresher);

        var count = await refresher.RefreshAsync();

        Assert.AreEqual(discovery.Apps.Count, count);
        Assert.AreEqual(1, discovery.Calls);
    }

    [TestMethod]
    public async Task DetachedRefresher_Throws()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => new CatalogRefresher().RefreshAsync());
    }

    private static ApplicationCatalog Create(out FakeDiscoveryService discovery, out InMemorySettingsService settings, CatalogRefresher? refresher = null)
    {
        discovery = new FakeDiscoveryService();
        settings = new InMemorySettingsService();
        return new ApplicationCatalog(
            discovery,
            new CommandRegistry([new FakeCommand("keynova.test", "Test Command")]),
            settings,
            refresher ?? new CatalogRefresher(),
            NullLogger<ApplicationCatalog>.Instance);
    }
}
