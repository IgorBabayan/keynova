using Keynova.Application.Actions;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Instance;
using Keynova.Application.Launcher;
using Keynova.Application.Search;
using Keynova.Application.Storage;
using Keynova.Domain.Applications;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Storage;

[TestClass]
public sealed class UsageRankingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void NeverUsed_HasNoBoost()
    {
        Assert.AreEqual(0, UsageRanking.Boost(default, Now));
    }

    [TestMethod]
    public void MoreUse_RanksHigher_UpToACap()
    {
        var old = Now.AddYears(-1);
        var once = UsageRanking.Boost(new UsageStats(1, old), Now);
        var often = UsageRanking.Boost(new UsageStats(20, old), Now);
        var constantly = UsageRanking.Boost(new UsageStats(100_000, Now), Now);

        Assert.IsGreaterThan(once, often);
        Assert.AreEqual(UsageRanking.MaxBoost, constantly);
    }

    [TestMethod]
    [DataRow(1, 15)]
    [DataRow(48, 10)]
    [DataRow(24 * 20, 5)]
    [DataRow(24 * 90, 0)]
    public void Recency_AddsADecayingBonus(int hoursAgo, int expectedRecency)
    {
        var withRecency = UsageRanking.Boost(new UsageStats(1, Now.AddHours(-hoursAgo)), Now);
        var frequencyOnly = UsageRanking.Boost(new UsageStats(1, Now.AddYears(-5)), Now);

        Assert.AreEqual(expectedRecency, withRecency - frequencyOnly);
    }

    [TestMethod]
    public void TheCap_StaysBelowTheGapBetweenMatchBands()
    {
        // Prefix matches start at 850, the strongest word-anchored fuzzy match is 640.
        Assert.IsLessThan(850 - 640, UsageRanking.MaxBoost + 40, "usage plus favorite can't lift fuzzy above prefix");
    }

    [TestMethod]
    [DataRow("  FF ", "ff")]
    [DataRow("", null)]
    [DataRow("   ", null)]
    [DataRow(null, null)]
    public void Aliases_AreNormalized(string? input, string? expected)
    {
        Assert.AreEqual(expected, UsageRanking.NormalizeAlias(input));
    }

    [TestMethod]
    public async Task InMemoryAliases_AreUnique()
    {
        var store = new InMemoryAliasStore();
        await store.SetAsync("app:a", "x");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.SetAsync("app:b", "X"));
        await store.SetAsync("app:a", "x");
        await store.SetAsync("app:a", " ");
        Assert.IsEmpty(store.Snapshot);
    }
}

[TestClass]
public sealed class CatalogStorageTests
{
    private sealed class FakeCache(IReadOnlyList<AppEntry> cached) : IApplicationCache
    {
        public IReadOnlyList<AppEntry>? Saved { get; private set; }

        public Task<IReadOnlyList<AppEntry>> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(cached);

        public Task SaveAsync(IReadOnlyList<AppEntry> applications, CancellationToken cancellationToken = default)
        {
            Saved = applications;
            return Task.CompletedTask;
        }
    }

    private readonly FakeDiscoveryService _discovery = new();
    private readonly InMemorySettingsService _settings = new();
    private readonly InMemoryUsageStore _usage = new();
    private readonly InMemoryAliasStore _aliases = new();
    private readonly FakeCommand _command = new("test.cmd", "Visual Command");

    private ApplicationCatalog Create(IApplicationCache? cache = null) =>
        new(_discovery, new CommandRegistry([_command]), _settings, new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance, _usage, _aliases, cache);

    private static string[] Titles(ApplicationCatalog catalog, string query) =>
        catalog.Index.Search(query, 10).Select(h => h.Item.Title).ToArray();

    [TestMethod]
    public async Task Usage_ReordersComparableMatches()
    {
        using var catalog = Create();
        await catalog.RefreshAsync();
        Assert.AreEqual("Visual Studio", Titles(catalog, "visual")[0]);

        _usage.Record("app:test:visual-studio-code", DateTimeOffset.UtcNow);
        _usage.Record("app:test:visual-studio-code", DateTimeOffset.UtcNow);

        Assert.AreEqual("Visual Studio Code", Titles(catalog, "visual")[0]);
    }

