using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Settings;

[TestClass]
public sealed class CommandSettingsTests
{
    private readonly InMemorySettingsService _settings = new();
    private readonly List<(string Message, bool Error)> _status = [];
    private string? _folder;

    private CommandSettingsViewModel Create(bool clipboard = true)
    {
        var vm = new CommandSettingsViewModel(_settings, clipboard, _ => Task.FromResult(_folder), (m, e) => _status.Add((m, e)));

        // In the app the settings view model reloads it on every change.
        _settings.Changed += (_, s) => vm.Load(s);
        return vm;
    }

    private static async Task Settle() => await Task.Delay(20);

    [TestMethod]
    public async Task SearchEngine_CanBeChanged()
    {
        var vm = Create();
        Assert.AreEqual(WebSearchEngine.Google, vm.SelectedEngine.Engine);

        vm.SelectedEngine = vm.Engines.Single(e => e.Engine == WebSearchEngine.Brave);
        await Settle();

        Assert.AreEqual(WebSearchEngine.Brave, _settings.Current.WebSearch.Engine);
    }

    [TestMethod]
    public async Task CustomSearch_NeedsAValidUrlWithThePlaceholder()
    {
        var vm = Create();
        vm.SelectedEngine = vm.Engines.Single(e => e.Engine == WebSearchEngine.Custom);
        Assert.IsTrue(vm.IsCustomEngine);
        Assert.AreEqual(WebSearchEngine.Google, _settings.Current.WebSearch.Engine, "nothing changes until a URL is saved");

        vm.CustomSearchUrl = "https://kagi.com/search";
        vm.SaveCustomSearchCommand.Execute(null);
        StringAssert.Contains(vm.CustomSearchError, "{query}");

        vm.CustomSearchUrl = "javascript:{query}";
        vm.SaveCustomSearchCommand.Execute(null);
        Assert.IsTrue(vm.HasCustomSearchError);

        vm.CustomSearchUrl = "https://kagi.com/search?q={query}";
        Assert.IsFalse(vm.HasCustomSearchError, "typing clears the error");
        vm.SaveCustomSearchCommand.Execute(null);
        await Settle();

        Assert.AreEqual(WebSearchEngine.Custom, _settings.Current.WebSearch.Engine);
        Assert.AreEqual("https://kagi.com/search?q={query}", _settings.Current.WebSearch.CustomUrl);
    }

    [TestMethod]
    public async Task QuickLinks_CanBeAddedEditedAndRemoved()
    {
        var vm = Create();
        vm.NewLinkCommand.Execute(null);
        Assert.IsTrue(vm.IsEditingLink);
        Assert.AreEqual("New Quick Link", vm.LinkEditorTitle);

        vm.LinkName = "GitHub";
        vm.LinkUrl = "https://github.com/search?q={query}";
        vm.LinkKeyword = " GH ";
        vm.SaveLinkCommand.Execute(null);
        await Settle();

        var link = _settings.Current.QuickLinks.Single();
        Assert.AreEqual(("GitHub", "gh"), (link.Name, link.Keyword));
        Assert.IsFalse(vm.IsEditingLink);
        StringAssert.Contains(_status[^1].Message, "“gh ”");
        Assert.IsTrue(vm.QuickLinks.Single().TakesQuery);

        vm.EditLinkCommand.Execute(vm.QuickLinks.Single());
        Assert.AreEqual("Edit Quick Link", vm.LinkEditorTitle);
        Assert.AreEqual("gh", vm.LinkKeyword);
        vm.LinkName = "GitHub Code";
        vm.SaveLinkCommand.Execute(null);
        await Settle();
        Assert.AreEqual("GitHub Code", _settings.Current.QuickLinks.Single().Name);
        Assert.AreEqual(link.Id, _settings.Current.QuickLinks.Single().Id);

        vm.RemoveLinkCommand.Execute(vm.QuickLinks.Single());
        await Settle();
        Assert.IsEmpty(_settings.Current.QuickLinks);
        Assert.IsFalse(vm.HasQuickLinks);
    }

