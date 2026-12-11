using Keynova.Application.Ai;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

internal sealed class AskAiFixture
{
    public AskAiFixture(bool enabled = true, bool pasteSupported = true)
    {
        Settings = new InMemorySettingsService(new KeynovaSettings { Ai = new AiSettings { Enabled = enabled } });
        Store.Secrets[AiSettings.CredentialName(AiProvider.OpenAI)] = "sk-test";
        var keys = new ApiKeyResolver(Settings, Store, new FakeKeyCommandRunner(), new FakeKeePassXC());
        Ai = new AiService(Settings, keys, Client);
        Paste = new Paster(pasteSupported);
        Answers = new AiAnswers(Ai, Clipboard, SettingsWindow, Paste);
    }

    public InMemorySettingsService Settings { get; }

    public FakeSecretStore Store { get; } = new();

    public FakeAiClient Client { get; } = new();

    public FakeClipboard Clipboard { get; } = new();

    public FakeSettingsWindow SettingsWindow { get; } = new();

    public Paster Paste { get; }

    public AiService Ai { get; }

    public AiAnswers Answers { get; }

    public static async Task<string> ReadAsync(StreamingDetailView page)
    {
        var text = new System.Text.StringBuilder();
        await foreach (var piece in page.Stream(CancellationToken.None))
        {
            text.Append(piece);
        }

        return text.ToString();
    }

    internal sealed class Paster(bool supported) : IPasteService
    {
        public int Pastes { get; private set; }

        public bool IsSupported => supported;

        public Task<LaunchResult> PasteAsync(CancellationToken cancellationToken)
        {
            Pastes++;
            return Task.FromResult(LaunchResult.Success);
        }
    }
}

[TestClass]
public sealed class AskAiTests
{
    [TestMethod]
    public async Task TheCommand_AsksWhatIsTypedInItsForm()
    {
        var f = new AskAiFixture();
        var command = new AskAiCommand(f.Answers);

        Assert.AreEqual(FormFieldKind.MultilineText, command.Form.Fields.Single(f => f.Id == "prompt").Kind, "room for a longer question");
        Assert.AreEqual("false", command.Form.Fields.Single(f => f.Id == "include-copied").DefaultValue, "the clipboard is only sent when asked to");
        Assert.IsNull(command.Form.Validate(new Dictionary<string, string> { ["prompt"] = "hi" }));
        Assert.IsNotNull(command.Form.Validate(new Dictionary<string, string> { ["prompt"] = " " }));

        var result = await command.SubmitAsync(new Dictionary<string, string> { ["prompt"] = "  What's new?  " }, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Success, result.Status);
        Assert.AreEqual("What's new?", result.Page!.Title);
        Assert.IsEmpty(f.Client.Requests, "nothing is sent until the page reads the answer");
        Assert.AreEqual("Hello, world.", await AskAiFixture.ReadAsync(result.Page));
        Assert.AreEqual("What's new?", f.Client.Requests.Single().Request.Prompt);
    }

    [TestMethod]
    public async Task TheCommand_NeedsAQuestion()
    {
        var command = new AskAiCommand(new AskAiFixture().Answers);

        Assert.AreEqual(CommandStatus.Failed, (await command.SubmitAsync(new Dictionary<string, string>(), CancellationToken.None)).Status);
        Assert.AreEqual(CommandStatus.Failed, (await command.ExecuteAsync(CancellationToken.None)).Status, "the command line has no form to fill in");
    }

    [TestMethod]
    public void TheAnswerPage_SaysWhichModelAnswers()
    {
        var f = new AskAiFixture();

        var page = f.Answers.Create(new string('q', 200));

        Assert.IsTrue(page.Title.Length <= 90, "a long question is shortened in the title");
        CollectionAssert.AreEqual(
            new[] { new DetailMetadata("Model", AiSettings.DefaultOpenAIModel), new DetailMetadata("Provider", "OpenAI") },
            page.Metadata.ToArray());
    }

    [TestMethod]
    public async Task TheAnswer_CanBeCopiedPastedOrAskedAgain()
    {
        var f = new AskAiFixture();
        var page = f.Answers.Create("question");

        var actions = page.Actions("  The answer.  ");

        CollectionAssert.AreEqual(
            new[] { "copy-answer", "paste-answer", "follow-up", "ask-again", "copy-question", "ai-settings" },
            actions.Select(a => a.Id).ToArray());
        await actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("The answer.", f.Clipboard.Text);

        await actions[1].Execute(CancellationToken.None);
        Assert.AreEqual(1, f.Paste.Pastes);
        Assert.IsTrue(actions[1].AlwaysHidesLauncher, "the previous app must be in front to paste into it");

        var again = await actions[3].Execute(CancellationToken.None);
        Assert.AreEqual("question", again.Page!.Title);
        Assert.IsFalse(actions[3].HidesLauncher);

        await actions[5].Execute(CancellationToken.None);
        Assert.AreEqual(1, f.SettingsWindow.Shows);
    }

