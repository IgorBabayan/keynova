using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Application.Translation;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class TranslationQueryTests
{
    [TestMethod]
    [DataRow("\"good morning\" in Ukrainian", "good morning", null, "uk")]
    [DataRow("\"hello\" in uk", "hello", null, "uk", DisplayName = "a code works like a name")]
    [DataRow("from English \"hello\" in German", "hello", "en", "de")]
    [DataRow("FROM english \"Hello\" IN GERMAN", "Hello", "en", "de", DisplayName = "case only matters in the text")]
    [DataRow("from en\"hello\"in  Chinese (Traditional) ", "hello", "en", "zh-TW", DisplayName = "loose spacing")]
    [DataRow("\"say \"hi\" in French\" in it", "say \"hi\" in French", null, "it", DisplayName = "quotes and “in” inside the text")]
    [DataRow("“привіт” in en", "привіт", null, "en", DisplayName = "typographic quotes")]
    [DataRow("«bonjour» in ua", "bonjour", null, "uk")]
    public void BothTemplates_AreRead(string input, string text, string? from, string to)
    {
        Assert.AreEqual(TranslationQueryStatus.Ready, TranslationQuery.Parse(input, out var request, out _));
        Assert.AreEqual(new TranslationRequest(text, from, to), request);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("hello")]
    [DataRow("hello in Ukrainian", DisplayName = "the text is quoted")]
    [DataRow("\"hello")]
    [DataRow("\"hello\"")]
    [DataRow("\"hello\" in")]
    [DataRow("\"hello\" inuk")]
    [DataRow("\"hello\" to uk")]
    [DataRow("\"  \" in uk")]
    [DataRow("from \"hello\" in uk")]
    [DataRow("english \"hello\" in uk")]
    public void AnUnfinishedTemplate_IsIncomplete(string input) =>
        Assert.AreEqual(TranslationQueryStatus.Incomplete, TranslationQuery.Parse(input, out _, out _));

    [TestMethod]
    [DataRow("\"hello\" in ukr", "ukr")]
    [DataRow("from klingon \"hello\" in uk", "klingon")]
    public void AnUnknownLanguage_IsNamed(string input, string expected)
    {
        Assert.AreEqual(TranslationQueryStatus.UnknownLanguage, TranslationQuery.Parse(input, out _, out var unknown));
        Assert.AreEqual(expected, unknown);
    }

    [TestMethod]
    public void TheText_HasALimit()
    {
        var longest = new string('a', TranslationQuery.MaxTextLength);
        Assert.AreEqual(TranslationQueryStatus.Ready, TranslationQuery.Parse($"\"{longest}\" in uk", out _, out _));
        Assert.AreEqual(TranslationQueryStatus.TooLong, TranslationQuery.Parse($"\"{longest}a\" in uk", out _, out _));
    }

    [TestMethod]
    [DataRow("he", "Hebrew")]
    [DataRow("iw", "Hebrew")]
    [DataRow("zh-cn", "Chinese (Simplified)")]
    [DataRow("uk", "Ukrainian")]
    [DataRow("xx", "xx", DisplayName = "an unknown code shows as it is")]
    public void Codes_HaveNames(string code, string expected) => Assert.AreEqual(expected, TranslationLanguages.NameOf(code));
}

[TestClass]
public sealed class TranslateProviderTests
{
    private const string Query = "!gt: \"good morning\" in Ukrainian";

    private readonly FakeTranslationSource _source = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeClipboard _clipboard = new();
    private readonly FakeShell _shell = new();
    private readonly InMemorySettingsService _settings = new();
    private readonly SemaphoreSlim _changed = new(0);

    private TranslateProvider Create()
    {
        var provider = new TranslateProvider(new Translator(_source, _time), _clipboard, _shell, _settings);
        provider.ResultsChanged += (_, _) => _changed.Release();
        return provider;
    }

    private static ListItem Row(TranslateProvider provider, string query)
    {
        var result = provider.GetResults(query).Single();
        Assert.AreEqual(InlinePlacement.Top, result.Placement);
        return result.Item;
    }

    /// <summary>Waits until exactly one request waits for typing to pause, then lets the pause pass.</summary>
    private void Pause()
    {
        Assert.IsTrue(SpinWait.SpinUntil(() => _time.ActiveTimers == 1, TimeSpan.FromSeconds(5)));
        _time.Advance(Translator.TypingPause);
    }

    private async Task<ListItem> TranslateAsync(TranslateProvider provider, string query)
    {
        Row(provider, query);
        Pause();
        Assert.IsTrue(await _changed.WaitAsync(TimeSpan.FromSeconds(5)), "the launcher is told to ask again");
        return Row(provider, query);
    }