    [TestMethod]
    public async Task Usage_NeverLiftsWeakMatchesAboveStrongOnes()
    {
        using var catalog = Create();
        await catalog.RefreshAsync();
        for (var i = 0; i < 1000; i++)
        {
            _usage.Record("app:test:discord", DateTimeOffset.UtcNow);
        }

        // "te" is a prefix of Terminal but only a fuzzy match for Discord.
        Assert.AreEqual("Terminal", Titles(catalog, "te")[0]);
    }

    [TestMethod]
    public async Task UsageTrackingOff_IgnoresHistory()
    {
        using var catalog = Create();
        await catalog.RefreshAsync();
        _usage.Record("app:test:visual-studio-code", DateTimeOffset.UtcNow);

        await _settings.UpdateAsync(s => s with { General = s.General with { TrackUsage = false } });

        Assert.AreEqual("Visual Studio", Titles(catalog, "visual")[0]);
    }

    [TestMethod]
    public async Task Aliases_PutTheirItemFirstAndShowAsSubtitle()
    {
        using var catalog = Create();
        await catalog.RefreshAsync();

        await _aliases.SetAsync("app:test:jetbrains-rider", "ij");

        var top = catalog.Index.Search("ij", 5)[0].Item;
        Assert.AreEqual("JetBrains Rider", top.Title);
        Assert.AreEqual("ij", top.Subtitle);
    }

    [TestMethod]
    public async Task CommandAliases_Work()
    {
        using var catalog = Create();
        await _aliases.SetAsync("cmd:test.cmd", "vc");

        Assert.AreEqual("Visual Command", Titles(catalog, "vc")[0]);
    }

    [TestMethod]
    public async Task DisabledCommands_DisappearFromSearch()
    {
        using var catalog = Create();

        await _settings.UpdateAsync(s => s with { DisabledCommands = ["test.cmd"] });

        Assert.IsNull(catalog.FindItem("cmd:test.cmd"));
        Assert.IsEmpty(Titles(catalog, "visual command"));
    }

    [TestMethod]
    public async Task CachedApplications_AreSearchableBeforeDiscovery()
    {
        var cache = new FakeCache([TestApps.Create("Cached App", "cached.exe")]);
        using var catalog = Create(cache);

        var loaded = await catalog.LoadCachedAsync();

        Assert.AreEqual(1, loaded);
        Assert.IsTrue(catalog.HasIndexedOnce);
        await catalog.WhenIndexedAsync().WaitAsync(TimeSpan.FromSeconds(1));
        Assert.AreEqual("Cached App", Titles(catalog, "cached")[0]);
    }

    [TestMethod]
    public async Task Discovery_ReplacesAndRefreshesTheCache()
    {
        var cache = new FakeCache([TestApps.Create("Uninstalled Since", "old.exe")]);
        using var catalog = Create(cache);
        await catalog.LoadCachedAsync();

        await catalog.RefreshAsync();
        await Task.Delay(50);

        Assert.IsEmpty(Titles(catalog, "uninstalled"));
        Assert.HasCount(_discovery.Apps.Count, cache.Saved!);
    }

    [TestMethod]
    public async Task TheCache_IsIgnoredOnceDiscoveryHasRun()
    {
        var cache = new FakeCache([TestApps.Create("Stale", "stale.exe")]);
        using var catalog = Create(cache);
        await catalog.RefreshAsync();

        Assert.AreEqual(0, await catalog.LoadCachedAsync());
        Assert.IsEmpty(Titles(catalog, "stale"));
    }
}

[TestClass]
public sealed class UsageRecordingTests
{
    [TestMethod]
    public async Task SuccessfulOpens_AreRecorded()
    {
        var launcher = new FakeLauncher();
        var usage = new InMemoryUsageStore();
        var settings = new InMemorySettingsService();
        var opener = new ApplicationOpener(launcher, new FakeActivation(), NullLogger<ApplicationOpener>.Instance, usage, settings);
        var app = TestApps.Sample[0];

        await opener.OpenAsync(app, new OpenOptions(true));
        launcher.NextResult = LaunchResult.Failed("nope");
        await opener.OpenAsync(app, new OpenOptions(true));

        Assert.AreEqual(1, usage.Snapshot["app:" + app.Id].Count);
    }

    [TestMethod]
    public async Task NothingIsRecorded_WhenTrackingIsOff()
    {
        var usage = new InMemoryUsageStore();
        var settings = new InMemorySettingsService();
        await settings.UpdateAsync(s => s with { General = s.General with { TrackUsage = false } });
        var opener = new ApplicationOpener(new FakeLauncher(), new FakeActivation(), NullLogger<ApplicationOpener>.Instance, usage, settings);

        await opener.OpenAsync(TestApps.Sample[0], new OpenOptions(true));

        Assert.IsEmpty(usage.Snapshot);
    }

