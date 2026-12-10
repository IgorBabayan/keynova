using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Launcher;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Extensions;

[TestClass]
public sealed class BuiltInCommandTests
{
    private sealed class RecordingLifetime : IAppLifetime
    {
        public int Shutdowns { get; private set; }

        public void Shutdown() => Shutdowns++;
    }

    [TestMethod]
    public async Task RebuildIndex_RediscoversAndReportsTheCount()
    {
        var refresher = new CatalogRefresher();
        var discovery = new FakeDiscoveryService();
        var command = new RebuildIndexCommand(refresher);
        using var catalog = new ApplicationCatalog(discovery, new CommandRegistry([command]), new InMemorySettingsService(), refresher, NullLogger<ApplicationCatalog>.Instance);

        var result = await command.ExecuteAsync(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Success, result.Status);
        Assert.AreEqual($"Indexed {discovery.Apps.Count} applications.", result.Message);
        Assert.IsFalse(command.HidesLauncher);
        Assert.AreEqual(1, discovery.Calls);
    }

    [TestMethod]
    public async Task Quit_ShutsDownTheProcess()
    {
        var lifetime = new RecordingLifetime();
        var command = new QuitCommand(lifetime);

        var result = await command.ExecuteAsync(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Success, result.Status);
        Assert.AreEqual(1, lifetime.Shutdowns);
    }

    [TestMethod]
    public async Task OpenSettings_ShowsTheSettingsWindow()
    {
        var window = new FakeSettingsWindow();

        var result = await new OpenSettingsCommand(window).ExecuteAsync(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Success, result.Status);
        Assert.AreEqual(1, window.Shows);
    }

    [TestMethod]
    public void Commands_HaveStableUniqueIdentifiers()
    {
        var ids = new IKeynovaCommand[] { new RebuildIndexCommand(new CatalogRefresher()), new QuitCommand(new RecordingLifetime()) }
            .Select(c => c.Id)
            .ToList();

        CollectionAssert.AreEqual(new[] { "keynova.reindex", "keynova.quit" }, ids);
    }
}
