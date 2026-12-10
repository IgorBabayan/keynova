using Keynova.Application.Actions;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Application.Storage;
using Keynova.Presentation.ViewModels;
using Keynova.Tests.Shared;
using Keynova.UnitTests.Presentation;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Storage;

[TestClass]
public sealed class LauncherStorageTests
{
    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Catalog = new ApplicationCatalog(Discovery, new CommandRegistry([new FakeCommand("test.cmd", "Some Command")]), Settings,
                new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance, Usage, Aliases);
            Catalog.RefreshAsync().GetAwaiter().GetResult();
            var opener = new ApplicationOpener(Launcher, new FakeActivation(), NullLogger<ApplicationOpener>.Instance, Usage, Settings);
            Shortcuts = new ApplicationShortcutManager(new FakeHotkeyService(), Settings, Catalog, opener, NullLogger<ApplicationShortcutManager>.Instance);
            ViewModel = new LauncherViewModel(new SearchService(Catalog), Catalog, new ActionService(Launcher, opener, new FakeClipboard(), Settings),
                Settings, new NullIconCache(), new ImmediateUiDispatcher(), new ShortcutRecorderViewModel(Settings, Shortcuts, Catalog),
                NullLogger<LauncherViewModel>.Instance, Usage, Aliases);
        }

        public FakeDiscoveryService Discovery { get; } = new();

        public InMemorySettingsService Settings { get; } = new();

        public InMemoryUsageStore Usage { get; } = new();

        public InMemoryAliasStore Aliases { get; } = new();

        public FakeLauncher Launcher { get; } = new();

        public ApplicationCatalog Catalog { get; }

        public ApplicationShortcutManager Shortcuts { get; }

        public LauncherViewModel ViewModel { get; }

        public void Dispose()
        {
            ViewModel.Dispose();
            Shortcuts.Dispose();
            Catalog.Dispose();
        }
    }

    private static string[] Group(LauncherViewModel vm, string header)
    {
        var rows = vm.Rows.ToList();
        var start = rows.FindIndex(r => r is GroupHeaderRow h && h.Title == header);
        if (start < 0)
        {
            return [];
        }

        return rows.Skip(start + 1).TakeWhile(r => r is ResultRow).Cast<ResultRow>().Select(r => r.Title).ToArray();
    }

    [TestMethod]
    public async Task EmptySearch_ShowsRecentItemsByFrecency()
    {
        using var f = new Fixture();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 5; i++)
        {
            f.Usage.Record("app:test:terminal", now);
        }

        f.Usage.Record("app:test:firefox", now);
        f.Usage.Record("cmd:test.cmd", now.AddDays(-60));
        await f.Settings.UpdateAsync(s => s with { Favorites = ["app:test:discord"] });
        f.Usage.Record("app:test:discord", now);

        CollectionAssert.AreEqual(new[] { "Terminal", "Firefox", "Some Command" }, Group(f.ViewModel, "Recent"));
        // The only command is already under Recent, so there is no separate Commands group.
        CollectionAssert.AreEqual(new[] { "Favorites", "Recent", "Applications" }, f.ViewModel.Rows.OfType<GroupHeaderRow>().Select(h => h.Title).ToArray());
        CollectionAssert.DoesNotContain(Group(f.ViewModel, "Applications"), "Terminal", "recent items are not repeated");
    }

    [TestMethod]
    public void Recent_IsLimitedAndHiddenWhenTrackingIsOff()
    {
        using var f = new Fixture();
        foreach (var app in f.Discovery.Apps)
        {
            f.Usage.Record("app:" + app.Id, DateTimeOffset.UtcNow);
        }

        Assert.HasCount(LauncherViewModel.RecentCount, Group(f.ViewModel, "Recent"));

        f.Settings.UpdateAsync(s => s with { General = s.General with { TrackUsage = false } }).GetAwaiter().GetResult();
        Assert.IsEmpty(Group(f.ViewModel, "Recent"));
    }

    [TestMethod]
    public async Task OpeningSomething_PutsItInRecent()
    {
        using var f = new Fixture();
        f.ViewModel.Query = "rider";

        await f.ViewModel.ExecuteSelectedAsync();
        f.ViewModel.Query = string.Empty;

        CollectionAssert.AreEqual(new[] { "JetBrains Rider" }, Group(f.ViewModel, "Recent"));
    }

    [TestMethod]
    public async Task SetAlias_IsOfferedAndSaved()
    {
        using var f = new Fixture();
        f.ViewModel.Query = "rider";
        var action = f.ViewModel.GetActions(f.ViewModel.SelectedRow!.Item).Single(a => a.Id == ActionIds.SetAlias);
        Assert.AreEqual("Set Alias…", action.Title);

        await f.ViewModel.ExecuteAsync(action);
        Assert.IsTrue(f.ViewModel.AliasEditor.IsOpen);
        f.ViewModel.AliasEditor.Text = " RR ";
        await f.ViewModel.SaveAliasAsync();

        Assert.IsFalse(f.ViewModel.AliasEditor.IsOpen);
        Assert.AreEqual("rr", f.Aliases.Snapshot["app:test:jetbrains-rider"]);
        StringAssert.Contains(f.ViewModel.Notice, "Type \"rr\"");
        f.ViewModel.Query = "rr";
        Assert.AreEqual("JetBrains Rider", f.ViewModel.Results[0].Title);
        Assert.AreEqual("Change Alias…", f.ViewModel.GetActions(f.ViewModel.SelectedRow!.Item).Single(a => a.Id == ActionIds.SetAlias).Title);
    }

    [TestMethod]
    public async Task AliasErrors_KeepTheEditorOpen()
    {
        using var f = new Fixture();
        await f.Aliases.SetAsync("app:test:firefox", "ff");
        var rider = f.Catalog.FindItem("app:test:jetbrains-rider")!;
        f.ViewModel.AliasEditor.Begin(rider);

        f.ViewModel.AliasEditor.Text = "two words";
        await f.ViewModel.SaveAliasAsync();
        StringAssert.Contains(f.ViewModel.AliasEditor.Error, "single word");

        f.ViewModel.AliasEditor.Text = "FF";
        Assert.IsFalse(f.ViewModel.AliasEditor.HasError, "typing clears the error");
        await f.ViewModel.SaveAliasAsync();
        StringAssert.Contains(f.ViewModel.AliasEditor.Error, "already used");
        Assert.IsTrue(f.ViewModel.AliasEditor.IsOpen);
    }

    [TestMethod]
    public async Task EmptyAlias_RemovesIt()
    {
        using var f = new Fixture();
        await f.Aliases.SetAsync("app:test:firefox", "ff");
        f.ViewModel.AliasEditor.Begin(f.Catalog.FindItem("app:test:firefox")!);
        Assert.AreEqual("ff", f.ViewModel.AliasEditor.Text, "the current alias is prefilled");

        f.ViewModel.AliasEditor.Text = string.Empty;
        await f.ViewModel.SaveAliasAsync();

        Assert.IsEmpty(f.Aliases.Snapshot);
    }

    [TestMethod]
    public void Escape_ClosesTheAliasEditorFirst()
    {
        using var f = new Fixture();
        var hides = 0;
        f.ViewModel.HideRequested += (_, _) => hides++;
        f.ViewModel.AliasEditor.Begin(f.Catalog.FindItem("app:test:firefox")!);

        f.ViewModel.Escape();

        Assert.IsFalse(f.ViewModel.AliasEditor.IsOpen);
        Assert.AreEqual(0, hides);
    }
}