    [TestMethod]
    public async Task TheDefaultTemplate_DetectsTheLanguage_AndShowsACard()
    {
        _source.Answer = (_, _) => Task.FromResult(new Translation("доброго ранку", "en"));
        var provider = Create();

        var loading = Row(provider, Query);
        Assert.AreEqual("Translating…", loading.Title);
        Assert.AreEqual(new AnswerCard("good morning", "Detect language", "…", "Ukrainian", "TestTranslate") { Heading = "Translate", IsText = true }, loading.Card);
        Assert.IsEmpty(_source.Requests, "nothing is sent while typing");

        var answer = await TranslateAsync(provider, Query);

        Assert.AreEqual(new TranslationRequest("good morning", null, "uk"), _source.Requests.Single());
        Assert.AreEqual("доброго ранку", answer.Title);
        Assert.AreEqual(new AnswerCard("good morning", "English (detected)", "доброго ранку", "Ukrainian", "TestTranslate") { Heading = "Translate", IsText = true }, answer.Card);
        Assert.AreEqual(loading.Id, answer.Id, "the row stays selected");
        Assert.AreEqual("доброго ранку", answer.Detail!.Text);
    }

    [TestMethod]
    public async Task TheFromTemplate_SendsTheLanguage()
    {
        var answer = await TranslateAsync(Create(), "!gt: from English \"hello\" in German");

        Assert.AreEqual(new TranslationRequest("hello", "en", "de"), _source.Requests.Single());
        Assert.AreEqual(("English", "German"), (answer.Card!.QuestionLabel, answer.Card.AnswerLabel));
    }

    [TestMethod]
    public async Task TheActions_CopyAndOpenTheService()
    {
        var answer = await TranslateAsync(Create(), "!gt: \"hello\" in de");

        await answer.Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("hello (de)", _clipboard.Text);
        await answer.Actions[1].Execute(CancellationToken.None);
        Assert.AreEqual("hello = hello (de)", _clipboard.Text);
        await answer.Actions[2].Execute(CancellationToken.None);
        Assert.AreEqual("https://translate.example/?text=hello", _shell.OpenedUrls.Single().AbsoluteUri);
    }

    [TestMethod]
    public async Task TypingOn_SendsOnlyTheLastRequest()
    {
        var provider = Create();
        Row(provider, "!gt: \"hello\" in en");
        Row(provider, "!gt: \"hello\" in eng");
        await TranslateAsync(provider, "!gt: \"hello\" in English");
        await TranslateAsync(provider, "!gt: \"hello\" in it");

        CollectionAssert.AreEqual(new[] { "en", "it" }, _source.Requests.Select(r => r.To).ToArray());
    }

    [TestMethod]
    public async Task AKnownTranslation_IsNotAskedForAgain()
    {
        var provider = Create();
        await TranslateAsync(provider, "!gt: \"hello\" in de");
        await TranslateAsync(provider, "!gt: \"hello\" in fr");

        Assert.AreEqual("hello (de)", Row(provider, "!gt: \"hello\" in German").Title, "at once, by name too");
        Assert.HasCount(2, _source.Requests);
        Assert.AreEqual(0, _time.ActiveTimers);
    }

    [TestMethod]
    [DataRow("firefox")]
    [DataRow("!g:keynova")]
    [DataRow("!gt: \"good morning\" in ukr")]
    public void LeavingTheTranslation_CancelsIt(string next)
    {
        var provider = Create();
        Row(provider, Query);
        Assert.IsTrue(SpinWait.SpinUntil(() => _time.ActiveTimers == 1, TimeSpan.FromSeconds(5)));

        provider.GetResults(next);

        Assert.IsTrue(SpinWait.SpinUntil(() => _time.ActiveTimers == 0, TimeSpan.FromSeconds(5)));
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.IsEmpty(_source.Requests);
    }

