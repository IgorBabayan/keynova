using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Instance;
using Keynova.Application.Launcher;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class ClipboardHistoryTests
{
    private readonly FakeClipboardMonitor _monitor = new();
    private readonly InMemorySettingsService _settings = new();

    private async Task<ClipboardHistory> StartAsync(bool enabled = true, int max = 50, params string[] excluded)
    {
        await _settings.UpdateAsync(s => s with { ClipboardHistory = new ClipboardHistorySettings { Enabled = enabled, MaxEntries = max, ExcludedApplications = excluded } });
        var history = new ClipboardHistory(_monitor, _settings);
        history.Initialize();
        return history;
    }

    [TestMethod]
    public async Task NothingIsRecorded_UntilTurnedOn()
    {
        using var history = await StartAsync(enabled: false);
        _monitor.Copy("secret");

        Assert.IsFalse(_monitor.IsRunning, "the clipboard is not even observed while off");
        Assert.IsEmpty(history.Entries);

        await _settings.UpdateAsync(s => s with { ClipboardHistory = s.ClipboardHistory with { Enabled = true } });
        _monitor.Copy("hello", "notepad.exe");

        Assert.IsTrue(_monitor.IsRunning);
        Assert.AreEqual(("hello", "notepad.exe"), (history.Entries.Single().Text, history.Entries.Single().SourceApplication));
    }

    [TestMethod]
    public async Task CopiesAreNewestFirst_DeduplicatedAndCapped()
    {
        using var history = await StartAsync(max: 10);
        for (var i = 0; i < 15; i++)
        {
            _monitor.Copy($"item {i}");
        }

        _monitor.Copy("item 12");

        Assert.HasCount(10, history.Entries);
        Assert.AreEqual("item 12", history.Entries[0].Text);
        Assert.AreEqual("item 14", history.Entries[1].Text);
        Assert.AreEqual(1, history.Entries.Count(e => e.Text == "item 12"));
    }

    [TestMethod]
    public async Task ExcludedApplications_AreNeverRecorded()
    {
        using var history = await StartAsync(excluded: ["KeePassXC.exe"]);

        _monitor.Copy("password", "keepassxc.exe");
        _monitor.Copy("text", "code.exe");

        Assert.AreEqual("text", history.Entries.Single().Text);
    }

    [TestMethod]
    public async Task TurningItOff_StopsListeningAndForgets()
    {
        using var history = await StartAsync();
        _monitor.Copy("hello");

        await _settings.UpdateAsync(s => s with { ClipboardHistory = s.ClipboardHistory with { Enabled = false } });

        Assert.IsFalse(_monitor.IsRunning);
        Assert.IsEmpty(history.Entries);
    }

    [TestMethod]
    public async Task AFailedStart_IsReported()
    {
        _monitor.RefuseStart = true;
        using var history = await StartAsync();

        Assert.IsNotNull(history.Problem);
        Assert.IsFalse(history.IsRecording);
    }

    [TestMethod]
    public async Task Command_ListsEntriesAndActsOnThem()
    {
        using var history = await StartAsync();
        var clipboard = new FakeClipboard();
        var command = new ClipboardHistoryCommand(history, clipboard, _settings);
        _monitor.Copy("first line\nsecond line", "code.exe");
        _monitor.Copy("https://example.com");

        var items = (await command.SearchAsync(string.Empty, CancellationToken.None)).Single().Items;
        Assert.AreEqual("https://example.com", items[0].Title);
        Assert.AreEqual("first line", items[1].Title);
        Assert.AreEqual("2 lines · code.exe", items[1].Subtitle);
        Assert.AreEqual("Just now", items[1].Accessory);

        var filtered = (await command.SearchAsync("SECOND", CancellationToken.None)).Single().Items;
        Assert.AreEqual("first line", filtered.Single().Title);

        await items[1].Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("first line\nsecond line", clipboard.Text, "the whole text is copied");

        await items[0].Actions.Single(a => a.Id == "delete").Execute(CancellationToken.None);
        Assert.AreEqual("first line\nsecond line", history.Entries.Single().Text);

        var cleared = await items[1].Actions.Single(a => a.Id == "clear").Execute(CancellationToken.None);
        Assert.AreEqual("Clipboard history cleared.", cleared.Message);
        Assert.IsEmpty(await command.SearchAsync(string.Empty, CancellationToken.None));
    }

    private sealed class FakePaste(bool supported = true) : IPasteService
    {
        public int Pastes { get; private set; }

        public LaunchResult Result { get; set; } = LaunchResult.Success;

        public bool IsSupported => supported;

        public Task<LaunchResult> PasteAsync(CancellationToken cancellationToken)
        {
            Pastes++;
            return Task.FromResult(Result);
        }
    }

    [TestMethod]
    public async Task Paste_IsThePrimaryActionWhereSupported()
    {
        using var history = await StartAsync();
        var clipboard = new FakeClipboard();
        var paste = new FakePaste();
        var command = new ClipboardHistoryCommand(history, clipboard, _settings, paste: paste);
        _monitor.Copy("hello");

        var item = (await command.SearchAsync(string.Empty, CancellationToken.None)).Single().Items.Single();
        var primary = item.Actions[0];

        Assert.AreEqual(("paste", "Paste"), (primary.Id, primary.Title));
        Assert.IsTrue(primary.AlwaysHidesLauncher, "the previous app must be in front to paste into it");
        Assert.AreEqual("copy", item.Actions[1].Id);
        var result = await primary.Execute(CancellationToken.None);
        Assert.AreEqual(CommandStatus.Success, result.Status);
        Assert.AreEqual("hello", clipboard.Text, "the text is put on the clipboard first");
        Assert.AreEqual(1, paste.Pastes);

        paste.Result = LaunchResult.Failed("Blocked.");
        Assert.AreEqual("Blocked.", (await primary.Execute(CancellationToken.None)).Message);
    }

    [TestMethod]
    public async Task WithoutPaste_CopyIsPrimary()
    {
        using var history = await StartAsync();
        var command = new ClipboardHistoryCommand(history, new FakeClipboard(), _settings, paste: new FakePaste(supported: false));
        _monitor.Copy("hello");

        var item = (await command.SearchAsync(string.Empty, CancellationToken.None)).Single().Items.Single();

        Assert.AreEqual("copy", item.Actions[0].Id);
    }

    [TestMethod]
    public async Task Command_OffersToTurnItOn()
    {
        using var history = await StartAsync(enabled: false);
        var command = new ClipboardHistoryCommand(history, new FakeClipboard(), _settings);

        var item = (await command.SearchAsync(string.Empty, CancellationToken.None)).Single().Items.Single();
        var result = await item.Actions[0].Execute(CancellationToken.None);

        Assert.AreEqual("Turn On Clipboard History", item.Title);
        Assert.IsTrue(_settings.Current.ClipboardHistory.Enabled);
        StringAssert.Contains(result.Message, "on");
        Assert.IsTrue(_monitor.IsRunning);
    }

    [TestMethod]
    public void Command_IsUnavailableWithoutAMonitor()
    {
        using var history = new ClipboardHistory(new FakeClipboardMonitor(supported: false), _settings);

        var command = new ClipboardHistoryCommand(history, new FakeClipboard(), _settings);

        Assert.IsFalse(command.IsAvailable);
        Assert.IsNotNull(command.UnavailableReason);
    }

    [TestMethod]
    [DataRow(10, "Just now")]
    [DataRow(125, "2 min ago")]
    [DataRow(7300, "2 h ago")]
    [DataRow(200_000, "2 d ago")]
    public void Ages_AreShort(int seconds, string expected)
    {
        Assert.AreEqual(expected, ClipboardHistoryCommand.Ago(TimeSpan.FromSeconds(seconds)));
    }
}

