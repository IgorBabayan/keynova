using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Application.Storage;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class EmojiCatalogTests
{
    private static readonly EmojiCatalog BuiltIn = EmojiCatalog.LoadBuiltIn();

    private static string Top(string query, int count = 1) => string.Join(" ", BuiltIn.Search(query, count).Select(e => e.Glyph));

    [TestMethod]
    public void TheBundledData_CoversEveryGroup()
    {
        Assert.IsGreaterThan(1800, BuiltIn.Entries.Count);
        var groups = BuiltIn.Entries.Select(e => e.Group).Distinct().ToHashSet();
        foreach (var group in new[] { 0, 1, 3, 4, 5, 6, 7, 8, 9, EmojiCatalog.CharactersGroup })
        {
            Assert.Contains(group, groups, EmojiCatalog.GroupNames[group]);
        }

        Assert.AreEqual(BuiltIn.Entries.Count, BuiltIn.Entries.Select(e => e.Glyph).Distinct().Count(), "each glyph once");
        Assert.IsTrue(BuiltIn.Entries.All(e => e.Name.Length > 0));
        Assert.IsTrue(BuiltIn.Entries.Zip(BuiltIn.Entries.Skip(1)).All(p => p.First.Group <= p.Second.Group || p.Second.Group == EmojiCatalog.CharactersGroup),
            "groups are contiguous, so browsing shows each once");
    }

    [TestMethod]
    [DataRow("fire", "🔥")]
    [DataRow("heart", "❤️")]
    [DataRow("smile", "😄")]
    [DataRow("thumbs up", "👍")]
    [DataRow("thumbs_up", "👍")]
    [DataRow("+1", "👍")]
    [DataRow("tada", "🎉")]
    [DataRow("red he", "❤️")]
    [DataRow("t-shirt", "👕")]
    [DataRow("ukraine", "🇺🇦")]
    [DataRow("hryvnia", "₴")]
    [DataRow("cmd", "⌘")]
    [DataRow("not equal", "≠")]
    [DataRow("→", "→")]
    [DataRow("Ω", "Ω")]
    [DataRow("FIRE", "🔥")]
    public void TheBestMatch_ComesFirst(string query, string expected)
    {
        Assert.AreEqual(expected, Top(query), query);
    }

    [TestMethod]
    public void EveryWordTyped_MustMatch()
    {
        Assert.AreEqual(string.Empty, Top("fire zebra"));
        Assert.IsTrue(BuiltIn.Search("face", 500).Count > 50);
        Assert.AreEqual(0, BuiltIn.Search("   ", 10).Count);
        Assert.AreEqual(0, BuiltIn.Search("heart", 0).Count);
        Assert.AreEqual(3, BuiltIn.Search("heart", 3).Count, "the limit holds");
        Assert.AreEqual(0, BuiltIn.Search(new string('x', 500), 10).Count, "long text is cut, not a crash");
    }

    [TestMethod]
    public void Parse_SkipsCommentsAndBrokenLines()
    {
        var catalog = EmojiCatalog.Parse(new StringReader("""
            # comment
            🔥	5	fire	flame hot	fire
            bad line
            ★	99	star
            ★	10	black star
            ✓	10	check mark
            """));

        CollectionAssert.AreEqual(new[] { "🔥", "★", "✓" }, catalog.Entries.Select(e => e.Glyph).ToArray());
        Assert.AreEqual("Fire", catalog.Entries[0].Title);
        CollectionAssert.AreEqual(new[] { "fire" }, catalog.Entries[0].Shortcodes.ToArray());
        Assert.AreEqual(string.Empty, catalog.Entries[2].Keywords);
        Assert.AreSame(catalog.Entries[1], catalog.Find("★"));
        Assert.IsNull(catalog.Find("x"));
    }

    [TestMethod]
    public void Searching_IsQuickEnoughForEveryKeystroke()
    {
        for (var i = 0; i < 50; i++)
        {
            BuiltIn.Search("heart", 120);
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            BuiltIn.Search("heart", 120);
        }

        // About 0.4 ms each on a CI machine; a generous bound so slow runners don't flake.
        Assert.IsLessThan(TimeSpan.FromMilliseconds(500), watch.Elapsed, "100 searches");
    }
}

