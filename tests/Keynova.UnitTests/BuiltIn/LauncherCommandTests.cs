using Keynova.Application.Actions;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.ViewModels;
using Keynova.Tests.Shared;
using Keynova.UnitTests.Presentation;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class LauncherCommandTests
{
    private sealed class Fixture : IDisposable
    {
        public Fixture(params IKeynovaCommand[] commands)
            : this([], commands)
        {
        }

        public Fixture(IItemSource[] sources, params IKeynovaCommand[] commands)
        {
            Shell = new FakeShell();
            var registry = new CommandRegistry([List, .. commands]);
            Links = new QuickLinkSource(Shell, Clipboard, Settings);
            Catalog = new ApplicationCatalog(Discovery, registry, Settings, new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance, sources: [Links, .. sources]);
            Catalog.RefreshAsync().GetAwaiter().GetResult();
            var opener = TestOpeners.Create(new FakeLauncher());
            Shortcuts = new ApplicationShortcutManager(new FakeHotkeyService(), Settings, Catalog, opener, NullLogger<ApplicationShortcutManager>.Instance);
            Inline = new InlineResultService(
            [
                new CalculatorProvider(Clipboard),
                new OpenTypedTargetProvider(Shell, Clipboard),
                new QuickLinkQueryProvider(Shell, Clipboard, Settings),
                new WebSearchProvider(Shell, Settings),
            ], Settings);
            ViewModel = new LauncherViewModel(new SearchService(Catalog), Catalog, new ActionService(new FakeLauncher(), opener, Clipboard, Settings),
                Settings, new NullIconCache(), new ImmediateUiDispatcher(), new ShortcutRecorderViewModel(Settings, Shortcuts, Catalog),
                NullLogger<LauncherViewModel>.Instance, inline: Inline);
        }

        public FakeDiscoveryService Discovery { get; } = new();

        public InMemorySettingsService Settings { get; } = new();

        public FakeClipboard Clipboard { get; } = new();

        public FakeShell Shell { get; }

        public FakeListCommand List { get; } = new();

        public QuickLinkSource Links { get; }

        public InlineResultService Inline { get; }

        public ApplicationCatalog Catalog { get; }

        public ApplicationShortcutManager Shortcuts { get; }

        public LauncherViewModel ViewModel { get; }

        public string[] Headers => ViewModel.Rows.OfType<GroupHeaderRow>().Select(h => h.Title).ToArray();

        public void Dispose()
        {
            ViewModel.Dispose();
            Shortcuts.Dispose();
            Links.Dispose();
            Catalog.Dispose();
        }
    }

    [TestMethod]
    public void Calculations_ComeFirst_AndWebSearchLast()
    {
        using var f = new Fixture();

        f.ViewModel.Query = "2+2";

        Assert.AreEqual("4", f.ViewModel.Results[0].Title);
        Assert.AreEqual("Calculator", f.ViewModel.Results[0].Accessory);
        Assert.AreEqual("Copy Answer", f.ViewModel.PrimaryActionTitle);
        Assert.AreEqual("Search Google for “2+2”", f.ViewModel.Results[^1].Title);
        Assert.AreEqual("Use “2+2” with…", f.Headers[^1]);
        Assert.AreEqual("Calculator", f.Headers[0]);
        var answer = Assert.IsInstanceOfType<AnswerRow>(f.ViewModel.Rows[1]);
        Assert.AreEqual("2+2", answer.Card.Question);
        Assert.AreEqual("Four", answer.Card.AnswerLabel);
        Assert.IsFalse(answer.IsLongQuestion);
        Assert.AreSame(answer, f.ViewModel.SelectedRow);
    }

    [TestMethod]
    public async Task Enter_CopiesTheAnswer()
    {
        using var f = new Fixture();
        f.ViewModel.Query = "6 * 7";

        await f.ViewModel.ExecuteSelectedAsync();

        Assert.AreEqual("42", f.Clipboard.Text);
    }

    [TestMethod]
    public void ApplicationsStayBetweenAnswersAndFallbacks()
    {
        using var f = new Fixture();

        f.ViewModel.Query = "fire";

        Assert.AreEqual("Firefox", f.ViewModel.Results[0].Title, "no answer for plain text, so the app is first");
        CollectionAssert.AreEqual(new[] { "Applications", "Use “fire” with…" }, f.Headers);
        Assert.IsFalse(f.ViewModel.IsEmpty, "a web search is always offered");
    }

    [TestMethod]
    public async Task TurnedOffProviders_DisappearFromResults()
    {
        using var f = new Fixture();
        await f.Settings.UpdateAsync(s => s with { DisabledCommands = [CalculatorProvider.ProviderId, WebSearchProvider.ProviderId] });

        f.ViewModel.Query = "2+2";

        Assert.IsTrue(f.ViewModel.IsEmpty);
    }

    [TestMethod]
    public void SystemSettings_AreFoundByTyping_InTheirOwnGroup()
    {
        var settings = new InMemorySettingsService();
        using var source = new SystemSettingsSource(new SystemSettingsLibrary(new SystemSettingsTests.FakeSettings()), settings);
        using var f = new Fixture([source]);

        f.ViewModel.Query = string.Empty;
        CollectionAssert.DoesNotContain(f.Headers, "System Settings", "dozens of pages would bury everything else");

        f.ViewModel.Query = "wireless";
        Assert.AreEqual("Wi-Fi", f.ViewModel.Results[0].Title);
        Assert.AreEqual("System Setting", f.ViewModel.Results[0].Accessory);
        CollectionAssert.Contains(f.Headers, "System Settings");
        Assert.AreEqual("Open Setting", f.ViewModel.PrimaryActionTitle);
    }

    [TestMethod]
    public async Task QuickLinks_AreSearchableAndFillTheSearchBoxForText()
    {
        using var f = new Fixture();
        await f.Settings.UpdateAsync(s => s with { QuickLinks = [new QuickLink { Id = "gh", Name = "GitHub", Url = "https://github.com/search?q={query}", Keyword = "gh" }] });

        f.ViewModel.Query = string.Empty;
        CollectionAssert.Contains(f.Headers, "Quick Links");

        f.ViewModel.Query = "github";
        Assert.AreEqual("GitHub", f.ViewModel.Results[0].Title);
        Assert.AreEqual("Quick Link", f.ViewModel.Results[0].Accessory);
        Assert.AreEqual("Enter Text…", f.ViewModel.PrimaryActionTitle);
        await f.ViewModel.ExecuteSelectedAsync();
        Assert.AreEqual("gh ", f.ViewModel.Query, "the keyword is typed for you");

        f.ViewModel.Query = "gh keynova";
        Assert.AreEqual("Search GitHub for “keynova”", f.ViewModel.Results[0].Title);
        await f.ViewModel.ExecuteSelectedAsync();
        Assert.AreEqual("https://github.com/search?q=keynova", f.Shell.OpenedUrls.Single().AbsoluteUri);
    }

    [TestMethod]
    public async Task ListCommands_OpenTheirOwnList()
    {
        using var f = new Fixture();
        f.ViewModel.Query = "test list";
        Assert.AreEqual("Open Command", f.ViewModel.PrimaryActionTitle);

        await f.ViewModel.ExecuteSelectedAsync();

        Assert.AreSame(f.List, f.ViewModel.ActiveList);
        Assert.AreEqual(string.Empty, f.ViewModel.Query);
        Assert.AreEqual("Search the test list…", f.ViewModel.Placeholder);
        CollectionAssert.AreEqual(new[] { "Everything" }, f.Headers);
        CollectionAssert.AreEqual(new[] { "First ", "Second " }, f.ViewModel.Results.Select(r => r.Title).ToArray());

        f.ViewModel.Query = "abc";
        CollectionAssert.AreEqual(new[] { string.Empty, "abc" }, f.List.Queries);
        Assert.AreEqual("First abc", f.ViewModel.Results[0].Title);
        Assert.AreEqual("Use First abc", f.ViewModel.PrimaryActionTitle);
    }

    [TestMethod]
    public void Escape_LeavesTheListBeforeHiding()
    {
        using var f = new Fixture();
        var hides = 0;
        f.ViewModel.HideRequested += (_, _) => hides++;
        f.ViewModel.EnterList(f.List);
        f.ViewModel.Query = "abc";

        f.ViewModel.Escape();

        Assert.IsNull(f.ViewModel.ActiveList);
        Assert.AreEqual(string.Empty, f.ViewModel.Query);
        Assert.AreEqual(1, f.List.Closed);
        Assert.AreEqual(0, hides);
        CollectionAssert.Contains(f.Headers, "Applications");

        f.ViewModel.Escape();
        Assert.AreEqual(1, hides);
    }

    [TestMethod]
    public void HidingTheLauncher_ClosesTheList()
    {
        using var f = new Fixture();
        f.ViewModel.EnterList(f.List);

        f.ViewModel.OnHidden();

        Assert.IsFalse(f.ViewModel.IsInList);
        Assert.AreEqual(1, f.List.Closed);
    }

    [TestMethod]
    public void SlowLists_KeepTheirRowsUntilNewOnesArrive_AndIgnoreStaleAnswers()
    {
        using var f = new Fixture();
        f.ViewModel.EnterList(f.List);
        Assert.HasCount(2, f.ViewModel.Results);

        var first = new TaskCompletionSource<IReadOnlyList<ListSection>>();
        f.List.Pending = first;
        f.ViewModel.Query = "a";
        Assert.IsTrue(f.ViewModel.IsSearching);
        Assert.HasCount(2, f.ViewModel.Results, "previous rows stay while searching");

        var second = new TaskCompletionSource<IReadOnlyList<ListSection>>();
        f.List.Pending = second;
        f.ViewModel.Query = "ab";
        first.SetResult([new ListSection(null, [f.List.Item("stale", "Stale")])]);
        Assert.AreNotEqual("Stale", f.ViewModel.Results[0].Title, "an older search never overwrites a newer one");

        second.SetResult([new ListSection("Found", [f.List.Item("x", "Fresh")])]);
        SpinWait.SpinUntil(() => !f.ViewModel.IsSearching, TimeSpan.FromSeconds(2));
        Assert.AreEqual("Fresh", f.ViewModel.Results.Single().Title);
    }

    [TestMethod]
    public void EmptyAndFailingLists_SayWhatHappened()
    {
        using var f = new Fixture();
        f.List.Results = _ => [];
        f.ViewModel.EnterList(f.List);
        Assert.IsTrue(f.ViewModel.IsEmpty);
        Assert.AreEqual("Nothing in the test list.", f.ViewModel.EmptyTitle);

        f.List.Results = _ => throw new IOException("disk gone");
        f.ViewModel.Query = "x";
        Assert.AreEqual(NoticeKind.Error, f.ViewModel.NoticeKind);
        StringAssert.Contains(f.ViewModel.Notice, "disk gone");
    }

    [TestMethod]
    public async Task ActionsThatKeepTheLauncherOpen_RefreshTheList()
    {
        using var f = new Fixture();
        var items = new List<string> { "one", "two" };
        f.List.Results = _ => [new ListSection(null, items.Select(i => new ListItem
        {
            Id = i,
            Title = i,
            Actions = [new ItemAction("delete", "Delete", "trash", _ =>
            {
                items.Remove(i);
                return Task.FromResult(CommandResult.Done);
            }, HidesLauncher: false)],
        }).ToArray())];
        f.ViewModel.EnterList(f.List);

        await f.ViewModel.ExecuteSelectedAsync();

        Assert.AreEqual("two", f.ViewModel.Results.Single().Title);
        Assert.AreEqual(0, f.ViewModel.SelectedIndex);
    }

    [TestMethod]
    public async Task ShutDown_AsksFirst_AndRunsOnlyWhenConfirmed()
    {
        var power = new FakePower(PowerAction.ShutDown);
        using var f = new Fixture(new PowerCommand(PowerAction.ShutDown, power));
        f.ViewModel.Query = "shut down";

        await f.ViewModel.ExecuteSelectedAsync();
        Assert.IsTrue(f.ViewModel.Confirmation.IsOpen);
        Assert.AreEqual("Shut down the computer?", f.ViewModel.Confirmation.Title);
        Assert.IsEmpty(power.Executed);

        f.ViewModel.Escape();
        Assert.IsFalse(f.ViewModel.Confirmation.IsOpen);
        Assert.IsEmpty(power.Executed);

        f.ViewModel.OpenActionPanel();
        await f.ViewModel.ExecuteSelectedPanelActionAsync();
        Assert.IsTrue(f.ViewModel.Confirmation.IsOpen, "the action panel asks too");

        await f.ViewModel.ConfirmAsync();
        CollectionAssert.AreEqual(new[] { PowerAction.ShutDown }, power.Executed);
        Assert.IsFalse(f.ViewModel.Confirmation.IsOpen);
    }

    [TestMethod]
    public void HidingTheLauncher_CancelsAPendingConfirmation()
    {
        var power = new FakePower(PowerAction.Restart);
        using var f = new Fixture(new PowerCommand(PowerAction.Restart, power));
        f.ViewModel.Run(f.Catalog.FindItem("cmd:keynova.restart")!.Payload as IKeynovaCommand ?? throw new AssertFailedException());
        Assert.IsTrue(f.ViewModel.Confirmation.IsOpen);

        f.ViewModel.OnHidden();

        Assert.IsFalse(f.ViewModel.Confirmation.IsOpen);
        Assert.IsEmpty(power.Executed);
    }

    [TestMethod]
    public async Task PastingHidesTheLauncher_EvenWhenActionsNormallyKeepItOpen()
    {
        using var f = new Fixture();
        await f.Settings.UpdateAsync(s => s with { General = s.General with { HideAfterExecute = false } });
        var hides = 0;
        f.ViewModel.HideRequested += (_, _) => hides++;
        f.List.Results = _ => [new ListSection(null,
        [
            new ListItem { Id = "p", Title = "Paste me", Actions = [new ItemAction("paste", "Paste", "clipboard", _ => Task.FromResult(CommandResult.Done), AlwaysHidesLauncher: true)] },
            new ListItem { Id = "o", Title = "Open me", Actions = [new ItemAction("open", "Open", "file", _ => Task.FromResult(CommandResult.Done))] },
        ])];
        f.ViewModel.EnterList(f.List);

        await f.ViewModel.ExecuteSelectedAsync();
        Assert.AreEqual(1, hides);

        f.ViewModel.EnterList(f.List);
        f.ViewModel.Select(1);
        await f.ViewModel.ExecuteSelectedAsync();
        Assert.AreEqual(1, hides, "ordinary actions follow the setting");
    }

    [TestMethod]
    public void Run_OpensListsAndRunsPlainCommands()
    {
        var plain = new FakeCommand("test.plain", "Plain");
        using var f = new Fixture(plain);

        f.ViewModel.Run(f.List);
        Assert.AreSame(f.List, f.ViewModel.ActiveList);

        f.ViewModel.Run(plain);
        Assert.AreEqual(1, plain.Runs);
    }
}
