using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class SearchShortcutModelTests
{
    [TestMethod]
    public void NewSettings_HaveGoogleBingWikipediaAndTheAiShortcuts()
    {
        var shortcuts = new KeynovaSettings().Normalize().SearchShortcuts;

        CollectionAssert.AreEqual(new[] { "!g:", "!b:", "!w:", "!gpt:", "!claude:" }, shortcuts.Select(s => s.Trigger).ToArray());
        Assert.AreEqual(AiProvider.OpenAI, shortcuts.Single(s => s.Keyword == "gpt").Ai);
        Assert.AreEqual(AiProvider.Anthropic, shortcuts.Single(s => s.Keyword == "claude").Ai);
        Assert.IsTrue(shortcuts.Where(s => !s.IsAi).All(s => LinkTemplates.HasPlaceholder(s.Url)));
    }

    [TestMethod]
    [DataRow("!g:keynova", "g", "keynova")]
    [DataRow("!g: avalonia ui ", "g", "avalonia ui")]
    [DataRow("!G:Kyiv", "g", "Kyiv", DisplayName = "the keyword ignores case, the text keeps it")]
    [DataRow("!w kyiv", "w", "kyiv", DisplayName = "a space works as the separator too")]
    [DataRow("!g:", "g", "")]
    [DataRow("!gpt:what is a monad", "gpt", "what is a monad")]
    public void Shortcuts_AreFoundAtTheStartOfTheSearch(string query, string keyword, string text)
    {
        var match = SearchShortcuts.Match(SearchShortcuts.Defaults, query);

        Assert.IsNotNull(match);
        Assert.AreEqual((keyword, text), (match.Value.Shortcut.Keyword, match.Value.Text));
    }

    [TestMethod]
    [DataRow("g:keynova")]
    [DataRow("!g")]
    [DataRow("!")]
    [DataRow("!:x")]
    [DataRow("!x:keynova", DisplayName = "an unknown keyword")]
    [DataRow("! g:x")]
    [DataRow("")]
    public void OtherText_IsNotAShortcut(string query)
    {
        Assert.IsNull(SearchShortcuts.Match(SearchShortcuts.Defaults, query));
    }

    [TestMethod]
    [DataRow(" !YT: ", "yt")]
    [DataRow("dev.to", "dev.to")]
    [DataRow("my-site_2", "my-site_2")]
    public void Keywords_AreNormalized(string typed, string expected) => Assert.AreEqual(expected, SearchShortcut.NormalizeKeyword(typed));

    [TestMethod]
    [DataRow("two words")]
    [DataRow("a:b")]
    [DataRow("!")]
    [DataRow("")]
    [DataRow(null)]
    [DataRow("abcdefghijklmnopqrstu", DisplayName = "longer than 20")]
    public void BadKeywords_AreRejected(string? typed) => Assert.IsNull(SearchShortcut.NormalizeKeyword(typed));

    [TestMethod]
    public void Normalize_DropsUnusableShortcutsAndKeepsTheFirstOfEachKeyword()
    {
        var settings = new KeynovaSettings
        {
            SearchShortcuts =
            [
                new SearchShortcut { Id = "a", Name = " YouTube ", Keyword = "!YT:", Url = " https://www.youtube.com/results?search_query={query} " },
                new SearchShortcut { Id = "b", Name = "Duplicate", Keyword = "yt", Url = "https://example.com/?q={query}" },
                new SearchShortcut { Id = "c", Name = "No placeholder", Keyword = "np", Url = "https://example.com" },
                new SearchShortcut { Id = "d", Name = "Script", Keyword = "js", Url = "javascript:alert('{query}')" },
                new SearchShortcut { Id = "e", Name = "", Keyword = "e", Url = "https://example.com/?q={query}" },
                new SearchShortcut { Id = "a", Name = "Same id", Keyword = "np", Url = "https://example.com/?q={query}" },
                new SearchShortcut { Id = "f", Name = "Bad provider", Keyword = "bad", Ai = (AiProvider)42 },
                new SearchShortcut { Id = "g", Name = "Claude", Keyword = "c", Url = "ignored", Ai = AiProvider.Anthropic },
            ],
        }.Normalize();

        var shortcuts = settings.SearchShortcuts;
        CollectionAssert.AreEqual(new[] { "yt", "np", "c" }, shortcuts.Select(s => s.Keyword).ToArray(), "a keyword freed by a dropped shortcut can be used again");
        Assert.AreEqual(("YouTube", "https://www.youtube.com/results?search_query={query}"), (shortcuts[0].Name, shortcuts[0].Url));
        Assert.AreNotEqual("a", shortcuts[1].Id, "ids stay unique");
        Assert.AreEqual(string.Empty, shortcuts[2].Url, "AI shortcuts keep no URL");
    }

    [TestMethod]
    public void RemovedShortcuts_StayRemoved_ButAMissingListGetsTheDefaults()
    {
        Assert.IsEmpty(new KeynovaSettings { SearchShortcuts = [] }.Normalize().SearchShortcuts);
        Assert.HasCount(SearchShortcuts.Defaults.Count, new KeynovaSettings { SearchShortcuts = null! }.Normalize().SearchShortcuts);
    }

    [TestMethod]
    public void Shortcuts_SurviveTheSettingsFile()
    {
        var settings = new KeynovaSettings
        {
            SearchShortcuts = [new SearchShortcut { Id = "yt", Name = "YouTube", Keyword = "yt", Url = "https://www.youtube.com/results?search_query={query}" }, SearchShortcuts.Defaults[4]],
        }.Normalize();

        var json = SettingsJson.Serialize(settings);
        var read = SettingsJson.Deserialize(json)!;

        StringAssert.Contains(json, "\"ai\": \"Anthropic\"");
        CollectionAssert.AreEqual(settings.SearchShortcuts.ToArray(), read.SearchShortcuts.ToArray());
        CollectionAssert.AreEqual(
            SearchShortcuts.Defaults.Select(s => s.Keyword).ToArray(),
            SettingsJson.Deserialize("{ \"schemaVersion\": 1 }")!.SearchShortcuts.Select(s => s.Keyword).ToArray(),
            "an older settings file gets the defaults");
    }
}

