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
        Assert.AreEqual(WebSearchEngine.Google, vm.SelectedEngine.Value);

        vm.SelectedEngine = vm.Engines.Single(e => e.Value == WebSearchEngine.Brave);
        await Settle();

        Assert.AreEqual(WebSearchEngine.Brave, _settings.Current.WebSearch.Engine);
    }

    [TestMethod]
    public async Task CustomSearch_NeedsAValidUrlWithThePlaceholder()
    {
        var vm = Create();
        vm.SelectedEngine = vm.Engines.Single(e => e.Value == WebSearchEngine.Custom);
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
    public async Task SearchShortcuts_CanBeAddedEditedAndRemoved()
    {
        var vm = Create();
        CollectionAssert.AreEqual(new[] { "!g:", "!b:", "!w:", "!gpt:", "!claude:" }, vm.SearchShortcuts.Select(r => r.Trigger).ToArray());
        Assert.IsFalse(vm.CanRestoreDefaultShortcuts);

        vm.NewShortcutCommand.Execute(null);
        Assert.IsTrue(vm.IsEditingShortcut);
        Assert.IsFalse(vm.IsEditingAiShortcut);
        Assert.AreEqual("New Search Shortcut", vm.ShortcutEditorTitle);
        vm.ShortcutName = "YouTube";
        vm.ShortcutKeyword = " !YT: ";
        vm.ShortcutUrl = "https://www.youtube.com/results?search_query={query}";
        vm.SaveShortcutCommand.Execute(null);
        await Settle();

        var added = _settings.Current.SearchShortcuts[^1];
        Assert.AreEqual(("YouTube", "yt"), (added.Name, added.Keyword));
        Assert.IsFalse(vm.IsEditingShortcut);
        StringAssert.Contains(_status[^1].Message, "“!yt:”");
        Assert.AreEqual("https://www.youtube.com/results?search_query={query}", vm.SearchShortcuts[^1].Detail);

        vm.EditShortcutCommand.Execute(vm.SearchShortcuts[^1]);
        Assert.AreEqual("Edit Search Shortcut", vm.ShortcutEditorTitle);
        Assert.AreEqual("yt", vm.ShortcutKeyword);
        vm.ShortcutKeyword = "you";
        vm.SaveShortcutCommand.Execute(null);
        await Settle();
        Assert.AreEqual(("you", added.Id), (_settings.Current.SearchShortcuts[^1].Keyword, _settings.Current.SearchShortcuts[^1].Id));

        vm.RemoveShortcutCommand.Execute(vm.SearchShortcuts.Single(r => r.Keyword == "g"));
        await Settle();
        Assert.IsFalse(_settings.Current.SearchShortcuts.Any(s => s.Keyword == "g"));
        Assert.IsTrue(vm.CanRestoreDefaultShortcuts);
    }

    [TestMethod]
    public async Task AiSearchShortcuts_KeepTheirProvider_AndShowTheModel()
    {
        var vm = Create();
        var claude = vm.SearchShortcuts.Single(r => r.Keyword == "claude");
        Assert.IsTrue(claude.IsAi);
        Assert.AreEqual($"Asks Anthropic ({AiSettings.DefaultAnthropicModel}) once Ask AI is on", claude.Detail);

        await _settings.UpdateAsync(s => s with { Ai = s.Ai with { Enabled = true, Anthropic = s.Ai.Anthropic with { Model = "claude-opus-5-5" } } });
        Assert.AreEqual("Asks Anthropic (claude-opus-5-5)", vm.SearchShortcuts.Single(r => r.Keyword == "claude").Detail);

        vm.EditShortcutCommand.Execute(vm.SearchShortcuts.Single(r => r.Keyword == "claude"));
        Assert.IsTrue(vm.IsEditingAiShortcut, "an AI shortcut has no URL to edit");
        vm.ShortcutKeyword = "c";
        vm.SaveShortcutCommand.Execute(null);
        await Settle();

        var saved = _settings.Current.SearchShortcuts.Single(s => s.Id == "anthropic");
        Assert.AreEqual(("c", AiProvider.Anthropic), (saved.Keyword, saved.Ai));
    }

    [TestMethod]
    public async Task SearchShortcutMistakes_AreExplained()
    {
        var vm = Create();
        vm.NewShortcutCommand.Execute(null);

        vm.SaveShortcutCommand.Execute(null);
        Assert.AreEqual("Enter a name.", vm.ShortcutError);

        vm.ShortcutName = "Example";
        vm.ShortcutKeyword = "two words";
        vm.SaveShortcutCommand.Execute(null);
        StringAssert.Contains(vm.ShortcutError, "one word");

        vm.ShortcutKeyword = "g";
        vm.SaveShortcutCommand.Execute(null);
        StringAssert.Contains(vm.ShortcutError, "already used");

        vm.ShortcutKeyword = "ex";
        vm.ShortcutUrl = "https://example.com";
        vm.SaveShortcutCommand.Execute(null);
        StringAssert.Contains(vm.ShortcutError, "{query}");

        vm.ShortcutUrl = "javascript:alert('{query}')";
        vm.SaveShortcutCommand.Execute(null);
        StringAssert.Contains(vm.ShortcutError, "javascript:");

        vm.ShortcutName = "Changed";
        Assert.IsNull(vm.ShortcutError, "typing clears the message");

        vm.CancelShortcutCommand.Execute(null);
        Assert.IsFalse(vm.IsEditingShortcut);
        Assert.HasCount(SearchShortcuts.Defaults.Count, _settings.Current.SearchShortcuts);
    }

    [TestMethod]
    public async Task RestoreDefaults_BringsBackRemovedShortcuts_WithoutTakingKeywordsInUse()
    {
        await _settings.UpdateAsync(s => s with
        {
            SearchShortcuts = [new SearchShortcut { Id = "mine", Name = "Bandcamp", Keyword = "b", Url = "https://bandcamp.com/search?q={query}" }],
        });
        var vm = Create();
        Assert.IsTrue(vm.CanRestoreDefaultShortcuts);

        vm.RestoreDefaultShortcutsCommand.Execute(null);
        await Settle();

        CollectionAssert.AreEqual(new[] { "b", "g", "w", "gpt", "claude" }, _settings.Current.SearchShortcuts.Select(s => s.Keyword).ToArray());
        Assert.AreEqual("Bandcamp", _settings.Current.SearchShortcuts[0].Name, "the user's own “!b:” stays");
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
    public async Task FilesInTheMainSearchAndThePreview_AreOnUntilTurnedOff()
    {
        var vm = Create();
        Assert.IsTrue(vm.ShowFilesInMainSearch);
        Assert.IsTrue(vm.ShowFilePreview);

        vm.ShowFilesInMainSearch = false;
        await Settle();
        vm.ShowFilePreview = false;
        await Settle();

        Assert.IsFalse(_settings.Current.FileSearch.ShowInMainSearch);
        Assert.IsFalse(_settings.Current.FileSearch.ShowPreview);
        Assert.IsFalse(vm.ShowFilesInMainSearch);
        Assert.IsFalse(vm.ShowFilePreview);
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

[TestClass]
public sealed class SnippetSettingsTests
{
    private readonly InMemorySettingsService _settings = new();
    private readonly List<(string Message, bool Error)> _status = [];

    private CommandSettingsViewModel Create()
    {
        var vm = new CommandSettingsViewModel(_settings, true, _ => Task.FromResult<string?>(null), (m, e) => _status.Add((m, e)));
        _settings.Changed += (_, s) => vm.Load(s);
        return vm;
    }

    private static async Task Settle() => await Task.Delay(20);

    [TestMethod]
    public async Task Snippets_CanBeAddedEditedAndRemoved()
    {
        var vm = Create();
        Assert.IsFalse(vm.HasSnippets);

        vm.NewSnippetCommand.Execute(null);
        Assert.IsTrue(vm.IsEditingSnippet);
        Assert.AreEqual("New Snippet", vm.SnippetEditorTitle);
        vm.SnippetName = "Signature";
        vm.SnippetKeyword = " SIG ";
        vm.SnippetText = "Kind regards,\nIgor";
        vm.SaveSnippetCommand.Execute(null);
        await Settle();

        var added = _settings.Current.Snippets.Single();
        Assert.AreEqual(("Signature", "sig", "Kind regards,\nIgor"), (added.Name, added.Keyword, added.Text));
        Assert.IsFalse(vm.IsEditingSnippet);
        Assert.AreEqual(new SnippetRow(added.Id, "Signature", "sig", "Kind regards, …"), vm.Snippets.Single());
        StringAssert.Contains(_status[^1].Message, "“sig”");

        vm.EditSnippetCommand.Execute(vm.Snippets.Single());
        Assert.AreEqual("Edit Snippet", vm.SnippetEditorTitle);
        Assert.AreEqual("sig", vm.SnippetKeyword);
        vm.SnippetText = "Regards, {date}";
        vm.SaveSnippetCommand.Execute(null);
        await Settle();
        Assert.AreEqual(("Regards, {date}", added.Id), (_settings.Current.Snippets.Single().Text, _settings.Current.Snippets.Single().Id));

        vm.RemoveSnippetCommand.Execute(vm.Snippets.Single());
        await Settle();
        Assert.AreEqual(0, _settings.Current.Snippets.Count);
        Assert.IsFalse(vm.HasSnippets);
    }

    [TestMethod]
    public async Task ASnippetThatCouldNotWork_IsNotSaved()
    {
        var vm = Create();
        vm.NewSnippetCommand.Execute(null);
        vm.SnippetName = "Greeting";
        vm.SnippetText = "Hello {name}";
        vm.SaveSnippetCommand.Execute(null);
        await Settle();

        Assert.IsTrue(vm.HasSnippetError);
        StringAssert.Contains(vm.SnippetError, "{name}");
        Assert.IsTrue(vm.IsEditingSnippet, "the editor stays open to fix it");
        Assert.AreEqual(0, _settings.Current.Snippets.Count);

        vm.SnippetText = "Hello";
        Assert.IsFalse(vm.HasSnippetError, "editing clears the message");
        vm.CancelSnippetCommand.Execute(null);
        Assert.IsFalse(vm.IsEditingSnippet);
        StringAssert.Contains(vm.SnippetHelp, "{clipboard}");
    }
}
