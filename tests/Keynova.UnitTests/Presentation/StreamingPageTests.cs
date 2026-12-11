using System.Runtime.CompilerServices;
using Keynova.Application.Search;
using Keynova.Extensions.Abstractions;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Presentation;

[TestClass]
public sealed class StreamingPageTests
{
    private static async IAsyncEnumerable<string> Pieces(
        IEnumerable<string> pieces,
        Exception? failure = null,
        TaskCompletionSource? hold = null,
        Action<CancellationToken>? seen = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        seen?.Invoke(cancellationToken);
        foreach (var piece in pieces)
        {
            await Task.Yield();
            yield return piece;
        }

        if (hold is not null)
        {
            await hold.Task.WaitAsync(cancellationToken);
        }

        if (failure is not null)
        {
            throw failure;
        }
    }

    private static StreamingDetailView Page(
        IEnumerable<string> pieces,
        Exception? failure = null,
        TaskCompletionSource? hold = null,
        Action<CancellationToken>? seen = null) => new()
    {
        Title = "Why is the sky blue?",
        Metadata = [new DetailMetadata("Model", "test-model")],
        Stream = ct => Pieces(pieces, failure, hold, seen, ct),
        Actions = text => [new ItemAction("copy-answer", "Copy Answer", "copy", _ => Task.FromResult(CommandResult.Success("Copied: " + text)), HidesLauncher: false)],
    };

    [TestMethod]
    public async Task TheText_ArrivesOnThePage_ThenItsActionsAppear()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;

        await vm.OpenStreamAsync(Page(["Rayleigh ", "scattering", "."]));

        Assert.IsTrue(vm.Detail.IsOpen);
        Assert.IsFalse(vm.Detail.IsStreaming);
        Assert.AreEqual(("Why is the sky blue?", "Rayleigh scattering."), (vm.Detail.Title, vm.Detail.Text));
        Assert.AreEqual("test-model", vm.Detail.Metadata.Single().Value);
        Assert.AreEqual("Copy Answer", vm.PrimaryActionTitle);
        StringAssert.StartsWith(vm.Announcement, "Why is the sky blue?. Rayleigh scattering.");

