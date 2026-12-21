using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class WebAddressTests
{
    [TestMethod]
    [DataRow("https://example.com/a?b=c", "https://example.com/a?b=c")]
    [DataRow("http://localhost:5000", "http://localhost:5000/")]
    [DataRow("github.com", "https://github.com/")]
    [DataRow("github.com/IgorBabayan/keynova", "https://github.com/IgorBabayan/keynova")]
    [DataRow("www.something.example", "https://www.something.example/")]
    [DataRow("docs.microsoft.com", "https://docs.microsoft.com/")]
    [DataRow("rozetka.ua", "https://rozetka.ua/")]
    [DataRow("localhost:3000", "http://localhost:3000/")]
    [DataRow("192.168.1.1", "http://192.168.1.1/")]
    [DataRow("example.zz/page", "https://example.zz/page", DisplayName = "an unknown ending counts when there is a path")]
    public void WebAddresses_AreRecognised(string text, string expected)
    {
        Assert.AreEqual(expected, TypedTargets.ParseWebAddress(text)?.AbsoluteUri);
    }

    [TestMethod]
    [DataRow("readme.md")]
    [DataRow("setup.py")]
    [DataRow("build.sh")]
    [DataRow("notes.txt")]
    [DataRow("1.5")]
    [DataRow("visual studio")]
    [DataRow("firefox")]
    [DataRow("javascript:alert(1)")]
    [DataRow("file:///etc/passwd")]
    [DataRow("ftp://example.com")]
    [DataRow("/usr/bin")]
    [DataRow("")]
    public void OtherText_IsNotAnAddress(string text)
    {
        Assert.IsNull(TypedTargets.ParseWebAddress(text));
    }
}

[TestClass]
public sealed class LinkTemplateTests
{
    [TestMethod]
    public void Text_IsEncodedIntoThePlaceholder()
    {
        var url = LinkTemplates.Build("https://github.com/search?q={QUERY}&type=code", "a&b c/ü");

        Assert.AreEqual("https://github.com/search?q=a%26b%20c%2F%C3%BC&type=code", url!.AbsoluteUri);
    }

    [TestMethod]
    [DataRow("javascript:alert(1)")]
    [DataRow("file:///C:/Windows/System32/cmd.exe")]
    [DataRow("data:text/html,hi")]
    [DataRow(@"C:\Windows\notepad.exe")]
    [DataRow(@"\\server\share")]
    [DataRow("not a url")]
    [DataRow("")]
    public void DangerousOrInvalidLinks_AreRefused(string template)
    {
        Assert.IsNull(LinkTemplates.Build(template, "x"));
        Assert.IsNotNull(LinkTemplates.Validate(template));
    }

    [TestMethod]
    [DataRow("https://example.com/{query}")]
    [DataRow("mailto:someone@example.com")]
    [DataRow("obsidian://open?vault={query}", DisplayName = "app links are allowed")]
    public void UsableLinks_Validate(string template)
    {
        Assert.IsNull(LinkTemplates.Validate(template));
        Assert.IsNotNull(LinkTemplates.Build(template, "x"));
    }
}

[TestClass]
public sealed class CommandSettingsModelTests
{
    [TestMethod]
    public void QuickLinks_AreCleanedUp()
    {
        var settings = new KeynovaSettings
        {
            QuickLinks =
            [
                new QuickLink { Id = "a", Name = " GitHub ", Url = "https://github.com/search?q={query}", Keyword = " GH " },
                new QuickLink { Id = "b", Name = "Other", Url = "https://other.example/{query}", Keyword = "gh" },
                new QuickLink { Id = "a", Name = "Duplicate id", Url = "https://example.com" },
                new QuickLink { Name = "Bad", Url = "javascript:alert(1)" },
                new QuickLink { Name = " ", Url = "https://example.com" },
                new QuickLink { Name = "Spaced keyword", Url = "https://example.com", Keyword = "two words" },
            ],
        }.Normalize();

        var links = settings.QuickLinks;
        Assert.HasCount(4, links);
        Assert.AreEqual(("a", "GitHub", "gh"), (links[0].Id, links[0].Name, links[0].Keyword));
        Assert.IsNull(links[1].Keyword, "a keyword belongs to one link");
        Assert.AreNotEqual("a", links[2].Id, "ids are unique");
        Assert.IsNull(links[3].Keyword);
        Assert.IsTrue(links[0].TakesQuery);
        Assert.IsFalse(links[2].TakesQuery);
    }