[TestClass]
public sealed class PowerAndInfoCommandTests
{
    [TestMethod]
    public async Task PowerCommands_AskBeforeEndingTheSession()
    {
        var power = new FakePower(Enum.GetValues<PowerAction>());
        var commands = Enum.GetValues<PowerAction>().Select(a => new PowerCommand(a, power)).ToDictionary(c => c.Action);

        Assert.IsNull(commands[PowerAction.Lock].Confirmation);
        Assert.IsNull(commands[PowerAction.Sleep].Confirmation);
        Assert.AreEqual("Shut Down", commands[PowerAction.ShutDown].Confirmation!.ConfirmLabel);
        Assert.AreEqual("Restart", commands[PowerAction.Restart].Confirmation!.ConfirmLabel);
        Assert.IsNotNull(commands[PowerAction.SignOut].Confirmation);
        CollectionAssert.AllItemsAreUnique(commands.Values.Select(c => c.Id).ToArray());

        await commands[PowerAction.Lock].ExecuteAsync(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { PowerAction.Lock }, power.Executed);
    }

    [TestMethod]
    public void PowerCommands_AreUnavailableWhereThePlatformCannot()
    {
        var command = new PowerCommand(PowerAction.ShutDown, new FakePower(PowerAction.Lock));

        Assert.IsFalse(command.IsAvailable);
        Assert.IsNotNull(command.UnavailableReason);
    }