[TestClass]
public sealed class SearchShortcutProviderTests
{
    private readonly FakeShell _shell = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly AskAiFixture _ai = new(enabled: false);

    private InMemorySettingsService Settings => _ai.Settings;

    private SearchShortcutProvider Create() => new(_shell, _clipboard, Settings, _ai.Answers);

    [TestMethod]
    public async Task WebShortcuts_SearchTheirSite()
    {
        var result = Create().GetResults("!g:c# records").Single();

        Assert.AreEqual(InlinePlacement.Top, result.Placement);
        Assert.AreEqual("Search Google for “c# records”", result.Item.Title);
        Assert.AreEqual("!g:", result.Item.Accessory);
        await result.Item.Actions[0].Execute(CancellationToken.None);
        await result.Item.Actions[1].Execute(CancellationToken.None);
        Assert.AreEqual("https://www.google.com/search?q=c%23%20records", _shell.OpenedUrls.Single().AbsoluteUri);
        Assert.AreEqual("https://www.google.com/search?q=c%23%20records", _clipboard.Text);
    }

    [TestMethod]
    [DataRow("!b:kyiv", "https://www.bing.com/search?q=kyiv")]
    [DataRow("!w:Kyiv Metro", "https://en.wikipedia.org/wiki/Special:Search?search=Kyiv%20Metro")]
    public async Task BingAndWikipedia_HaveShortcuts(string query, string expected)
    {
        await Create().GetResults(query).Single().Item.Actions[0].Execute(CancellationToken.None);

        Assert.AreEqual(expected, _shell.OpenedUrls.Single().AbsoluteUri);
    }

    [TestMethod]
    public void OrdinarySearches_GetNothing()
    {
        var provider = Create();

        Assert.IsEmpty(provider.GetResults("firefox"));
        Assert.IsEmpty(provider.GetResults("!zz:unknown"));
        Assert.IsEmpty(provider.GetResults("!zz"));
    }

    [TestMethod]
    public async Task TypingTheBang_ListsTheShortcuts_AndChoosingOneTypesIt()
    {
        var provider = Create();

        CollectionAssert.AreEqual(new[] { "Search Google", "Search Bing", "Search Wikipedia" }, provider.GetResults("!").Select(r => r.Item.Title).ToArray(), "AI shortcuts wait for Ask AI");
        var wiki = provider.GetResults("!w").Single();
        Assert.AreEqual("Type “!w:” and the text", wiki.Item.Subtitle);

        var chosen = await wiki.Item.Actions.Single().Execute(CancellationToken.None);
        Assert.AreEqual("!w:", chosen.Query);
        Assert.IsFalse(wiki.Item.Actions.Single().HidesLauncher);

        Assert.AreEqual("Search Google", provider.GetResults("!g:").Single().Item.Title, "with no text yet it says what to type");
    }