[TestClass]
public sealed class EmojiPickerTests
{
    private const string Data = """
        😄	0	grinning face with smiling eyes	happy laugh	smile
        😀	0	grinning face	smile happy	grinning
        ❤️	0	red heart	love	heart
        🔥	5	fire	flame hot	fire
        🇺🇦	9	flag: Ukraine	ua
        →	10	right arrow	arrow next
        """;

    private readonly FakeClipboard _clipboard = new();
    private readonly InMemorySettingsService _settings = new();
    private readonly InMemoryUsageStore _usage = new();
    private readonly FakePaste _paste = new();
    private int _loads;

    private sealed class FakePaste(bool supported = true) : IPasteService
    {
        public bool IsSupported => supported;

        public int Pastes { get; private set; }

        public Task<LaunchResult> PasteAsync(CancellationToken cancellationToken)
        {
            Pastes++;
            return Task.FromResult(LaunchResult.Success);
        }
    }

    private EmojiLibrary Library(bool canPaste = true, ManualResetEventSlim? gate = null) => new(_clipboard, _settings, canPaste ? _paste : null, _usage, load: () =>
    {
        Interlocked.Increment(ref _loads);
        gate?.Wait(TimeSpan.FromSeconds(10));
        return EmojiCatalog.Parse(new StringReader(Data));
    });

    private static async Task<ListSection[]> Sections(SearchEmojiCommand command, string query) =>
        (await command.SearchAsync(query, CancellationToken.None)).ToArray();

    [TestMethod]
    public async Task NothingIsLoaded_UntilTheEmojiAreAskedFor_ThenOnce()
    {
        var library = Library();
        var command = new SearchEmojiCommand(library);
        _ = new EmojiShortcodeProvider(library);
        Assert.AreEqual(0, _loads, "creating the command and provider reads nothing");

        await Sections(command, "fire");
        await Sections(command, "heart");
        await library.LoadAsync();

        Assert.AreEqual(1, _loads);
    }

    [TestMethod]
    public async Task Paste_PutsTheEmojiInThePreviousApp_AndRemembersIt()
    {
        var command = new SearchEmojiCommand(Library());
        var fire = (await Sections(command, "fire")).Single().Items.Single();

        Assert.AreEqual("🔥   Fire", fire.Title);
        Assert.AreEqual("Travel & Places", fire.Accessory);
        Assert.AreEqual("sparkle", fire.IconKey);
        var paste = fire.Actions[0];
        Assert.AreEqual("paste", paste.Id);
        Assert.IsTrue(paste.AlwaysHidesLauncher);
        await paste.Execute(CancellationToken.None);

        Assert.AreEqual("🔥", _clipboard.Text);
        Assert.AreEqual(1, _paste.Pastes);
        Assert.IsTrue(_usage.Snapshot.ContainsKey(EmojiLibrary.UsagePrefix + "🔥"));

        await fire.Actions.Single(a => a.Id == "copy-name").Execute(CancellationToken.None);
        Assert.AreEqual("fire", _clipboard.Text);
    }

    [TestMethod]
    public async Task WithoutPasting_CopyComesFirst()
    {
        var command = new SearchEmojiCommand(Library(canPaste: false));
        var arrow = (await Sections(command, "arrow")).Single().Items.Single();

        Assert.AreEqual("copy", arrow.Actions[0].Id);
        Assert.AreEqual("text-size", arrow.IconKey, "characters look different from emoji");
        await arrow.Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("→", _clipboard.Text);
    }

    [TestMethod]
    public async Task Browsing_ShowsRecentlyUsedFirst_ThenEveryGroup()
    {
        var command = new SearchEmojiCommand(Library());
        _usage.Record(EmojiLibrary.UsagePrefix + "🔥", DateTimeOffset.UtcNow.AddMinutes(-5));
        _usage.Record(EmojiLibrary.UsagePrefix + "→", DateTimeOffset.UtcNow);
        _usage.Record("app:firefox", DateTimeOffset.UtcNow);

        var sections = await Sections(command, string.Empty);

        CollectionAssert.AreEqual(new[] { "Recently Used", "Smileys & Emotion", "Travel & Places", "Flags", "Characters" }, sections.Select(s => s.Title).ToArray());
        CollectionAssert.AreEqual(new[] { "→   Right arrow", "🔥   Fire" }, sections[0].Items.Select(i => i.Title).ToArray(), "latest first; apps aren't emoji");
        Assert.AreEqual(3, sections[1].Items.Count);
        Assert.AreNotEqual(sections[0].Items[1].Id, sections[2].Items[0].Id, "recent rows don't share ids with their group's rows");
    }

