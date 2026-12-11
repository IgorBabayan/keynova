using System.Globalization;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class SnippetTemplateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 14, 5, 9, TimeSpan.FromHours(2));
    private static readonly CultureInfo Ukrainian = CultureInfo.GetCultureInfo("uk-UA");

    private static string Expand(string text, string? clipboard = null, CultureInfo? culture = null) =>
        SnippetTemplate.Expand(text, Now, culture ?? CultureInfo.InvariantCulture, clipboard, () => new Guid("0f8fad5b-d9cb-469f-a165-70867728950e"));

    [TestMethod]
    [DataRow("Hello", "Hello")]
    [DataRow("Today is {date}", "Today is 12/11/2026")]
    [DataRow("{time}", "14:05")]
    [DataRow("{datetime}", "12/11/2026 14:05")]
    [DataRow("{date:yyyy-MM-dd}", "2026-12-11")]
    [DataRow("{TIME:HH:mm:ss}", "14:05:09")]
    [DataRow("{date:dddd, d MMMM}", "Friday, 11 December")]
    [DataRow("id {uuid}", "id 0f8fad5b-d9cb-469f-a165-70867728950e")]
    [DataRow("{{date}} and }}", "{date} and }")]
    [DataRow("{name} stays", "{name} stays")]
    [DataRow("{date:} stays", "{date:} stays")]
    [DataRow("{uuid:x} stays", "{uuid:x} stays")]
    [DataRow("a { b", "a { b")]
    [DataRow("{", "{")]
    public void Placeholders_AreFilledIn(string text, string expected)
    {
        Assert.AreEqual(expected, Expand(text));
    }

    [TestMethod]
    public void DatesFollowTheUsersFormat()
    {
        Assert.AreEqual("11.12.2026", Expand("{date}", culture: Ukrainian));
        Assert.AreEqual(Ukrainian.DateTimeFormat.GetDayName(DayOfWeek.Friday), Expand("{date:dddd}", culture: Ukrainian));
    }

    [TestMethod]
    public void TheClipboard_IsInsertedAsIs()
    {
        Assert.AreEqual("Re: {date} quoted", Expand("Re: {clipboard} quoted", clipboard: "{date}"), "copied text is never expanded again");
        Assert.AreEqual("Re:  quoted", Expand("Re: {clipboard} quoted"), "an empty clipboard leaves nothing");
        Assert.IsTrue(SnippetTemplate.UsesClipboard("x {Clipboard}"));
        Assert.IsFalse(SnippetTemplate.UsesClipboard("x {date}"));
    }

    [TestMethod]
    public void PlainText_IsReturnedWithoutCopying()
    {
        const string text = "No placeholders here.";

        Assert.IsFalse(SnippetTemplate.HasPlaceholders(text));
        Assert.AreSame(text, Expand(text));
    }

    [TestMethod]
    [DataRow("Plain", null)]
    [DataRow("{date} {time:HH:mm} {clipboard} {uuid} {{literal}}", null)]
    [DataRow("Hi {name}", "“{name}” isn't a placeholder")]
    [DataRow("{date:}", "“{date:}” isn't a placeholder")]
    [DataRow("Open { brace", "has no closing")]
    public void Validation_PointsAtTheFirstProblem(string text, string? expected)
    {
        var problem = SnippetTemplate.Validate(text);

        if (expected is null)
        {
            Assert.IsNull(problem);
        }
        else
        {
            StringAssert.Contains(problem, expected);
        }
    }
}

[TestClass]
public sealed class SnippetModelTests
{
    [TestMethod]
    public void Normalize_DropsEmptyOnes_AndKeepsEachKeywordOnce()
    {
        var normalized = Snippets.Normalize(
        [
            new Snippet { Id = "a", Name = " Signature ", Keyword = " SIG ", Text = "Igor" },
            new Snippet { Id = "b", Name = "Other", Keyword = "sig", Text = "x" },
            new Snippet { Id = "a", Name = "Same id", Text = "y" },
            new Snippet { Id = "c", Name = "", Text = "no name" },
            new Snippet { Id = "d", Name = "No text", Text = "" },
            new Snippet { Id = "e", Name = "Spaces", Keyword = "two words", Text = "z" },
        ]);

        CollectionAssert.AreEqual(new[] { "Signature", "Other", "Same id", "Spaces" }, normalized.Select(s => s.Name).ToArray());
        Assert.AreEqual("sig", normalized[0].Keyword);
        Assert.IsNull(normalized[1].Keyword, "the keyword stays with the first snippet");
        Assert.AreNotEqual("a", normalized[2].Id, "duplicate ids get a new one");
        Assert.IsNull(normalized[3].Keyword);
        Assert.AreEqual(0, Snippets.Normalize(null).Length);
    }

