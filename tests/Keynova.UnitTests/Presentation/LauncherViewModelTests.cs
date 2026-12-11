using Keynova.Application.Actions;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.ViewModels;

namespace Keynova.UnitTests.Presentation;

[TestClass]
public sealed class LauncherViewModelTests
{
    private static string[] ResultTitles(LauncherViewModel vm) => vm.Results.Select(r => r.Title).ToArray();

    private static string[] Headers(LauncherViewModel vm) => vm.Rows.OfType<GroupHeaderRow>().Select(h => h.Title).ToArray();

    [TestMethod]
    public void EmptyQuery_ShowsApplicationsThenCommands()
    {
        using var fixture = new LauncherFixture();

        CollectionAssert.AreEqual(new[] { "Applications", "Commands" }, Headers(fixture.ViewModel));
        Assert.HasCount(fixture.Discovery.Apps.Count + 1, fixture.ViewModel.Results);
        Assert.AreEqual(0, fixture.ViewModel.SelectedIndex);
        Assert.IsTrue(fixture.ViewModel.Results[0].IsSelected);
    }

    [TestMethod]
    public async Task Favorites_AreListedFirstWithNumberedShortcuts()
    {
        using var fixture = new LauncherFixture();
        await fixture.Settings.UpdateAsync(s => s with { Favorites = ["app:test:jetbrains-rider", "app:test:firefox"] });

        var vm = fixture.ViewModel;

        CollectionAssert.AreEqual(new[] { "Favorites", "Applications", "Commands" }, Headers(vm));
        CollectionAssert.AreEqual(new[] { "JetBrains Rider", "Firefox" }, ResultTitles(vm)[..2]);
        Assert.IsTrue(vm.Results[0].AccessoryIsShortcut);
        StringAssert.EndsWith(vm.Results[1].Accessory, "2");
        Assert.AreEqual(1, ResultTitles(vm).Count(t => t == "Firefox"), "favorites are not repeated");
    }

    [TestMethod]
    public void Typing_FiltersAndRanksResults()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;

        vm.Query = "vsc";

