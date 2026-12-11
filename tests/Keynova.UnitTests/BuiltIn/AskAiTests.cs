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

        Assert.AreEqual(FormFieldKind.MultilineText, command.Form.Fields.Single().Kind, "room for a longer question");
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
            new[] { "copy-answer", "paste-answer", "ask-again", "copy-question", "ai-settings" },
            actions.Select(a => a.Id).ToArray());
        await actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("The answer.", f.Clipboard.Text);

        await actions[1].Execute(CancellationToken.None);
        Assert.AreEqual(1, f.Paste.Pastes);
        Assert.IsTrue(actions[1].AlwaysHidesLauncher, "the previous app must be in front to paste into it");

        var again = await actions[2].Execute(CancellationToken.None);
        Assert.AreEqual("question", again.Page!.Title);
        Assert.IsFalse(actions[2].HidesLauncher);

        await actions[4].Execute(CancellationToken.None);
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

        var outcome = await result.Item.Actions.Single().Execute(CancellationToken.None);
        Assert.AreEqual("how to rebase", outcome.Page!.Title);
        Assert.IsFalse(result.Item.Actions.Single().HidesLauncher, "the answer is shown in the launcher");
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