    [TestMethod]
    public void VeryLongText_IsCut()
    {
        var normalized = Snippets.Normalize([new Snippet { Name = new string('n', 200), Text = new string('t', Snippets.MaxTextLength + 5) }]).Single();

        Assert.AreEqual(Snippets.MaxNameLength, normalized.Name.Length);
        Assert.AreEqual(Snippets.MaxTextLength, normalized.Text.Length);
    }

    [TestMethod]
    [DataRow("Kind regards,\nIgor", "Kind regards, …")]
    [DataRow("  one line  ", "one line")]
    [DataRow("\r\nAfter blank lines\r\nmore", "After blank lines …")]
    public void Preview_ShowsTheFirstLine(string text, string expected)
    {
        Assert.AreEqual(expected, Snippets.Preview(text));
    }

    [TestMethod]
    public void Preview_ShortensLongLines()
    {
        var preview = Snippets.Preview(new string('x', 200));

        Assert.AreEqual(70, preview.Length);
        Assert.IsTrue(preview.EndsWith('…'));
    }

    [TestMethod]
    public void Problems_AreExplained()
    {
        Snippet[] existing = [new() { Id = "1", Name = "Sig", Keyword = "sig", Text = "x" }];

        Assert.AreEqual("Enter a name.", Snippets.Problem(existing, null, "", null, null, "x"));
        Assert.AreEqual("Enter the text to paste.", Snippets.Problem(existing, null, "N", null, null, ""));
        StringAssert.Contains(Snippets.Problem(existing, null, "N", "two words", null, "x"), "one word");
        StringAssert.Contains(Snippets.Problem(existing, null, "N", "sig", "sig", "x"), "already the keyword");
        Assert.IsNull(Snippets.Problem(existing, "1", "N", "sig", "sig", "x"), "a snippet keeps its own keyword");
        StringAssert.Contains(Snippets.Problem(existing, null, "N", null, null, "{oops}"), "isn't a placeholder");
        Assert.IsNull(Snippets.Problem(existing, null, "N", "", null, "fine {date}"));
    }
}

[TestClass]
public sealed class SnippetCommandTests
{
    private static readonly Snippet Signature = new() { Id = "sig", Name = "Email signature", Keyword = "sig", Text = "Kind regards,\nIgor" };
    private static readonly Snippet Address = new() { Id = "addr", Name = "Home address", Keyword = ";addr", Text = "Khreshchatyk 1, Kyiv" };
    private static readonly Snippet Stamp = new() { Id = "stamp", Name = "Date stamp", Text = "[{date:yyyy-MM-dd}] {clipboard}" };

    private readonly InMemorySettingsService _settings = new(new KeynovaSettings { Snippets = [Signature, Address, Stamp] });
    private readonly CountingClipboard _clipboard = new();
    private readonly FakePaste _paste = new();

    private sealed class CountingClipboard : IClipboardService
    {
        public string? Text { get; set; }

        public int Reads { get; private set; }

        public Task SetTextAsync(string text, CancellationToken cancellationToken)
        {
            Text = text;
            return Task.CompletedTask;
        }