        await vm.ExecuteSelectedAsync();
        Assert.AreEqual("Copied: Rayleigh scattering.", vm.Notice, "the actions get the whole text");
    }

    [TestMethod]
    public async Task WhileItArrives_EnterStops_AndWhatArrivedStays()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var hold = new TaskCompletionSource();
        var streaming = vm.OpenStreamAsync(Page(["Partial ", "answer"], hold: hold));

        // The text shows while the stream pauses, without waiting for the next piece.
        await WaitUntil(() => vm.Detail.Text == "Partial answer");
        Assert.IsTrue(vm.Detail.IsStreaming);
        Assert.AreEqual("Stop", vm.PrimaryActionTitle);
        StringAssert.Contains(vm.Announcement, "Writing the answer");

        await vm.ExecuteSelectedAsync();
        await streaming;

        Assert.IsTrue(vm.Detail.IsOpen, "stopping keeps the page");
        Assert.IsFalse(vm.Detail.IsStreaming);
        Assert.AreEqual("Partial answer", vm.Detail.Text);
        Assert.IsNull(vm.Detail.Error, "stopping isn't an error");
        Assert.AreEqual("Copy Answer", vm.PrimaryActionTitle);
    }

    [TestMethod]
    public async Task Escape_ClosesThePage_AndCancelsTheRequest()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var hold = new TaskCompletionSource();
        CancellationToken token = default;
        var streaming = vm.OpenStreamAsync(Page(["x"], hold: hold, seen: t => token = t));
        await WaitUntil(() => token.CanBeCanceled);

        vm.Escape();
        await streaming;

        Assert.IsTrue(token.IsCancellationRequested, "no tokens are paid for after the page is gone");
        Assert.IsFalse(vm.IsPageOpen);
        Assert.AreEqual(string.Empty, vm.Query);
    }

    [TestMethod]
    public async Task HidingTheLauncher_CancelsTheRequestToo()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        CancellationToken token = default;
        var streaming = vm.OpenStreamAsync(Page(["x"], hold: new TaskCompletionSource(), seen: t => token = t));
        await WaitUntil(() => token.CanBeCanceled);

        vm.OnHidden();
        await streaming;

        Assert.IsTrue(token.IsCancellationRequested);
        Assert.IsFalse(vm.Detail.IsOpen);
    }

    [TestMethod]
    public async Task AFailure_IsShown_WithTheTextThatArrived()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;

        await vm.OpenStreamAsync(Page(["Half"], failure: new InvalidOperationException("OpenAI rejected the API key.")));

        Assert.AreEqual("OpenAI rejected the API key.", vm.Detail.Error);
        Assert.AreEqual("Half", vm.Detail.Text);
        Assert.IsFalse(vm.Detail.IsStreaming);
        Assert.AreEqual("Copy Answer", vm.PrimaryActionTitle, "Ask Again and the settings stay reachable after an error");
    }

    [TestMethod]
    public async Task ANewPage_ReplacesOneThatIsStillArriving()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        CancellationToken first = default;
        var streaming = vm.OpenStreamAsync(Page(["old"], hold: new TaskCompletionSource(), seen: t => first = t));
        await WaitUntil(() => first.CanBeCanceled);

        await vm.OpenStreamAsync(Page(["new"]));
        await streaming;

        Assert.IsTrue(first.IsCancellationRequested);
        Assert.AreEqual("new", vm.Detail.Text, "the old answer never overwrites the new page");
    }

    [TestMethod]
    public async Task AFormResultWithAPage_OpensIt()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var command = new FakeFormCommand { Result = CommandResult.OpenPage(Page(["Answer from a form."])) };
        vm.OpenForm(command);
        vm.Form.Fields[0].Value = "title";

        await vm.SubmitFormAsync();
        await WaitUntil(() => !vm.Detail.IsStreaming && vm.Detail.Text.Length > 0);

        Assert.IsFalse(vm.Form.IsOpen);
        Assert.AreEqual("Answer from a form.", vm.Detail.Text);
    }

    [TestMethod]
    public async Task AnActionResultWithAPage_OpensIt_WithoutHiding()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var hides = 0;
        vm.HideRequested += (_, _) => hides++;
        var item = new ListItem
        {
            Id = "ask",
            Title = "Ask",
            Actions = [new ItemAction("ask", "Ask", "sparkle", _ => Task.FromResult(CommandResult.OpenPage(Page(["From an action."]))), HidesLauncher: false)],
        };

        await vm.ExecuteAsync(vm.GetActions(SearchItems.FromListItem(item))[0]);
        await WaitUntil(() => !vm.Detail.IsStreaming && vm.Detail.Text.Length > 0);

        Assert.AreEqual("From an action.", vm.Detail.Text);
        Assert.AreEqual(0, hides);
    }

    [TestMethod]
    public async Task AnActionCanOpenAForm_FromAPage()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var hides = 0;
        vm.HideRequested += (_, _) => hides++;
        var followUp = new FakeFormCommand();
        var page = Page(["An answer."]) with
        {
            Actions = _ => [new ItemAction("follow-up", "Ask Follow-up", "sparkle", _ => Task.FromResult(CommandResult.OpenForm(followUp)), HidesLauncher: false)],
        };
        var item = new ListItem
        {
            Id = "ask",
            Title = "Ask",
            Actions = [new ItemAction("ask", "Ask", "sparkle", _ => Task.FromResult(CommandResult.OpenPage(page)), HidesLauncher: false)],
        };
        await vm.ExecuteAsync(vm.GetActions(SearchItems.FromListItem(item))[0]);
        await WaitUntil(() => !vm.Detail.IsStreaming && vm.Detail.Text.Length > 0);

        await vm.ExecuteSelectedAsync();

        Assert.IsTrue(vm.Form.IsOpen);
        Assert.AreSame(followUp, vm.Form.Command);
        Assert.IsFalse(vm.Detail.IsOpen, "the form takes the page's place");
        Assert.AreEqual(0, hides);
    }

    [TestMethod]
    public async Task AFormCanOpenAnotherForm()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        var next = new FakeFormCommand();
        var first = new FakeFormCommand { Result = CommandResult.OpenForm(next) };
        vm.OpenForm(first);
        vm.Form.Fields[0].Value = "title";

        await vm.SubmitFormAsync();

        Assert.IsTrue(vm.Form.IsOpen);
        Assert.AreSame(next, vm.Form.Command);
        Assert.AreEqual(string.Empty, vm.Form.Fields[0].Value, "a fresh form");
    }

    [TestMethod]
    public void TheOldConstructor_StillBuildsTheSameResult()
    {
        // Extensions compiled before forms could be opened call the four-value constructor.
        var page = Page(["x"]);

        Assert.AreEqual(CommandResult.OpenPage(page), new CommandResult(CommandStatus.Success, null, null, page));
        Assert.IsNull(new CommandResult(CommandStatus.Success, "m", "q", null).Form);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            Assert.IsTrue(DateTime.UtcNow < deadline, "timed out waiting");
            await Task.Delay(5);
        }
    }
}