    [TestMethod]
    public void WithoutAnAnswer_ThereIsNothingToCopy()
    {
        var actions = new AskAiFixture().Answers.Create("question").Actions("   ");

        CollectionAssert.AreEqual(new[] { "ask-again", "copy-question", "ai-settings" }, actions.Select(a => a.Id).ToArray());
    }

    [TestMethod]
    public void WherePastingIsntSupported_ItIsntOffered()
    {
        var actions = new AskAiFixture(pasteSupported: false).Answers.Create("q").Actions("a");

        Assert.IsFalse(actions.Any(a => a.Id == "paste-answer"));
    }

    [TestMethod]
    public async Task Searches_OfferAskAi_OnceItIsOn()
    {
        var f = new AskAiFixture(enabled: false);
        var provider = new AskAiProvider(f.Settings, f.Answers);
        Assert.IsEmpty(provider.GetResults("how to rebase"), "off by default");

        await f.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Enabled = true } });
        var result = provider.GetResults("how to rebase").Single();

        Assert.AreEqual(InlinePlacement.Fallback, result.Placement);
        Assert.AreEqual("Ask OpenAI “how to rebase”", result.Item.Title);
        Assert.IsEmpty(f.Client.Requests, "building the row sends nothing");

        var outcome = await result.Item.Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("how to rebase", outcome.Page!.Title);
        Assert.IsFalse(result.Item.Actions[0].HidesLauncher, "the answer is shown in the launcher");
        CollectionAssert.AreEqual(new[] { "ask-ai", "ask-ai-copied" }, result.Item.Actions.Select(a => a.Id).ToArray());
    }

    [TestMethod]
    public async Task Searches_DontOfferIt_ForTinyQueries_OrWhenTurnedOff()
    {
        var f = new AskAiFixture();
        var provider = new AskAiProvider(f.Settings, f.Answers);

        Assert.IsEmpty(provider.GetResults("ab"));

        await f.Settings.UpdateAsync(s => s with { Ai = s.Ai with { OfferForSearches = false } });
        Assert.IsEmpty(provider.GetResults("how to rebase"));
    }

    [TestMethod]
    public async Task TheRow_NamesTheChosenProvider()
    {
        var f = new AskAiFixture();
        await f.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Provider = AiProvider.Anthropic } });

        Assert.AreEqual("Ask Anthropic “hello there”", new AskAiProvider(f.Settings, f.Answers).GetResults("hello there").Single().Item.Title);
    }
}

[TestClass]
public sealed class AskAiFollowUpTests
{
    private static async Task<AskAiFollowUpCommand> FollowUpOf(StreamingDetailView page)
    {
        var answer = await AskAiFixture.ReadAsync(page);
        var result = await page.Actions(answer).Single(a => a.Id == "follow-up").Execute(CancellationToken.None);
        return (AskAiFollowUpCommand)result.Form!;
    }

    private static Task<CommandResult> Ask(IFormCommand form, string prompt) =>
        form.SubmitAsync(new Dictionary<string, string> { ["prompt"] = prompt }, CancellationToken.None);

    [TestMethod]
    public async Task AFollowUp_IsAnsweredInTheContextOfTheConversation()
    {
        var f = new AskAiFixture();
        var first = f.Answers.Create("Why is the sky blue?");

        var followUp = await FollowUpOf(first);
        Assert.AreEqual(new AiTurn("Why is the sky blue?", "Hello, world."), followUp.Conversation.Single());
        StringAssert.Contains(followUp.Form.Title, "Why is the sky blue?");
        StringAssert.Contains(followUp.Form.Fields.Single().Info, "question and answer before it");
        Assert.IsFalse(followUp.HidesLauncher);

        var second = (await Ask(followUp, "  And at sunset?  ")).Page!;
        await AskAiFixture.ReadAsync(second);

        var request = f.Client.Requests[^1].Request;
        Assert.AreEqual("And at sunset?", request.Prompt);
        CollectionAssert.AreEqual(followUp.Conversation.ToArray(), request.Turns.ToArray());
        Assert.AreEqual("And at sunset?", second.Title);
        Assert.AreEqual(new DetailMetadata("Conversation", "Follow-up 1"), second.Metadata.Single(m => m.Label == "Conversation"));
    }