    [TestMethod]
    public async Task Commands_AreRecordedWhenTheySucceed()
    {
        var usage = new InMemoryUsageStore();
        var settings = new InMemorySettingsService();
        var command = new FakeCommand("test.cmd", "Command");
        var service = new ActionService(new FakeLauncher(), TestOpeners.Create(new FakeLauncher()), new FakeClipboard(), settings, usage);
        var item = new SearchItem { Id = "cmd:test.cmd", Title = "Command", Kind = SearchItemKind.Command, Payload = command };

        await service.GetActions(item)[0].Execute(CancellationToken.None);
        command.Result = CommandResult.Failed("x");
        await service.GetActions(item)[0].Execute(CancellationToken.None);

        Assert.AreEqual(1, usage.Snapshot["cmd:test.cmd"].Count);
    }

    [TestMethod]
    public async Task DisabledCommands_AreRefusedOnTheCommandLine()
    {
        var settings = new InMemorySettingsService();
        await settings.UpdateAsync(s => s with { DisabledCommands = ["test.cmd"] });
        var command = new FakeCommand("test.cmd", "Command");
        using var catalog = new ApplicationCatalog(new FakeDiscoveryService(), new CommandRegistry([command]), settings, new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance);
        var handler = new InstanceRequestHandler(new NoWindow(), catalog, TestOpeners.Create(new FakeLauncher()), settings,
            new CommandRegistry([command]), new NoLifetime(), new FakeSettingsWindow(), NullLogger<InstanceRequestHandler>.Instance);

        var reply = await handler.HandleAsync(new InstanceRequest(InstanceAction.Command, "test.cmd"), CancellationToken.None);

        Assert.IsFalse(reply.Ok);
        StringAssert.Contains(reply.Message, "turned off");
        Assert.AreEqual(0, command.Runs);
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

[TestClass]
public sealed class CacheDuringDiscoveryTests
{
    private sealed class SlowDiscovery : IApplicationDiscoveryService
    {
        public TaskCompletionSource<IReadOnlyList<AppEntry>> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event EventHandler? ApplicationsChanged
        {
            add { }
            remove { }
        }

        public Task<IReadOnlyList<AppEntry>> DiscoverAsync(IReadOnlyList<string> additionalDirectories, CancellationToken cancellationToken) => Result.Task;
    }

    private sealed class Cache(params AppEntry[] apps) : IApplicationCache
    {
        public Task<IReadOnlyList<AppEntry>> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AppEntry>>(apps);

        public Task SaveAsync(IReadOnlyList<AppEntry> applications, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [TestMethod]
    public async Task TheCache_FillsTheIndexWhileTheFirstDiscoveryRuns()
    {
        var discovery = new SlowDiscovery();
        using var catalog = new ApplicationCatalog(discovery, new CommandRegistry([]), new InMemorySettingsService(), new CatalogRefresher(),
            NullLogger<ApplicationCatalog>.Instance, cache: new Cache(TestApps.Create("Cached", "cached.exe")));
        var refresh = catalog.RefreshAsync();

        Assert.AreEqual(1, await catalog.LoadCachedAsync().WaitAsync(TimeSpan.FromSeconds(2)), "the cache does not wait for discovery");
        Assert.AreEqual("Cached", catalog.Index.Search("cached", 1)[0].Item.Title);

        discovery.Result.SetResult([TestApps.Create("Fresh", "fresh.exe")]);
        await refresh;

        Assert.IsEmpty(catalog.Index.Search("cached", 1));
        Assert.AreEqual("Fresh", catalog.Index.Search("fresh", 1)[0].Item.Title);
    }

    [TestMethod]
    public async Task ACacheArrivingAfterDiscovery_IsIgnored()
    {
        var discovery = new SlowDiscovery();
        discovery.Result.SetResult([TestApps.Create("Fresh", "fresh.exe")]);
        using var catalog = new ApplicationCatalog(discovery, new CommandRegistry([]), new InMemorySettingsService(), new CatalogRefresher(),
            NullLogger<ApplicationCatalog>.Instance, cache: new Cache(TestApps.Create("Cached", "cached.exe")));
        await catalog.RefreshAsync();

        Assert.AreEqual(0, await catalog.LoadCachedAsync());
        Assert.IsEmpty(catalog.Index.Search("cached", 1));
    }
}
