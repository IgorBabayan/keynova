using Keynova.Application.Actions;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Application.Storage;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class SystemSettingsTests
{
    internal sealed class FakeSettings(bool supported = true, TaskCompletionSource<IReadOnlyList<SystemSettingsPage>>? later = null) : ISystemSettingsService
    {
        public static IReadOnlyList<SystemSettingsPage> Pages { get; } =
        [
            new("ms-settings:display", "Display", "Settings › System", ["screen", "resolution"]),
            new("ms-settings:sound", "Sound", "Settings › System", ["audio", "volume"]),
            new("ms-settings:network-wifi", "Wi-Fi", "Settings › Network & internet", ["wireless"]),
        ];

        public int Loads { get; private set; }

        public List<SystemSettingsPage> Opened { get; } = [];

        public bool IsSupported => supported;

        public string? UnavailableReason => supported ? null : "Not here.";

        public ValueTask<IReadOnlyList<SystemSettingsPage>> LoadPagesAsync(CancellationToken cancellationToken)
        {
            Loads++;
            return later is null ? ValueTask.FromResult(Pages) : new ValueTask<IReadOnlyList<SystemSettingsPage>>(later.Task);
        }

        public Task<LaunchResult> OpenAsync(SystemSettingsPage page, CancellationToken cancellationToken)
        {
            Opened.Add(page);
            return Task.FromResult(LaunchResult.Success);
        }
    }

    private static ApplicationCatalog Catalog(IItemSource source, InMemorySettingsService settings, IUsageStore? usage = null, params IKeynovaCommand[] commands) =>
        new(new FakeDiscoveryService([]), new CommandRegistry(commands), settings, new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance, usage, sources: [source]);

    [TestMethod]
    public void SettingsPages_AreIndexedAsSettings_AndFoundByKeyword()
    {
        var settings = new InMemorySettingsService();
        using var source = new SystemSettingsSource(new SystemSettingsLibrary(new FakeSettings()), settings);
        using var catalog = Catalog(source, settings);

        var item = catalog.FindItem(ApplicationCatalog.SettingIdPrefix + "ms-settings:network-wifi")!;
        Assert.AreEqual(SearchItemKind.Setting, item.Kind);
        Assert.AreEqual("Settings › Network & internet", item.Subtitle);
        Assert.AreEqual("settings", item.IconKey);
        Assert.AreEqual("Wi-Fi", catalog.Index.Search("wireless", 1)[0].Item.Title);
        Assert.AreEqual("Sound", catalog.Index.Search("volume", 1)[0].Item.Title);
    }

    [TestMethod]
    public async Task ASettingOnAPage_IsFoundByAWordOfItsName_InTheMainSearchAndTheList()
    {
        const string PrintScreen = "Use the Print screen key to open screen capture";
        var settings = new InMemorySettingsService();
        var library = new SystemSettingsLibrary(new Keynova.Platform.Windows.WindowsSystemSettings(new FakeShell()));
        using var source = new SystemSettingsSource(library, settings);
        using var catalog = Catalog(source, settings);

        var hits = catalog.Index.Search("print", 8);
        var hit = hits.Single(h => h.Item.Title == PrintScreen);
        Assert.AreEqual(SearchItemKind.Setting, hit.Item.Kind);
        Assert.AreEqual("Settings › Accessibility › Keyboard", hit.Item.Subtitle);
        Assert.AreEqual(MatchKind.WordPrefix, hit.Kind);
        CollectionAssert.AreEqual(new[] { 8, 9, 10, 11, 12 }, hit.Highlights, "the word is highlighted in the name");
        Assert.AreEqual(PrintScreen, catalog.Index.Search("screenshot", 1)[0].Item.Title, "and by what people call it");
        Assert.AreEqual("Printers & Scanners", hits[0].Item.Title, "a page that starts with the word still comes first");

        var listed = await new SearchSystemSettingsCommand(library).SearchAsync("print", CancellationToken.None);
        CollectionAssert.Contains(listed.Single().Items.Select(i => i.Title).ToArray(), PrintScreen);
    }

    [TestMethod]
    public async Task TurningTheCommandOff_RemovesThePages_WithoutLoadingThem()
    {
        var settings = new InMemorySettingsService();
        await settings.UpdateAsync(s => s with { DisabledCommands = [SearchSystemSettingsCommand.CommandId] });
        var service = new FakeSettings();
        using var source = new SystemSettingsSource(new SystemSettingsLibrary(service), settings);
        using var catalog = Catalog(source, settings);

        Assert.IsNull(catalog.FindItem(ApplicationCatalog.SettingIdPrefix + "ms-settings:display"));
        Assert.AreEqual(0, service.Loads, "nothing is read while it is off");

        await settings.UpdateAsync(s => s with { DisabledCommands = [] });

        Assert.IsNotNull(catalog.FindItem(ApplicationCatalog.SettingIdPrefix + "ms-settings:display"), "turning it on indexes the pages");
        Assert.AreEqual(1, service.Loads);
    }

    [TestMethod]
    public void UnsupportedPlatforms_OfferNeitherPagesNorTheCommand()
    {
        var settings = new InMemorySettingsService();
        var service = new FakeSettings(supported: false);
        var library = new SystemSettingsLibrary(service);
        using var source = new SystemSettingsSource(library, settings);
        var command = new SearchSystemSettingsCommand(library);
        using var catalog = Catalog(source, settings, null, command);

        Assert.IsFalse(command.IsAvailable);
        Assert.AreEqual("Not here.", command.UnavailableReason);
        Assert.IsNull(catalog.FindItem(ApplicationCatalog.ItemIdFor(command)));
        Assert.AreEqual(0, catalog.Index.Count);
        Assert.AreEqual(0, service.Loads);
    }

    [TestMethod]
    public async Task PagesReadFromDisk_AreIndexedOnceTheyArrive()
    {
        var settings = new InMemorySettingsService();
        var later = new TaskCompletionSource<IReadOnlyList<SystemSettingsPage>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeSettings(later: later);
        var library = new SystemSettingsLibrary(service);
        using var source = new SystemSettingsSource(library, settings);
        using var catalog = Catalog(source, settings);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        catalog.IndexChanged += (_, _) => changed.TrySetResult();

        Assert.AreEqual(0, catalog.Index.Count, "the index doesn't wait for the disk");

        later.SetResult(FakeSettings.Pages);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(3, catalog.Index.Count);
        Assert.AreEqual(1, service.Loads, "loaded once");
    }

    [TestMethod]
    public async Task AFailedLoad_LeavesNoPages()
    {
        var later = new TaskCompletionSource<IReadOnlyList<SystemSettingsPage>>();
        var library = new SystemSettingsLibrary(new FakeSettings(later: later));
        var loading = library.GetAsync();

        later.SetException(new IOException("Unreadable."));
        var snapshot = await loading.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(0, snapshot.Items.Count);
    }

    [TestMethod]
    public async Task TheListCommand_BrowsesBySection_AndSearches()
    {
        var command = new SearchSystemSettingsCommand(new SystemSettingsLibrary(new FakeSettings()));

        var browse = await command.SearchAsync(string.Empty, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "Settings › System", "Settings › Network & internet" }, browse.Select(s => s.Title).ToArray());
        CollectionAssert.AreEqual(new[] { "Display", "Sound" }, browse[0].Items.Select(i => i.Title).ToArray());

        var found = await command.SearchAsync("resolution", CancellationToken.None);
        Assert.AreEqual("Display", found.Single().Items[0].Title, "keywords count");

        Assert.AreEqual(0, (await command.SearchAsync("zzzz", CancellationToken.None)).Count);
        Assert.IsFalse(command.HidesLauncher);
        Assert.AreEqual(CommandStatus.Failed, (await command.ExecuteAsync(CancellationToken.None)).Status, "it opens as a list");
    }

    [TestMethod]
    public async Task TheListCommand_WaitsForPagesStillLoading()
    {
        var later = new TaskCompletionSource<IReadOnlyList<SystemSettingsPage>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new SearchSystemSettingsCommand(new SystemSettingsLibrary(new FakeSettings(later: later)));

        var searching = command.SearchAsync("wifi", CancellationToken.None);
        Assert.IsFalse(searching.IsCompleted);

        later.SetResult(FakeSettings.Pages);
        var sections = await searching.AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual("Wi-Fi", sections.Single().Items[0].Title);
    }

    [TestMethod]
    public async Task OpeningAPage_OpensIt_AndCountsTowardsRanking()
    {
        var settings = new InMemorySettingsService();
        var usage = new InMemoryUsageStore();
        var service = new FakeSettings();
        using var source = new SystemSettingsSource(new SystemSettingsLibrary(service), settings);
        using var catalog = Catalog(source, settings, usage);
        var actions = new ActionService(new FakeLauncher(), TestOpeners.Create(new FakeLauncher()), new FakeClipboard(), settings, usage)
            .GetActions(catalog.FindItem(ApplicationCatalog.SettingIdPrefix + "ms-settings:sound")!);

        Assert.AreEqual("Open Setting", actions[0].Title);
        Assert.AreEqual(ActionIds.AddFavorite, actions[^1].Id, "a page can be a favorite");
        await actions[0].Execute(CancellationToken.None);

        Assert.AreEqual("Sound", service.Opened.Single().Title);
        Assert.AreEqual(1, usage.Snapshot[ApplicationCatalog.SettingIdPrefix + "ms-settings:sound"].Count);
    }
}