    [TestMethod]
    public async Task TheConversation_KeepsGrowing_AndCanBeCopied()
    {
        var f = new AskAiFixture();
        var second = (await Ask(await FollowUpOf(f.Answers.Create("One?")), "Two?")).Page!;
        var third = (await Ask(await FollowUpOf(second), "Three?")).Page!;
        var answer = await AskAiFixture.ReadAsync(third);

        Assert.AreEqual(2, f.Client.Requests[^1].Request.Turns.Count);
        var actions = third.Actions(answer);
        CollectionAssert.AreEqual(
            new[] { "copy-answer", "paste-answer", "follow-up", "copy-conversation", "ask-again", "copy-question", "ai-settings" },
            actions.Select(a => a.Id).ToArray());
        await actions.Single(a => a.Id == "copy-conversation").Execute(CancellationToken.None);
        Assert.AreEqual(
            "You: One?\n\nOpenAI: Hello, world.\n\nYou: Two?\n\nOpenAI: Hello, world.\n\nYou: Three?\n\nOpenAI: Hello, world.",
            f.Clipboard.Text);
    }

    [TestMethod]
    public async Task AskAgain_KeepsTheConversation()
    {
        var f = new AskAiFixture();
        var second = (await Ask(await FollowUpOf(f.Answers.Create("One?")), "Two?")).Page!;
        var answer = await AskAiFixture.ReadAsync(second);

        var again = (await second.Actions(answer).Single(a => a.Id == "ask-again").Execute(CancellationToken.None)).Page!;
        await AskAiFixture.ReadAsync(again);

        Assert.AreEqual(1, f.Client.Requests[^1].Request.Turns.Count);
    }

    [TestMethod]
    public async Task AnEmptyFollowUp_IsRefused()
    {
        var followUp = await FollowUpOf(new AskAiFixture().Answers.Create("One?"));

        Assert.AreEqual(CommandStatus.Failed, (await Ask(followUp, "   ")).Status);
        Assert.AreEqual(CommandStatus.Failed, (await followUp.ExecuteAsync(CancellationToken.None)).Status);
        Assert.AreEqual(AskAiFollowUpCommand.CommandId, followUp.Id);
    }

    [TestMethod]
    public void WithoutAnAnswer_ThereIsNoFollowUp()
    {
        var actions = new AskAiFixture().Answers.Create("One?").Actions("  ");

        Assert.IsFalse(actions.Any(a => a.Id is "follow-up" or "copy-conversation"));
    }

    [TestMethod]
    public void TheHistorySent_IsTheMostRecentPart()
    {
        AiTurn Turn(int i, int size = 10) => new($"q{i}", new string('a', size));

        var many = Enumerable.Range(1, 15).Select(i => Turn(i)).ToArray();
        var recent = AiService.Recent(many);
        Assert.AreEqual(AiService.MaxHistoryTurns, recent.Count);
        Assert.AreEqual("q6", recent[0].Question, "the oldest are dropped first");
        Assert.AreEqual("q15", recent[^1].Question);

        AiTurn[] long_ = [Turn(1, 40_000), Turn(2, 30_000), Turn(3, 20_000)];
        CollectionAssert.AreEqual(new[] { "q2", "q3" }, AiService.Recent(long_).Select(t => t.Question).ToArray(), "within the length budget");

        AiTurn[] few = [Turn(1), Turn(2)];
        Assert.AreSame(few, AiService.Recent(few), "nothing copied when all of it fits");
        Assert.AreEqual(0, AiService.Recent(null).Count);
        Assert.AreEqual(0, AiService.Recent([Turn(1, AiService.MaxHistoryLength + 1)]).Count, "one huge exchange is left out rather than cut");
    }
}

[TestClass]
public sealed class AskAiCopiedTextTests
{
    [TestMethod]
    public async Task TheForm_CanIncludeTheCopiedText()
    {
        var f = new AskAiFixture();
        f.Clipboard.Text = "  Мова — це код.  ";
        var command = new AskAiCommand(f.Answers);

        var result = await command.SubmitAsync(new Dictionary<string, string> { ["prompt"] = "Translate it", ["include-copied"] = "true" }, CancellationToken.None);
        await AskAiFixture.ReadAsync(result.Page!);

        Assert.AreEqual("Translate it", result.Page!.Title, "the title is the question, not the text");
        Assert.AreEqual("<copied_text>\nМова — це код.\n</copied_text>\n\nTranslate it", f.Client.Requests.Single().Request.Prompt);
        Assert.AreEqual(new DetailMetadata("Context", "Copied text · 14 characters"), result.Page.Metadata.Single(m => m.Label == "Context"));
    }