    [TestMethod]
    public void BadCustomSearch_FallsBackToGoogle()
    {
        Assert.AreEqual(WebSearchEngine.Google, new WebSearchSettings { Engine = WebSearchEngine.Custom, CustomUrl = "https://example.com" }.Normalize().Engine);
        Assert.AreEqual(WebSearchEngine.Google, new WebSearchSettings { Engine = (WebSearchEngine)99 }.Normalize().Engine);
        var custom = new WebSearchSettings { Engine = WebSearchEngine.Custom, CustomUrl = "https://kagi.com/search?q={query}" }.Normalize();
        Assert.AreEqual(WebSearchEngine.Custom, custom.Engine);
        Assert.AreEqual("kagi.com", custom.Name);
    }

    [TestMethod]
    public void ClipboardHistory_IsOffByDefaultAndClamped()
    {
        var defaults = new KeynovaSettings().Normalize().ClipboardHistory;
        Assert.IsFalse(defaults.Enabled);
        Assert.AreEqual(50, defaults.MaxEntries);
        Assert.AreEqual(ClipboardHistorySettings.MinEntries, new ClipboardHistorySettings { MaxEntries = 1 }.Normalize().MaxEntries);
        Assert.AreEqual(ClipboardHistorySettings.MaxEntriesLimit, new ClipboardHistorySettings { MaxEntries = 100_000 }.Normalize().MaxEntries);
        CollectionAssert.AreEqual(new[] { "KeePassXC.exe" }, new ClipboardHistorySettings { ExcludedApplications = [" KeePassXC.exe ", "keepassxc.exe", ""] }.Normalize().ExcludedApplications.ToArray());
    }

    [TestMethod]
    public void NewSettings_SurviveTheSettingsFile()
    {
        var settings = new KeynovaSettings
        {
            WebSearch = new WebSearchSettings { Engine = WebSearchEngine.DuckDuckGo },
            QuickLinks = [new QuickLink { Id = "gh", Name = "GitHub", Url = "https://github.com/search?q={query}", Keyword = "gh" }],
            FileSearch = new FileSearchSettings { Folders = ["/tmp/a"], IncludeHidden = true, ShowPreview = false },
            ClipboardHistory = new ClipboardHistorySettings { Enabled = true, MaxEntries = 120, ExcludedApplications = ["vault.exe"] },
        };

        var json = SettingsJson.Serialize(settings);
        var read = SettingsJson.Deserialize(json)!;

        StringAssert.Contains(json, "\"engine\": \"DuckDuckGo\"");
        StringAssert.Contains(json, "{query}", "templates stay readable");
        Assert.AreEqual(WebSearchEngine.DuckDuckGo, read.WebSearch.Engine);
        Assert.AreEqual("gh", read.QuickLinks.Single().Keyword);
        Assert.IsTrue(read.FileSearch.IncludeHidden);
        CollectionAssert.AreEqual(new[] { "/tmp/a" }, read.FileSearch.Folders.ToArray());
        Assert.IsFalse(read.FileSearch.ShowPreview);
        Assert.IsTrue(read.FileSearch.ShowInMainSearch);

        // A settings file written before files joined the main search: both are on.
        var older = SettingsJson.Deserialize("""{ "fileSearch": { "folders": ["/tmp/a"], "includeHidden": true } }""")!;
        Assert.IsTrue(older.FileSearch.ShowInMainSearch);
        Assert.IsTrue(older.FileSearch.ShowPreview);
        Assert.AreEqual(120, read.ClipboardHistory.MaxEntries);
        Assert.IsTrue(read.ClipboardHistory.Enabled);
    }

    [TestMethod]
    public void OldSettingsFiles_GetTheNewDefaults()
    {
        var read = SettingsJson.Deserialize("""{ "schemaVersion": 1, "general": { "trackUsage": false } }""")!;

        Assert.AreEqual(WebSearchEngine.Google, read.WebSearch.Engine);
        Assert.IsEmpty(read.QuickLinks);
        Assert.IsFalse(read.ClipboardHistory.Enabled);
    }
}

[TestClass]
public sealed class WebProviderTests
{
    private readonly FakeShell _shell = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly InMemorySettingsService _settings = new();

    [TestMethod]
    public async Task WebSearch_UsesTheChosenEngine()
    {
        var provider = new WebSearchProvider(_shell, _settings);
        var result = provider.GetResults("c# records").Single();
        Assert.AreEqual(InlinePlacement.Fallback, result.Placement);
        Assert.AreEqual("Search Google for “c# records”", result.Item.Title);

        await _settings.UpdateAsync(s => s with { WebSearch = new WebSearchSettings { Engine = WebSearchEngine.DuckDuckGo } });
        result = provider.GetResults("c# records").Single();
        await result.Item.Actions[0].Execute(CancellationToken.None);

        Assert.AreEqual("Search DuckDuckGo for “c# records”", result.Item.Title);
        Assert.AreEqual("https://duckduckgo.com/?q=c%23%20records", _shell.OpenedUrls.Single().AbsoluteUri);
    }

