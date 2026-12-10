using Keynova.Application.Extensions;
using Keynova.Extensions.Abstractions;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Presentation;

[TestClass]
public sealed class DetailAndFormTests
{
    private static readonly DetailView Notes = new()
    {
        Title = "Keynova 1.2",
        Text = "Faster search.\nNew themes.",
        Metadata = [new DetailMetadata("Released", "10 December")],
        Actions =
        [
            new ItemAction("copy", "Copy Notes", "copy", _ => Task.FromResult(CommandResult.Success("Copied.")), HidesLauncher: false),
            new ItemAction("open", "Open Website", "globe", _ => Task.FromResult(CommandResult.Done)),
        ],
    };

    [TestMethod]
    public async Task DetailCommands_OpenAPage()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;

        await vm.OpenDetailAsync(new FakeDetailCommand(Notes));

        Assert.IsTrue(vm.IsPageOpen);
        Assert.AreEqual(("Keynova 1.2", "Faster search.\nNew themes."), (vm.Detail.Title, vm.Detail.Text));
        Assert.AreEqual("Copy Notes", vm.PrimaryActionTitle, "Enter runs the page's first action");
        StringAssert.StartsWith(vm.Announcement, "Keynova 1.2. Faster search.");

        await vm.ExecuteSelectedAsync();
        Assert.AreEqual("Copied.", vm.Notice);

        vm.OpenActionPanel();
        CollectionAssert.AreEqual(new[] { "Copy Notes", "Open Website" }, vm.ActionPanel.Rows.Select(r => r.Title).ToArray());
        vm.Escape();
        Assert.IsTrue(vm.Detail.IsOpen, "the first Escape closes the action panel");
        vm.Escape();
        Assert.IsFalse(vm.IsPageOpen);
        Assert.AreEqual("Open Application", vm.PrimaryActionTitle, "back to the selected result");
    }

    [TestMethod]
    public async Task APageThatFailsToLoad_SaysWhy()
    {
        using var fixture = new LauncherFixture();

        await fixture.ViewModel.OpenDetailAsync(new FakeDetailCommand(Notes) { Failure = new InvalidOperationException("Offline.") });

        Assert.IsTrue(fixture.ViewModel.Detail.IsOpen);
        Assert.AreEqual("Offline.", fixture.ViewModel.Detail.Error);
        Assert.IsFalse(fixture.ViewModel.Detail.IsLoading);
    }

    [TestMethod]
    public void ListItemsWithDetails_OfferShowDetails()
    {
        using var fixture = new LauncherFixture();
        var item = new ListItem { Id = "x", Title = "x", Actions = [], Detail = Notes };
        var search = new Keynova.Application.Search.SearchItem { Id = "x", Title = "x", Kind = Keynova.Application.Search.SearchItemKind.Result, Payload = item };

        var actions = fixture.ViewModel.GetActions(search);

        Assert.AreEqual("Show Details", actions.Single().Title, "the only action, so Enter shows them");
        actions.Single().Execute(CancellationToken.None);
        Assert.AreEqual("Keynova 1.2", fixture.ViewModel.Detail.Title);
    }

    [TestMethod]
    public async Task Forms_CheckTheirFields_ThenSubmit()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var command = new FakeFormCommand();

        vm.Run(command);
        Assert.IsTrue(vm.Form.IsOpen);
        Assert.HasCount(4, vm.Form.Fields);
        Assert.AreEqual("Save Note", vm.PrimaryActionTitle);
        Assert.AreEqual("low", vm.Form.Fields[2].Value, "defaults are filled in");
        Assert.AreEqual("Title *", vm.Form.Fields[0].Label);

        await vm.SubmitFormAsync();
        Assert.AreEqual("Title is required.", vm.Form.Error);
        Assert.IsEmpty(command.Submissions);

        vm.Form.Fields[0].Value = "Groceries";
        vm.Form.Fields[2].SelectedOption = vm.Form.Fields[2].Options[1];
        vm.Form.Fields[3].IsChecked = true;
        await vm.SubmitFormAsync();

        var values = command.Submissions.Single();
        Assert.AreEqual(("Groceries", "high", "true", ""), (values["title"], values["priority"], values["pinned"], values["body"]));
        Assert.IsFalse(vm.Form.IsOpen, "closes when it worked");
        Assert.AreEqual("Note saved.", vm.Notice);
    }

    [TestMethod]
    public async Task AFailedSubmission_KeepsTheFormOpen()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var command = new FakeFormCommand { Result = CommandResult.Failed("Server said no.") };
        vm.OpenForm(command);
        vm.Form.Fields[0].Value = "x";

        await vm.SubmitFormAsync();

        Assert.IsTrue(vm.Form.IsOpen);
        Assert.AreEqual("Server said no.", vm.Form.Error);
        Assert.AreEqual("x", vm.Form.Fields[0].Value, "nothing typed is lost");
    }

    [TestMethod]
    public async Task FormsThatHideTheLauncher_HideAfterSubmitting()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var hidden = 0;
        vm.HideRequested += (_, _) => hidden++;
        vm.OpenForm(new FakeFormCommand(hidesLauncher: true));
        vm.Form.Fields[0].Value = "x";

        await vm.SubmitFormAsync();

        Assert.AreEqual(1, hidden);
    }

    [TestMethod]
    public void HidingTheLauncher_ClosesPages()
    {
        using var fixture = new LauncherFixture();
        fixture.ViewModel.OpenForm(new FakeFormCommand());

        fixture.ViewModel.OnHidden();

        Assert.IsFalse(fixture.ViewModel.IsPageOpen);
    }
}