        Assert.AreEqual("Visual Studio Code", ResultTitles(vm)[0]);
        CollectionAssert.AreEqual(new[] { 0, 7, 14 }, vm.Results[0].Highlights.ToArray());
        Assert.AreEqual("Open Application", vm.PrimaryActionTitle);
    }

    [TestMethod]
    public void ResultGroups_FollowTheBestMatch()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;

        vm.Query = "rebuild";

        CollectionAssert.AreEqual(new[] { "Commands" }, Headers(vm));
        Assert.AreEqual("Run Command", vm.PrimaryActionTitle);
    }

    [TestMethod]
    public void NoMatches_ShowTheEmptyState()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;

        vm.Query = "qqqzzz";

        Assert.IsTrue(vm.IsEmpty);
        Assert.IsFalse(vm.HasSelection);
        StringAssert.Contains(vm.EmptyTitle, "qqqzzz");
    }

    [TestMethod]
    public void BeforeIndexing_ShowsTheLoadingState()
    {
        using var fixture = new LauncherFixture(index: false);

        fixture.ViewModel.Query = "fire";

        Assert.IsTrue(fixture.ViewModel.IsLoading);
        Assert.IsFalse(fixture.ViewModel.IsEmpty);
    }

    [TestMethod]
    public async Task IndexChanges_RefreshTheResults()
    {
        using var fixture = new LauncherFixture(index: false);
        var vm = fixture.ViewModel;
        vm.Query = "fire";

        await fixture.Catalog.RefreshAsync();

        Assert.AreEqual("Firefox", ResultTitles(vm)[0]);
        Assert.IsFalse(vm.IsLoading);
    }

    [TestMethod]
    public void Navigation_MovesAndClampsTheSelection()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var last = vm.Results.Count - 1;

        vm.MoveSelection(1);
        Assert.AreEqual(1, vm.SelectedIndex);
        Assert.IsFalse(vm.Results[0].IsSelected);
        Assert.IsTrue(vm.Results[1].IsSelected);

        vm.MoveSelection(-5);
        Assert.AreEqual(0, vm.SelectedIndex);

        vm.MovePage(1);
        Assert.AreEqual(Math.Min(LauncherViewModel.PageSize, last), vm.SelectedIndex);

        vm.MoveSelection(100);
        Assert.AreEqual(last, vm.SelectedIndex);
    }

    [TestMethod]
    public void SelectionChanged_IsRaisedForScrolling()
    {
        using var fixture = new LauncherFixture();
        var raised = 0;
        fixture.ViewModel.SelectionChanged += (_, _) => raised++;

        fixture.ViewModel.MoveSelection(1);

        Assert.AreEqual(1, raised);
    }

    [TestMethod]
    public async Task Enter_LaunchesTheSelectedApplicationAndHides()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var hidden = 0;
        vm.HideRequested += (_, _) => hidden++;
        vm.Query = "firefox";

        await vm.ExecuteSelectedAsync();

        Assert.AreEqual("Firefox", fixture.Launcher.Launches.Single().Entry.DisplayName);
        Assert.IsFalse(fixture.Launcher.Launches.Single().Elevated);
        Assert.AreEqual(1, hidden);
    }

    [TestMethod]
    public async Task ToggleFavorite_AddsThenRemovesTheSelectedResult()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        vm.Query = "firefox";

        await vm.ToggleFavoriteSelectedAsync();

        CollectionAssert.AreEqual(new[] { "app:test:firefox" }, fixture.Settings.Current.Favorites.ToArray());
        Assert.AreEqual(NoticeKind.Success, vm.NoticeKind);
        Assert.AreEqual("Added to Favorites.", vm.Notice);
        Assert.IsEmpty(fixture.Launcher.Launches, "toggling a favorite does not launch the result");

        await vm.ToggleFavoriteSelectedAsync();

        Assert.IsEmpty(fixture.Settings.Current.Favorites);
        Assert.AreEqual("Removed from Favorites.", vm.Notice);
    }

    [TestMethod]
    public async Task SecondaryEnter_RunsAsAdministrator()
    {
        using var fixture = new LauncherFixture();
        fixture.ViewModel.Query = "terminal";

        await fixture.ViewModel.ExecuteSelectedAsync(secondary: true);

        Assert.IsTrue(fixture.Launcher.Launches.Single().Elevated);
    }

    [TestMethod]
    public async Task HideAfterExecute_CanBeDisabled()
    {
        using var fixture = new LauncherFixture();
        await fixture.Settings.UpdateAsync(s => s with { General = s.General with { HideAfterExecute = false } });
        var hidden = 0;
        fixture.ViewModel.HideRequested += (_, _) => hidden++;
        fixture.ViewModel.Query = "discord";

        await fixture.ViewModel.ExecuteSelectedAsync();

        Assert.AreEqual(0, hidden);
        Assert.HasCount(1, fixture.Launcher.Launches);
    }

    [TestMethod]
    public async Task LaunchFailures_ReappearWithAnError()
    {
        using var fixture = new LauncherFixture();
        fixture.Launcher.NextResult = LaunchResult.Failed("Couldn't open Discord: file not found");
        var shown = 0;
        fixture.ViewModel.ShowRequested += (_, _) => shown++;
        fixture.ViewModel.Query = "discord";

        await fixture.ViewModel.ExecuteSelectedAsync();

        Assert.AreEqual(1, shown);
        Assert.AreEqual(NoticeKind.Error, fixture.ViewModel.NoticeKind);
        StringAssert.Contains(fixture.ViewModel.Notice, "file not found");
    }

    [TestMethod]
    public async Task CancelledElevation_IsSilent()
    {
        using var fixture = new LauncherFixture();
        fixture.Launcher.NextResult = LaunchResult.Cancelled;
        fixture.ViewModel.Query = "terminal";

        await fixture.ViewModel.ExecuteSelectedAsync(secondary: true);

        Assert.IsFalse(fixture.ViewModel.HasNotice);
    }

    [TestMethod]
    public async Task CommandMessages_AreShownAsSuccessNotices()
    {
        using var fixture = new LauncherFixture();
        fixture.Command.Result = Keynova.Extensions.Abstractions.CommandResult.Success("Indexed 6 applications.");
        fixture.ViewModel.Query = "rebuild";

        await fixture.ViewModel.ExecuteSelectedAsync();

        Assert.AreEqual(NoticeKind.Success, fixture.ViewModel.NoticeKind);
        Assert.AreEqual("Indexed 6 applications.", fixture.ViewModel.Notice);
    }

    [TestMethod]
    public async Task NumberedShortcuts_RunTheNthResult()
    {
        using var fixture = new LauncherFixture();
        var expected = fixture.ViewModel.Results[2].Title;

        await fixture.ViewModel.ExecuteNumberedAsync(3);
        await fixture.ViewModel.ExecuteNumberedAsync(99);

        Assert.AreEqual(expected, fixture.Launcher.Launches.Single().Entry.DisplayName);
    }

    [TestMethod]
    public void ActionPanel_OpensForTheSelectionAndClosesOnEscape()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        vm.Query = "rider";

        vm.OpenActionPanel();

        Assert.IsTrue(vm.IsActionPanelOpen);
        Assert.AreEqual("JetBrains Rider", vm.ActionPanel.Title);
        Assert.AreEqual(ActionIds.Open, vm.ActionPanel.SelectedAction!.Id);

        var hidden = 0;
        vm.HideRequested += (_, _) => hidden++;
        vm.Escape();
        Assert.IsFalse(vm.IsActionPanelOpen);
        Assert.AreEqual(0, hidden, "the first Escape only closes the panel");

        vm.Escape();
        Assert.AreEqual(1, hidden);
    }

    [TestMethod]
    public async Task ActionPanel_ExecutesTheChosenAction()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        vm.Query = "rider";
        vm.OpenActionPanel();

        vm.ActionPanel.Filter = "admin";
        await vm.ExecuteSelectedPanelActionAsync();

        Assert.IsTrue(fixture.Launcher.Launches.Single().Elevated);
        Assert.IsFalse(vm.IsActionPanelOpen);
    }

    [TestMethod]
    public void ActionPanel_NeedsASelection()
    {
        using var fixture = new LauncherFixture();
        fixture.ViewModel.Query = "qqqzzz";

        fixture.ViewModel.ToggleActionPanel();

        Assert.IsFalse(fixture.ViewModel.IsActionPanelOpen);
    }

    [TestMethod]
    public void Opening_ClearsTheQueryWhenConfigured()
    {
        using var fixture = new LauncherFixture();
        fixture.ViewModel.Query = "fire";

        fixture.ViewModel.OnOpening();

        Assert.AreEqual(string.Empty, fixture.ViewModel.Query);
    }

    [TestMethod]
    public async Task Opening_KeepsTheQueryWhenConfigured()
    {
        using var fixture = new LauncherFixture();
        await fixture.Settings.UpdateAsync(s => s with { General = s.General with { ClearSearchOnOpen = false } });
        fixture.ViewModel.Query = "fire";

        fixture.ViewModel.OnOpening();

        Assert.AreEqual("fire", fixture.ViewModel.Query);
    }

    [TestMethod]
    public async Task FocusLoss_HidesOnlyWhenConfigured()
    {
        using var fixture = new LauncherFixture();
        var hidden = 0;
        fixture.ViewModel.HideRequested += (_, _) => hidden++;

        fixture.ViewModel.OnDeactivated();
        await fixture.Settings.UpdateAsync(s => s with { General = s.General with { HideOnFocusLoss = false } });
        fixture.ViewModel.OnDeactivated();

        Assert.AreEqual(1, hidden);
    }

    [TestMethod]
    public void HotkeyProblems_StayVisibleUntilResolved()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var shortcut = Keynova.Domain.Input.Shortcut.Parse("Alt+Space");

        vm.SetHotkeyStatus(new HotkeyRegistration("launcher", shortcut, HotkeyRegistrationStatus.Conflict, "Alt + Space is already used."));
        vm.Query = "fire";
        Assert.AreEqual(NoticeKind.Warning, vm.NoticeKind);
        Assert.AreEqual("Alt + Space is already used.", vm.Notice);

        vm.SetHotkeyStatus(new HotkeyRegistration("launcher", shortcut, HotkeyRegistrationStatus.Registered));
        Assert.IsFalse(vm.HasNotice);
    }

    [TestMethod]
    public void UnsupportedHotkeys_AreExplainedOnce()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var unsupported = new HotkeyRegistration("launcher", Keynova.Domain.Input.Shortcut.Parse("Alt+Space"), HotkeyRegistrationStatus.Unsupported, "Bind keynova --toggle in your desktop settings.");

        vm.SetHotkeyStatus(unsupported);
        Assert.AreEqual(NoticeKind.Warning, vm.NoticeKind);
        StringAssert.Contains(vm.Notice, "keynova --toggle");

        vm.Query = "fire";
        Assert.IsFalse(vm.HasNotice, "it isn't something to fix in Keynova, so it doesn't stay");
        vm.SetHotkeyStatus(unsupported);
        Assert.IsFalse(vm.HasNotice, "explained once per run");
    }

    [TestMethod]
    public void ApplicationRows_RequestTheirIcons()
    {
        using var fixture = new LauncherFixture();

        Assert.HasCount(fixture.Discovery.Apps.Count, fixture.Icons.Requested);
    }

    [TestMethod]
    public void RowIndexes_PointBackIntoRows()
    {
        using var fixture = new LauncherFixture();

        foreach (var row in fixture.ViewModel.Results)
        {
            Assert.AreSame(row, fixture.ViewModel.Rows[row.RowIndex]);
        }
    }
}