    [TestMethod]
    public async Task TypedAddresses_OpenInTheBrowser()
    {
        var provider = new OpenTypedTargetProvider(_shell, _clipboard);

        var result = provider.GetResults("github.com/IgorBabayan").Single();
        await result.Item.Actions[0].Execute(CancellationToken.None);
        await result.Item.Actions[1].Execute(CancellationToken.None);

        Assert.AreEqual(InlinePlacement.Top, result.Placement);
        Assert.AreEqual("Open github.com/IgorBabayan", result.Item.Title);
        Assert.AreEqual("https://github.com/IgorBabayan", _shell.OpenedUrls.Single().AbsoluteUri);
        Assert.AreEqual("https://github.com/IgorBabayan", _clipboard.Text);
        Assert.IsEmpty(provider.GetResults("visual studio"));
    }

    [TestMethod]
    public async Task QuickLinks_TakeTextAfterTheirKeyword()
    {
        await _settings.UpdateAsync(s => s with
        {
            QuickLinks =
            [
                new QuickLink { Id = "gh", Name = "GitHub", Url = "https://github.com/search?q={query}", Keyword = "gh" },
                new QuickLink { Id = "wiki", Name = "Wikipedia", Url = "https://en.wikipedia.org/wiki/{query}" },
                new QuickLink { Id = "home", Name = "Home Page", Url = "https://example.com" },
            ],
        });
        var provider = new QuickLinkQueryProvider(_shell, _clipboard, _settings);

        var keyword = provider.GetResults("gh avalonia ui");
        Assert.AreEqual("Search GitHub for “avalonia ui”", keyword[0].Item.Title);
        Assert.AreEqual(InlinePlacement.Top, keyword[0].Placement);
        await keyword[0].Item.Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("https://github.com/search?q=avalonia%20ui", _shell.OpenedUrls.Single().AbsoluteUri);

        // Without a keyword the name works as one, and every searchable link is a fallback otherwise.
        Assert.AreEqual(InlinePlacement.Top, provider.GetResults("wikipedia Kyiv").Single(r => r.Placement == InlinePlacement.Top).Placement);
        var fallbacks = provider.GetResults("kyiv");
        CollectionAssert.AreEqual(new[] { "Search GitHub for “kyiv”", "Search Wikipedia for “kyiv”" }, fallbacks.Select(r => r.Item.Title).ToArray());
        Assert.IsTrue(fallbacks.All(r => r.Placement == InlinePlacement.Fallback));
    }

    [TestMethod]
    public async Task QuickLinkSource_IndexesLinksAndFollowsSettings()
    {
        using var source = new QuickLinkSource(_shell, _clipboard, _settings);
        var changes = 0;
        source.Changed += (_, _) => changes++;
        Assert.IsEmpty(source.GetItems());

        await _settings.UpdateAsync(s => s with
        {
            QuickLinks =
            [
                new QuickLink { Id = "gh", Name = "GitHub", Url = "https://github.com/search?q={query}", Keyword = "gh" },
                new QuickLink { Id = "mail", Name = "Mail", Url = "https://mail.example.com/inbox" },
            ],
        });
        await _settings.UpdateAsync(s => s with { Favorites = ["x"] });

        Assert.AreEqual(1, changes, "only Quick Link changes rebuild the index");
        var items = source.GetItems();
        Assert.AreEqual("Type “gh ” and the text", items[0].Subtitle);
        CollectionAssert.AreEqual(new[] { "gh" }, items[0].Keywords.ToArray());
        var enterText = await items[0].Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("gh ", enterText.Query, "picking a searchable link puts its keyword in the search box");
        Assert.AreEqual("mail.example.com/inbox", items[1].Subtitle);
        await items[1].Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("https://mail.example.com/inbox", _shell.OpenedUrls.Single().AbsoluteUri);
    }

    [TestMethod]
    public async Task FailedOpens_AreReported()
    {
        _shell.NextResult = Keynova.Platform.Abstractions.LaunchResult.Failed("No browser.");
        var result = new OpenTypedTargetProvider(_shell, _clipboard).GetResults("example.com").Single();

        var outcome = await result.Item.Actions[0].Execute(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Failed, outcome.Status);
        Assert.AreEqual("No browser.", outcome.Message);
    }
}