[TestClass]
public sealed class ExtensionSettingsTests
{
    private sealed class Manager : IExtensionManager
    {
        public event EventHandler? Changed;

        public List<(string Id, bool Enabled)> Calls { get; } = [];

        public IReadOnlyList<ExtensionInfo> Extensions { get; set; } =
        [
            new("keynova.themes", "Themes", "1.0.0", null, "Keynova", true, false, [], ["Themes: Night Owl"], ExtensionState.Enabled, null),
            new("com.example.weather", "Weather", "0.3.1", null, null, false, true, ["Open web links in your browser"], ["2 commands"], ExtensionState.NeedsApproval, null),
            new("broken", "broken", null, null, null, false, false, [], [], ExtensionState.Broken, "\"id\" is missing."),
        ];

        public Task SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default)
        {
            Calls.Add((id, enabled));
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task<string?> InstallAsync(string sourceDirectory, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

        public Task UninstallAsync(string id, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [TestMethod]
    public async Task CodeExtensions_AreOnlyTurnedOn_AfterAllowing()
    {
        var manager = new Manager();
        using var settings = new ExtensionsSettingsViewModel(manager, new ImmediateUiDispatcher(), () => null);
        var weather = settings.Extensions.Single(e => e.Id == "com.example.weather");

        weather.Enabled = true;
        Assert.IsTrue(weather.IsAskingApproval);
        Assert.IsFalse(weather.Enabled, "stays off while asking");
        Assert.IsEmpty(manager.Calls);
        StringAssert.Contains(weather.ApprovalMessage, "open web links in your browser");
        StringAssert.Contains(weather.ApprovalMessage, "can't limit");

        weather.CancelApprovalCommand.Execute(null);
        Assert.IsFalse(weather.IsAskingApproval);
        Assert.IsEmpty(manager.Calls);

        weather.Enabled = true;
        await weather.AllowCommand.ExecuteAsync(null);
        Assert.AreEqual(("com.example.weather", true), manager.Calls.Single());
    }

    [TestMethod]
    public void Rows_DescribeWhatEachExtensionDoes()
    {
        using var settings = new ExtensionsSettingsViewModel(new Manager(), new ImmediateUiDispatcher(), () => null);
        var themes = settings.Extensions[0];
        var weather = settings.Extensions[1];
        var broken = settings.Extensions[2];

        Assert.AreEqual("1.0.0 · by Keynova · Comes with Keynova", themes.Subtitle);
        Assert.AreEqual("Adds colour schemes only; nothing runs.", themes.Access);
        Assert.IsFalse(themes.CanRemove, "bundled");
        StringAssert.Contains(weather.Access, "Runs its own program");
        Assert.AreEqual("Off until you allow it", weather.StateText);
        Assert.IsFalse(broken.CanToggle);
        Assert.AreEqual("\"id\" is missing.", broken.Error);

        themes.Enabled = false;
        Assert.IsFalse(themes.IsAskingApproval, "turning off never asks");
    }
}