        public Task<string?> GetTextAsync(CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Text);
        }
    }

    private sealed class FakePaste(bool supported = true) : IPasteService
    {
        public bool IsSupported => supported;

        public List<string?> Pasted { get; } = [];

        public Func<string?>? ClipboardAtPaste { get; set; }

        public Task<LaunchResult> PasteAsync(CancellationToken cancellationToken)
        {
            Pasted.Add(ClipboardAtPaste?.Invoke());
            return Task.FromResult(LaunchResult.Success);
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private SnippetPaster Paster(bool canPaste = true) => new(
        _clipboard, canPaste ? _paste : null, new FixedTime(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero)), CultureInfo.InvariantCulture);

    [TestMethod]
    public async Task Enter_PastesTheFilledInText_IntoThePreviousApp()
    {
        _paste.ClipboardAtPaste = () => _clipboard.Text;
        _clipboard.Text = "copied words";
        var paste = Paster().Actions(Stamp)[0];

        Assert.AreEqual("paste", paste.Id);
        Assert.IsTrue(paste.AlwaysHidesLauncher, "the previous app must be in front to receive the paste");
        await paste.Execute(CancellationToken.None);

        Assert.AreEqual("[2026-12-11] copied words", _paste.Pasted.Single());
    }

    [TestMethod]
    public async Task TheClipboard_IsOnlyReadWhenTheSnippetUsesIt()
    {
        var paster = Paster();

        await paster.ExpandAsync(Signature, CancellationToken.None);
        await paster.ExpandAsync(Snippets.Normalize([new Snippet { Name = "d", Text = "{date}" }])[0], CancellationToken.None);
        Assert.AreEqual(0, _clipboard.Reads);

        await paster.ExpandAsync(Stamp, CancellationToken.None);
        Assert.AreEqual(1, _clipboard.Reads);
    }

    [TestMethod]
    public async Task WithoutPasting_CopyComesFirst()
    {
        var actions = Paster(canPaste: false).Actions(Signature);

        CollectionAssert.AreEqual(new[] { "copy" }, actions.Select(a => a.Id).ToArray());
        await actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("Kind regards,\nIgor", _clipboard.Text);
        Assert.IsEmpty(_paste.Pasted);
    }

    [TestMethod]
    public void Details_ShowTheSavedTextAndKeyword()
    {
        var detail = Paster().Detail(Stamp with { Keyword = "ds" });

        Assert.AreEqual("Date stamp", detail.Title);
        Assert.AreEqual("[{date:yyyy-MM-dd}] {clipboard}", detail.Text, "placeholders as written");
        Assert.AreEqual(new DetailMetadata("Keyword", "ds"), detail.Metadata.Single());
        Assert.AreEqual("paste", detail.Actions[0].Id);
    }

    [TestMethod]
    public async Task Snippets_AreInTheMainSearch_FoundByKeyword()
    {
        using var source = new SnippetSource(_settings, Paster());
        using var catalog = new ApplicationCatalog(new FakeDiscoveryService(), new CommandRegistry([]), _settings, new CatalogRefresher(),
            NullLogger<ApplicationCatalog>.Instance, sources: [source]);
        await catalog.RefreshAsync();

        var items = source.GetItems();
        Assert.AreEqual(3, items.Count);
        Assert.AreEqual("Kind regards, …", items[0].Subtitle);
        Assert.AreEqual("Snippet", items[0].Accessory);
        CollectionAssert.AreEqual(new[] { "sig" }, items[0].Keywords.ToArray());

        var top = new SearchService(catalog).Search("sig", 5, CancellationToken.None).First();
        Assert.AreEqual("Email signature", top.Item.Title);
        Assert.AreEqual("Home address", new SearchService(catalog).Search(";addr", 5, CancellationToken.None).First().Item.Title);
    }

    [TestMethod]
    public async Task TheIndex_IsRebuiltOnlyWhenSnippetsChange()
    {
        using var source = new SnippetSource(_settings, Paster());
        var changes = 0;
        source.Changed += (_, _) => changes++;

        await _settings.UpdateAsync(s => s with { Favorites = ["x"] });
        Assert.AreEqual(0, changes, "other settings don't touch the index");

        await _settings.UpdateAsync(s => s with { Snippets = [.. s.Snippets, new Snippet { Name = "New", Text = "t" }] });
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public async Task SearchSnippets_MatchesNamesAndKeywordsFirst_ThenText()
    {
        var command = new SearchSnippetsCommand(_settings, Paster());

        CollectionAssert.AreEqual(new[] { "Email signature", "Home address", "Date stamp" }, await Titles(command, ""));
        CollectionAssert.AreEqual(new[] { "Home address" }, await Titles(command, "kyiv"), "found by its text");
        CollectionAssert.AreEqual(new[] { "Home address" }, await Titles(command, "home"));
        Assert.AreEqual("Email signature", (await Titles(command, "sig"))[0]);
        Assert.AreEqual(0, (await Titles(command, "nothing like it")).Length);
        Assert.AreEqual("No snippets match.", command.EmptyMessage);

        var empty = new SearchSnippetsCommand(new InMemorySettingsService(), Paster());
        StringAssert.Contains(empty.EmptyMessage, "Create Snippet");
    }

    [TestMethod]
    public async Task CreateSnippet_SavesFromTheLauncher()
    {
        var command = new CreateSnippetCommand(_settings);

        var result = await command.SubmitAsync(new Dictionary<string, string> { ["name"] = "Phone", ["keyword"] = "Tel", ["text"] = "+380 00 000 0000" }, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Success, result.Status);
        StringAssert.Contains(result.Message, "“tel”");
        var saved = _settings.Current.Snippets[^1];
        Assert.AreEqual(("Phone", "tel", "+380 00 000 0000"), (saved.Name, saved.Keyword, saved.Text));
        Assert.AreEqual(FormFieldKind.MultilineText, command.Form.Fields.Single(f => f.Id == "text").Kind);
    }

    [TestMethod]
    public async Task CreateSnippet_RefusesWhatCouldNotWork()
    {
        var command = new CreateSnippetCommand(_settings);

        var taken = await command.SubmitAsync(new Dictionary<string, string> { ["name"] = "Dup", ["keyword"] = "sig", ["text"] = "x" }, CancellationToken.None);
        var unknown = await command.SubmitAsync(new Dictionary<string, string> { ["name"] = "Bad", ["text"] = "Hi {name}" }, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Failed, taken.Status);
        StringAssert.Contains(taken.Message, "already the keyword");
        Assert.AreEqual(CommandStatus.Failed, unknown.Status);
        Assert.AreEqual(3, _settings.Current.Snippets.Count, "nothing saved");
    }

    private static async Task<string[]> Titles(SearchSnippetsCommand command, string query) =>
        (await command.SearchAsync(query, CancellationToken.None)).SelectMany(s => s.Items).Select(i => i.Title).ToArray();
}