    [TestMethod]
    public async Task WithoutTheBox_TheClipboardStaysOut()
    {
        var f = new AskAiFixture();
        f.Clipboard.Text = "private";
        var result = await new AskAiCommand(f.Answers).SubmitAsync(new Dictionary<string, string> { ["prompt"] = "Hi", ["include-copied"] = "false" }, CancellationToken.None);
        await AskAiFixture.ReadAsync(result.Page!);

        Assert.AreEqual("Hi", f.Client.Requests.Single().Request.Prompt);
        Assert.IsFalse(result.Page!.Metadata.Any(m => m.Label == "Context"));
    }

    [TestMethod]
    public async Task NothingCopied_SaysSo()
    {
        var f = new AskAiFixture();
        f.Clipboard.Text = "   ";

        var result = await new AskAiCommand(f.Answers).SubmitAsync(new Dictionary<string, string> { ["prompt"] = "Translate it", ["include-copied"] = "true" }, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Failed, result.Status);
        StringAssert.Contains(result.Message, "no copied text");
        Assert.IsEmpty(f.Client.Requests);
    }

    [TestMethod]
    public async Task TooMuchCopiedText_IsExplainedOnThePage()
    {
        var f = new AskAiFixture();
        f.Clipboard.Text = new string('x', AiService.MaxPromptLength);

        var page = (await f.Answers.AskAboutCopiedTextAsync("Summarize", provider: null, CancellationToken.None)).Page!;
        var error = await Assert.ThrowsExactlyAsync<AiException>(() => AskAiFixture.ReadAsync(page));

        StringAssert.Contains(error.Message, "too long");
        Assert.IsEmpty(f.Client.Requests, "nothing is sent");
    }

    [TestMethod]
    public async Task FollowUps_RememberTheCopiedText()
    {
        var f = new AskAiFixture();
        f.Clipboard.Text = "The text.";
        var page = (await f.Answers.AskAboutCopiedTextAsync("Summarize", provider: null, CancellationToken.None)).Page!;
        var answer = await AskAiFixture.ReadAsync(page);

        var followUp = (AskAiFollowUpCommand)(await page.Actions(answer).Single(a => a.Id == "follow-up").Execute(CancellationToken.None)).Form!;
        f.Clipboard.Text = "something else copied since";
        await AskAiFixture.ReadAsync((await followUp.SubmitAsync(new Dictionary<string, string> { ["prompt"] = "Shorter?" }, CancellationToken.None)).Page!);

        StringAssert.Contains(f.Client.Requests[^1].Request.Turns.Single().Question, "The text.");
        Assert.AreEqual("Shorter?", f.Client.Requests[^1].Request.Prompt);
        await page.Actions(answer).Single(a => a.Id == "copy-question").Execute(CancellationToken.None);
        Assert.AreEqual("Summarize", f.Clipboard.Text, "Copy Question copies the question only");
    }

    [TestMethod]
    public async Task TheSearchRow_OffersTheCopiedTextToo()
    {
        var f = new AskAiFixture();
        await f.Settings.UpdateAsync(s => s with { Ai = s.Ai with { OfferForSearches = true } });
        f.Clipboard.Text = "Some notes.";
        var row = new AskAiProvider(f.Settings, f.Answers).GetResults("summarize this").Single().Item;

        var result = await row.Actions.Single(a => a.Id == "ask-ai-copied").Execute(CancellationToken.None);
        await AskAiFixture.ReadAsync(result.Page!);

        Assert.AreEqual("Ask AI", row.Actions[0].Title, "plain asking stays first");
        Assert.AreEqual("<copied_text>\nSome notes.\n</copied_text>\n\nsummarize this", f.Client.Requests.Single().Request.Prompt);
    }

    [TestMethod]
    public void CopiedText_IsSetApartFromTheQuestion()
    {
        Assert.AreEqual("<copied_text>\nabc\n</copied_text>\n\nWhat is it?", AiService.WithCopiedText("  What is it? ", "\nabc\n"));
        Assert.ThrowsExactly<AiException>(() => AiService.WithCopiedText("q", new string('x', AiService.MaxPromptLength)));
    }
}