    [TestMethod]
    public async Task QuickLinkMistakes_AreExplained()
    {
        await _settings.UpdateAsync(s => s with { QuickLinks = [new QuickLink { Id = "a", Name = "A", Url = "https://a.example", Keyword = "gh" }] });
        var vm = Create();
        vm.NewLinkCommand.Execute(null);

        vm.SaveLinkCommand.Execute(null);
        Assert.AreEqual("Enter a name.", vm.LinkError);

        vm.LinkName = "B";
        vm.LinkUrl = "file:///etc/passwd";
        vm.SaveLinkCommand.Execute(null);
        StringAssert.Contains(vm.LinkError, "file:");

        vm.LinkUrl = "https://b.example";
        vm.LinkKeyword = "two words";
        vm.SaveLinkCommand.Execute(null);
        StringAssert.Contains(vm.LinkError, "single word");

        vm.LinkKeyword = "gh";
        vm.SaveLinkCommand.Execute(null);
        StringAssert.Contains(vm.LinkError, "already the keyword");

        vm.CancelLinkCommand.Execute(null);
        Assert.IsFalse(vm.IsEditingLink);
        Assert.HasCount(1, _settings.Current.QuickLinks);
    }

    [TestMethod]
    public async Task FileSearchFolders_DefaultToHomeAndCanBeChosen()
    {
        var vm = Create();
        Assert.IsTrue(vm.UsesHomeFolder);

        _folder = "/data/projects";
        await vm.AddFileSearchFolderCommand.ExecuteAsync(null);
        await vm.AddFileSearchFolderCommand.ExecuteAsync(null);
        await Settle();
        vm.IncludeHiddenFiles = true;
        await Settle();

        CollectionAssert.AreEqual(new[] { "/data/projects" }, _settings.Current.FileSearch.Folders.ToArray());
        Assert.IsTrue(_settings.Current.FileSearch.IncludeHidden);
        Assert.IsFalse(vm.UsesHomeFolder);
        StringAssert.Contains(_status[^1].Message, "already");

        vm.RemoveFileSearchFolderCommand.Execute("/data/projects");
        await Settle();
        Assert.IsTrue(vm.UsesHomeFolder);
    }

    [TestMethod]
    public async Task ClipboardHistory_SettingsAreSaved()
    {
        var vm = Create();
        Assert.IsFalse(vm.ClipboardHistoryEnabled);

        vm.ClipboardHistoryEnabled = true;
        vm.ClipboardMaxEntries = 120;
        await Settle();
        vm.NewExcludedApplication = "Bitwarden";
        vm.AddExcludedApplicationCommand.Execute(null);
        await Settle();

        Assert.IsTrue(_settings.Current.ClipboardHistory.Enabled);
        Assert.AreEqual(120, _settings.Current.ClipboardHistory.MaxEntries);
        Assert.AreEqual(OperatingSystem.IsWindows() ? "Bitwarden.exe" : "Bitwarden", _settings.Current.ClipboardHistory.ExcludedApplications.Single());
        Assert.AreEqual(string.Empty, vm.NewExcludedApplication);

        vm.RemoveExcludedApplicationCommand.Execute(vm.ExcludedApplications.Single());
        await Settle();
        Assert.IsFalse(vm.HasExcludedApplications);
    }

    [TestMethod]
    public void Settings_ListCommandsAndInlineProvidersWithAvailability()
    {
        using var fixture = new SettingsFixture();
        var power = new FakePower();
        using var vm = new SettingsViewModel(fixture.Settings, fixture.AutoStart, fixture.Catalog, new Keynova.Application.Catalog.CatalogRefresher(),
            fixture.AppShortcuts, fixture.LauncherHotkey, new Keynova.Platform.Abstractions.Fallback.FallbackCapabilityService(),
            new FakeDirectories(fixture.Root), new Keynova.UnitTests.Presentation.ImmediateUiDispatcher(), NullLogger<SettingsViewModel>.Instance,
            new CommandRegistry([new PowerCommand(PowerAction.ShutDown, power)]), inline: new InlineResultService([new CalculatorProvider(new FakeClipboard())], fixture.Settings));

        var shutDown = vm.Commands.Single(c => c.Id == "keynova.shut-down");
        Assert.IsFalse(shutDown.IsAvailable);
        Assert.AreEqual("Not available on this platform yet.", shutDown.CommandLine);

        var calculator = vm.Commands.Single(c => c.Id == CalculatorProvider.ProviderId);
        Assert.IsTrue(calculator.IsAvailable);
        StringAssert.Contains(calculator.CommandLine, "calculation");
        calculator.Enabled = false;
        CollectionAssert.Contains(fixture.Settings.Current.DisabledCommands.ToArray(), CalculatorProvider.ProviderId);
        Assert.IsFalse(vm.CommandSettings.IsClipboardSupported, "fallback platforms have no clipboard history yet");
    }
}