    private sealed class FixedInfo : ISystemInfoService
    {
        public int Calls { get; private set; }

        public IReadOnlyList<SystemInfoEntry> GetInfo()
        {
            Calls++;
            return
            [
                new("System", "Operating system", "TestOS 1.0"),
                new("Hardware", "Memory", "8 GB available of 16 GB"),
                new("Keynova", ".NET", ".NET 10"),
            ];
        }
    }

    [TestMethod]
    public async Task SystemInformation_IsGroupedFilterableAndCopyable()
    {
        var info = new FixedInfo();
        var clipboard = new FakeClipboard();
        var command = new SystemInformationCommand(info, clipboard);

        var sections = await command.SearchAsync(string.Empty, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "System", "Hardware", "Keynova" }, sections.Select(s => s.Title).ToArray());
        Assert.AreEqual("TestOS 1.0", sections[0].Items[0].Title);
        Assert.AreEqual("Operating system", sections[0].Items[0].Subtitle);

        var memory = (await command.SearchAsync("memory", CancellationToken.None)).Single().Items.Single();
        await memory.Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("8 GB available of 16 GB", clipboard.Text);
        await memory.Actions[1].Execute(CancellationToken.None);
        StringAssert.Contains(clipboard.Text, "Operating system: TestOS 1.0");

        Assert.AreEqual(1, info.Calls, "collected once while the list is open");
        command.OnClosed();
        await command.SearchAsync(string.Empty, CancellationToken.None);
        Assert.AreEqual(2, info.Calls, "fresh numbers each time it is opened");
    }

    [TestMethod]
    public void RealSystemInformation_HasTheBasics()
    {
        var entries = new SystemInfoService().GetInfo();

        Assert.IsTrue(entries.Any(e => e.Label == "Operating system" && e.Value.Length > 0));
        Assert.IsTrue(entries.Any(e => e.Label == "Logical processors"));
        Assert.IsTrue(entries.Any(e => e.Label == "Uptime"));
    }

    [TestMethod]
    [DataRow(512UL, "512 B")]
    [DataRow(1536UL, "1.5 KB")]
    [DataRow(17179869184UL, "16 GB")]
    public void Sizes_AreReadable(ulong bytes, string expected)
    {
        Assert.AreEqual(expected, SystemInfoService.FormatBytes(bytes));
    }

    [TestMethod]
    public void Durations_AreReadable()
    {
        Assert.AreEqual("3 min", SystemInfoService.FormatDuration(TimeSpan.FromMinutes(3.5)));
        Assert.AreEqual("2 h 5 min", SystemInfoService.FormatDuration(new TimeSpan(2, 5, 0)));
        Assert.AreEqual("1 d 2 h 3 min", SystemInfoService.FormatDuration(new TimeSpan(1, 2, 3, 0)));
    }
}

[TestClass]
public sealed class InlineResultServiceTests
{
    private sealed class Provider(string id, Func<string, IReadOnlyList<InlineResult>> results) : IInlineResultProvider
    {
        public string Id => id;

        public string Title => id;

        public string Description => id;

        public string IconKey => "dot";

        public IReadOnlyList<InlineResult> GetResults(string query) => results(query);
    }

    private static InlineResult Result(string id, InlinePlacement placement) =>
        new(new ListItem { Id = id, Title = id, Actions = [] }, placement);

    [TestMethod]
    public async Task Results_AreSplitSkippingDisabledAndFailingProviders()
    {
        var settings = new InMemorySettingsService();
        var service = new InlineResultService(
        [
            new Provider("a", _ => [Result("top", InlinePlacement.Top), Result("fallback", InlinePlacement.Fallback)]),
            new Provider("broken", _ => throw new InvalidOperationException("boom")),
            new Provider("off", _ => [Result("hidden", InlinePlacement.Top)]),
        ], settings);
        await settings.UpdateAsync(s => s with { DisabledCommands = ["off"] });

        var results = service.GetResults("  x ");

        Assert.AreEqual("result:top", results.Top.Single().Id);
        Assert.AreEqual(SearchItemKind.Result, results.Top.Single().Kind);
        Assert.AreEqual("result:fallback", results.Fallback.Single().Id);
        Assert.AreSame(InlineResults.None, service.GetResults("   "));
    }
}

[TestClass]
public sealed class CatalogAndCommandLineTests
{
    private sealed class Links(params ListItem[] items) : IItemSource
    {
        public event EventHandler? Changed;

        public ListItem[] Items { get; set; } = items;

        public IReadOnlyList<ListItem> GetItems() => Items;

        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Presenter : ICommandPresenter
    {
        public List<IKeynovaCommand> Presented { get; } = [];

        public void Present(IKeynovaCommand command) => Presented.Add(command);
    }