    [TestMethod]
    public async Task ARunningRequest_IsCancelled_AndItsLateAnswerIsNotShown()
    {
        var sent = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        _source.Answer = async (_, token) =>
        {
            sent.SetResult();
            await using var registration = token.Register(cancelled.SetResult);
            await Task.Delay(Timeout.Infinite, token);
            return null!;
        };
        var provider = Create();
        Row(provider, Query);
        Pause();
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));

        provider.GetResults("firefox");

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(await _changed.WaitAsync(TimeSpan.FromMilliseconds(50)));
    }

    [TestMethod]
    public async Task AFailure_SaysWhy_AndTryAgainSendsItNow()
    {
        var answer = _source.Answer;
        _source.Answer = (_, _) => throw new HttpRequestException("busy", null, System.Net.HttpStatusCode.TooManyRequests);
        var provider = Create();

        var failed = await TranslateAsync(provider, Query);
        Assert.AreEqual("The text couldn't be translated", failed.Title);
        Assert.AreEqual("TestTranslate is refusing requests for now. Try again later, or open it in the browser.", failed.Subtitle);
        Assert.AreEqual("Open TestTranslate", failed.Actions[1].Title);
        Assert.IsNull(failed.Card);
        Row(provider, Query);
        Assert.AreEqual(0, _time.ActiveTimers, "refreshing the results doesn't ask again");

        _source.Answer = answer;
        Assert.IsFalse(failed.Actions[0].HidesLauncher);
        await failed.Actions[0].Execute(CancellationToken.None);

        Assert.IsTrue(SpinWait.SpinUntil(() => Row(provider, Query).Title == "good morning (uk)", TimeSpan.FromSeconds(5)));
        Assert.HasCount(2, _source.Requests);
    }

    [TestMethod]
    public async Task AnUnfinishedTemplate_ExplainsItself()
    {
        var provider = Create();

        foreach (var query in new[] { "!", "!g", "!gt", "!gt:" })
        {
            var hint = Row(provider, query);
            Assert.AreEqual("Translate", hint.Title, query);
            Assert.AreEqual("!gt: \"", (await hint.Actions.Single().Execute(CancellationToken.None)).Query);
        }

        Assert.IsEmpty(Row(provider, "!gt: \"hel").Actions, "Enter never replaces typed text");
        Assert.AreEqual("No language called “ukr”", Row(provider, "!gt: \"hello\" in ukr").Title);
        StringAssert.StartsWith(Row(provider, $"!gt: \"{new string('a', TranslationQuery.MaxTextLength + 1)}\" in uk").Title, "The text is too long");
        Assert.AreEqual(0, _time.ActiveTimers);
    }

    [TestMethod]
    [DataRow("firefox")]
    [DataRow("gt: \"hello\" in uk")]
    [DataRow("!gtx: \"hello\" in uk")]
    [DataRow("!w")]
    [DataRow("!g:keynova")]
    public void OtherText_GetsNothing(string query) => Assert.IsEmpty(Create().GetResults(query));

    [TestMethod]
    public async Task Fallbacks_StayQuiet_UnlessTranslationIsTurnedOff()
    {
        var web = new WebSearchProvider(_shell, _settings);
        Assert.IsEmpty(web.GetResults(Query));

        await _settings.UpdateAsync(s => s with { DisabledCommands = [TranslateProvider.ProviderId] });
        Assert.HasCount(1, web.GetResults(Query));
        Assert.IsEmpty(new InlineResultService([Create()], _settings).GetResults(Query).Top);
    }

    [TestMethod]
    public async Task AShortcutOfTheUsersOwn_WinsTheKeyword()
    {
        await _settings.UpdateAsync(s => s with
        {
            SearchShortcuts = [new SearchShortcut { Id = "gt", Name = "GitTower", Keyword = "gt", Url = "https://example.com/?q={query}" }],
        });
        var provider = Create();

        Assert.IsEmpty(provider.GetResults(Query));
        Assert.IsEmpty(provider.GetResults("!gt"));

        await _settings.UpdateAsync(s => s with { DisabledCommands = [SearchShortcutProvider.ProviderId] });
        Assert.HasCount(1, provider.GetResults(Query));
    }

    [TestMethod]
    public void OrdinarySearchText_CostsNoAllocations()
    {
        // As for the converters: zero at every JIT tier; the best of a few rounds skips one-time costs.
        var provider = Create();
        var best = long.MaxValue;
        for (var round = 0; round < 5 && best > 0; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                provider.GetResults("firefox");
                provider.GetResults("12 * 4");
            }

            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.AreEqual(0, best);
    }

    [TestMethod]
    public async Task OnlyTheLastTranslations_AreKept()
    {
        var provider = Create();
        for (var i = 0; i <= Translator.CacheSize; i++)
        {
            await TranslateAsync(provider, $"!gt: \"text {i}\" in de");
        }

        Assert.AreEqual("text 1 (de)", Row(provider, "!gt: \"text 1\" in de").Title);
        Assert.AreEqual("Translating…", Row(provider, "!gt: \"text 0\" in de").Title, "the oldest was dropped");
    }
}