    [TestMethod]
    public async Task AiShortcuts_AppearOnceAskAiIsOn_AndAskTheirOwnProvider()
    {
        var provider = Create();
        Assert.IsEmpty(provider.GetResults("!claude:hello"));

        await Settings.UpdateAsync(s => s with { Ai = s.Ai with { Enabled = true, Provider = AiProvider.OpenAI } });
        _ai.Store.Secrets[AiSettings.CredentialName(AiProvider.Anthropic)] = "sk-ant-test";
        CollectionAssert.IsSubsetOf(new[] { "Ask ChatGPT", "Ask Claude" }, provider.GetResults("!").Select(r => r.Item.Title).ToArray());

        var result = provider.GetResults("!claude: what is a monad").Single();
        Assert.AreEqual("Ask Claude “what is a monad”", result.Item.Title);
        Assert.AreEqual($"Anthropic · {AiSettings.DefaultAnthropicModel}", result.Item.Subtitle);
        Assert.IsEmpty(_ai.Client.Requests, "building the row sends nothing");

        var page = (await result.Item.Actions.Single().Execute(CancellationToken.None)).Page!;
        await AskAiFixture.ReadAsync(page);

        var request = _ai.Client.Requests.Single().Request;
        Assert.AreEqual((AiProvider.Anthropic, AiSettings.DefaultAnthropicModel, "what is a monad"), (request.Provider, request.Model, request.Prompt), "not the provider chosen in Settings");
        CollectionAssert.Contains(page.Metadata.ToArray(), new DetailMetadata("Provider", "Anthropic"));
    }

    [TestMethod]
    public async Task AiShortcuts_UseTheModelChosenForTheirProvider()
    {
        await Settings.UpdateAsync(s => s with { Ai = s.Ai with { Enabled = true, OpenAI = s.Ai.OpenAI with { Model = "gpt-custom" } } });

        var page = (await Create().GetResults("!gpt:hi").Single().Item.Actions.Single().Execute(CancellationToken.None)).Page!;
        await AskAiFixture.ReadAsync(page);

        Assert.AreEqual("gpt-custom", _ai.Client.Requests.Single().Request.Model);
    }

    [TestMethod]
    public async Task AiShortcuts_StayHidden_WhileTheAskAiCommandIsTurnedOff()
    {
        await Settings.UpdateAsync(s => s with { Ai = s.Ai with { Enabled = true }, DisabledCommands = [AskAiCommand.CommandId] });

        Assert.IsEmpty(Create().GetResults("!gpt:hi"));
    }

    [TestMethod]
    public async Task EditedShortcuts_TakeEffectAtOnce()
    {
        var provider = Create();
        await Settings.UpdateAsync(s => s with
        {
            SearchShortcuts = [new SearchShortcut { Id = "yt", Name = "YouTube", Keyword = "yt", Url = "https://www.youtube.com/results?search_query={query}" }],
        });

        Assert.IsEmpty(provider.GetResults("!g:removed"));
        Assert.AreEqual("Search YouTube for “lofi”", provider.GetResults("!yt:lofi").Single().Item.Title);
    }

    [TestMethod]
    public async Task OtherFallbacks_StayQuiet_ForAShortcut()
    {
        await Settings.UpdateAsync(s => s with
        {
            Ai = s.Ai with { Enabled = true },
            QuickLinks = [new QuickLink { Id = "gh", Name = "GitHub", Url = "https://github.com/search?q={query}", Keyword = "gh" }],
        });
        var web = new WebSearchProvider(_shell, Settings);
        var ask = new AskAiProvider(Settings, _ai.Answers);
        var links = new QuickLinkQueryProvider(_shell, _clipboard, Settings);

        Assert.IsEmpty(web.GetResults("!g:keynova"));
        Assert.IsEmpty(ask.GetResults("!g:keynova"));
        Assert.IsEmpty(links.GetResults("!g:keynova"));
        Assert.HasCount(1, web.GetResults("!zz:keynova"), "an unknown shortcut is ordinary text");

        await Settings.UpdateAsync(s => s with { DisabledCommands = [SearchShortcutProvider.ProviderId] });
        Assert.HasCount(1, web.GetResults("!g:keynova"), "with the shortcuts turned off the text is searched as typed");
    }
}