    private sealed class Window : ILauncherController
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

    private sealed class Lifetime : IAppLifetime
    {
        public void Shutdown()
        {
        }
    }

    [TestMethod]
    public void ItemSources_AreIndexedAsLinks()
    {
        var links = new Links(new ListItem { Id = "gh", Title = "GitHub", Keywords = ["code"], IconKey = "link", Actions = [] });
        var usage = new Keynova.Application.Storage.InMemoryUsageStore();
        using var catalog = new ApplicationCatalog(new FakeDiscoveryService([]), new CommandRegistry([]), new InMemorySettingsService(), new CatalogRefresher(),
            NullLogger<ApplicationCatalog>.Instance, usage, sources: [links]);

        var item = catalog.FindItem("link:gh")!;
        Assert.AreEqual(SearchItemKind.Link, item.Kind);
        Assert.AreEqual("GitHub", catalog.Index.Search("code", 1)[0].Item.Title, "found by keyword");

        links.Items = [new ListItem { Id = "mail", Title = "Mail", Actions = [] }];
        links.Raise();
        Assert.IsNull(catalog.FindItem("link:gh"));
        Assert.IsNotNull(catalog.FindItem("link:mail"));
    }

    [TestMethod]
    public void UnavailableCommands_AreNotIndexed()
    {
        var power = new FakePower(PowerAction.Lock);
        using var catalog = new ApplicationCatalog(new FakeDiscoveryService([]),
            new CommandRegistry([new PowerCommand(PowerAction.Lock, power), new PowerCommand(PowerAction.ShutDown, power)]),
            new InMemorySettingsService(), new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance);

        Assert.IsNotNull(catalog.FindItem("cmd:keynova.lock"));
        Assert.IsNull(catalog.FindItem("cmd:keynova.shut-down"));
    }

    private static (InstanceRequestHandler Handler, Presenter Presenter) Handler(IKeynovaCommand command, bool withPresenter = true)
    {
        var settings = new InMemorySettingsService();
        var registry = new CommandRegistry([command]);
        var catalog = new ApplicationCatalog(new FakeDiscoveryService([]), registry, settings, new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance);
        var presenter = new Presenter();
        return (new InstanceRequestHandler(new Window(), catalog, TestOpeners.Create(new FakeLauncher()), settings, registry, new Lifetime(),
            new FakeSettingsWindow(), NullLogger<InstanceRequestHandler>.Instance, withPresenter ? presenter : null), presenter);
    }

    [TestMethod]
    public async Task ConfirmableCommands_AreNeverRunFromTheCommandLineDirectly()
    {
        var power = new FakePower(PowerAction.ShutDown);
        var (handler, presenter) = Handler(new PowerCommand(PowerAction.ShutDown, power));

        var reply = await handler.HandleAsync(new InstanceRequest(InstanceAction.Command, "keynova.shut-down"), CancellationToken.None);

        Assert.IsTrue(reply.Ok);
        StringAssert.Contains(reply.Message, "Confirm");
        Assert.IsEmpty(power.Executed);
        Assert.AreEqual("keynova.shut-down", presenter.Presented.Single().Id);
    }

    [TestMethod]
    public async Task ListCommands_OpenInTheLauncher()
    {
        var list = new FakeListCommand();
        var (handler, presenter) = Handler(list);

        var reply = await handler.HandleAsync(new InstanceRequest(InstanceAction.Command, "test.list"), CancellationToken.None);

        Assert.IsTrue(reply.Ok);
        Assert.AreEqual("Opened Test List in the launcher.", reply.Message);
        Assert.AreSame(list, presenter.Presented.Single());
    }

    [TestMethod]
    public async Task WithoutALauncher_SuchCommandsFail()
    {
        var (handler, _) = Handler(new FakeListCommand(), withPresenter: false);

        var reply = await handler.HandleAsync(new InstanceRequest(InstanceAction.Command, "test.list"), CancellationToken.None);

        Assert.IsFalse(reply.Ok);
    }

    [TestMethod]
    public async Task UnavailableCommands_ExplainWhy()
    {
        var power = new FakePower();
        var (handler, presenter) = Handler(new PowerCommand(PowerAction.Restart, power));

        var reply = await handler.HandleAsync(new InstanceRequest(InstanceAction.Command, "keynova.restart"), CancellationToken.None);

        Assert.IsFalse(reply.Ok);
        Assert.AreEqual("Not available on this platform yet.", reply.Message);
        Assert.IsEmpty(presenter.Presented);
    }
}