    [TestMethod]
    public async Task WithUsageTrackingOff_NothingIsRememberedOrShown()
    {
        await _settings.UpdateAsync(s => s with { General = s.General with { TrackUsage = false } });
        _usage.Record(EmojiLibrary.UsagePrefix + "🔥", DateTimeOffset.UtcNow);
        var command = new SearchEmojiCommand(Library());

        var sections = await Sections(command, string.Empty);
        await sections.Single(s => s.Title == "Flags").Items[0].Actions.Single(a => a.Id == "copy").Execute(CancellationToken.None);

        Assert.IsFalse(sections.Any(s => s.Title == "Recently Used"));
        Assert.IsFalse(_usage.Snapshot.ContainsKey(EmojiLibrary.UsagePrefix + "🇺🇦"));
    }

    [TestMethod]
    public async Task TheList_WaitsForTheData_WithoutBlocking()
    {
        using var gate = new ManualResetEventSlim();
        var command = new SearchEmojiCommand(Library(gate: gate));

        var pending = command.SearchAsync("fire", CancellationToken.None);
        Assert.IsFalse(pending.IsCompleted, "the data loads off the UI thread");
        gate.Set();

        Assert.AreEqual("🔥   Fire", (await pending).Single().Items.Single().Title);
        Assert.AreEqual("No emoji or symbols match.", command.EmptyMessage);
    }

    [TestMethod]
    public async Task Shortcodes_OfferTheBestEmoji_AboveTheResults()
    {
        var library = Library();
        await library.LoadAsync();
        var provider = new EmojiShortcodeProvider(library);

        var results = provider.GetResults(":smile");

        Assert.AreEqual("😄   Grinning face with smiling eyes", results[0].Item.Title, "the shortcode wins");
        Assert.AreEqual(InlinePlacement.Top, results[0].Placement);
        Assert.IsLessThanOrEqualTo(EmojiShortcodeProvider.MaxResults, results.Count);
        Assert.AreEqual("🔥   Fire", provider.GetResults(":fire:").Single().Item.Title, "a closing colon is fine");
    }

    [TestMethod]
    [DataRow("fire")]
    [DataRow(":")]
    [DataRow(":f")]
    [DataRow("10:30")]
    [DataRow(":8080")]
    [DataRow(": fire")]
    [DataRow(":zzzz")]
    public async Task OtherText_GetsNoEmoji(string query)
    {
        var library = Library();
        await library.LoadAsync();

        Assert.AreEqual(0, new EmojiShortcodeProvider(library).GetResults(query).Count, query);
    }

    [TestMethod]
    public async Task TheFirstShortcode_LoadsTheData_AndTheResultsFollowByThemselves()
    {
        using var gate = new ManualResetEventSlim();
        var library = Library(gate: gate);
        var provider = new EmojiShortcodeProvider(library);
        var inline = new InlineResultService([provider], _settings);
        using var changed = new SemaphoreSlim(0);
        inline.Changed += (_, _) => changed.Release();

        Assert.AreEqual(0, provider.GetResults("firefox").Count);
        Assert.AreEqual(0, _loads, "ordinary text loads nothing");
        Assert.AreEqual(0, provider.GetResults(":fire").Count, "not loaded yet");

        gate.Set();
        Assert.IsTrue(await changed.WaitAsync(TimeSpan.FromSeconds(5)), "the launcher is told to ask again");
        Assert.AreEqual("🔥   Fire", provider.GetResults(":fire").Single().Item.Title, "available as soon as it is announced");
    }

    [TestMethod]
    public void OrdinaryTyping_CostsTheShortcodeProviderNothing()
    {
        var provider = new EmojiShortcodeProvider(Library());
        string[] queries = ["firefox", "10:30", "notes", "12 * 4", ":"];

        var best = long.MaxValue;
        for (var attempt = 0; attempt < 25 && best > 0; attempt++)
        {
            for (var i = 0; i < 50; i++)
            {
                foreach (var query in queries)
                {
                    provider.GetResults(query);
                }
            }

            Thread.Sleep(100);
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                foreach (var query in queries)
                {
                    provider.GetResults(query);
                }
            }

            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.AreEqual(0, best);
        Assert.AreEqual(0, _loads);
    }
}
