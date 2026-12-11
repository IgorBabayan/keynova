using Keynova.Application.Ai;
using Keynova.Application.Settings;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Ai;

internal sealed class KeyFixture
{
    public KeyFixture(AiSettings? ai = null)
    {
        Settings = new InMemorySettingsService(new KeynovaSettings { Ai = ai ?? new AiSettings { Enabled = true } });
        Resolver = new ApiKeyResolver(Settings, Store, Runner, KeePass, name => Environment.GetValueOrDefault(name));
    }

    public InMemorySettingsService Settings { get; }

    public FakeSecretStore Store { get; } = new();

    public FakeKeyCommandRunner Runner { get; } = new();

    public FakeKeePassXC KeePass { get; } = new();

    public Dictionary<string, string> Environment { get; } = [];

    public ApiKeyResolver Resolver { get; }

    public Task UseAsync(ApiKeySource source, string? command = null, bool approved = true, AiProvider provider = AiProvider.OpenAI) =>
        Settings.UpdateAsync(s => s with
        {
            Ai = s.Ai.With(provider, p => p with { KeySource = source, KeyCommand = command, ApprovedKeyCommand = approved ? command : null }) with { Provider = provider },
        });

    public async Task<string> FailureOf(AiProvider provider = AiProvider.OpenAI) =>
        (await Assert.ThrowsExactlyAsync<AiException>(() => Resolver.GetKeyAsync(provider, CancellationToken.None))).Message;
}

[TestClass]
public sealed class ApiKeyResolverTests
{
    [TestMethod]
    public async Task CredentialStore_KeyIsReadOnce_ThenKeptInMemory()
    {
        var f = new KeyFixture();
        f.Store.Secrets[AiSettings.CredentialName(AiProvider.OpenAI)] = "  sk-stored \n";

        Assert.AreEqual("sk-stored", await f.Resolver.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None));
        Assert.AreEqual("sk-stored", await f.Resolver.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None));
        Assert.AreEqual(1, f.Store.Reads, "an unlock prompt shouldn't come back for every question");

        f.Resolver.Forget(AiProvider.OpenAI);
        f.Store.Secrets[AiSettings.CredentialName(AiProvider.OpenAI)] = "sk-new";
        Assert.AreEqual("sk-new", await f.Resolver.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None));
    }

    [TestMethod]
    public async Task CredentialStore_SaysWhatsMissing()
    {
        var f = new KeyFixture();
        StringAssert.Contains(await f.FailureOf(), "No OpenAI key is saved yet");

        f.Store.Failure = new SecretStoreException("the keyring is locked.");
        StringAssert.Contains(await f.FailureOf(), "the keyring is locked.");

        var unsupported = new ApiKeyResolver(f.Settings, new FakeSecretStore(supported: false), f.Runner, f.KeePass);
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<AiException>(() => unsupported.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None))).Message, "isn't available here");
    }

    [TestMethod]
    public async Task EnvironmentVariable_IsReadEachTime()
    {
        var f = new KeyFixture();
        await f.UseAsync(ApiKeySource.EnvironmentVariable, provider: AiProvider.Anthropic);
        StringAssert.Contains(await f.FailureOf(AiProvider.Anthropic), "ANTHROPIC_API_KEY isn't set");

        f.Environment["ANTHROPIC_API_KEY"] = "sk-ant-1";
        Assert.AreEqual("sk-ant-1", await f.Resolver.GetKeyAsync(AiProvider.Anthropic, CancellationToken.None));
        f.Environment["ANTHROPIC_API_KEY"] = "sk-ant-2";
        Assert.AreEqual("sk-ant-2", await f.Resolver.GetKeyAsync(AiProvider.Anthropic, CancellationToken.None));
    }

    [TestMethod]
    public async Task Command_RunsWithoutAShell_AndTheFirstLineIsTheKey()
    {
        var f = new KeyFixture();
        await f.UseAsync(ApiKeySource.Command, "pass-cli item view --item-title \"OpenAI key\"");
        f.Runner.Output = new CommandOutput(0, "\n  sk-from-pass  \nsecond line\n", "warning: syncing");

        Assert.AreEqual("sk-from-pass", await f.Resolver.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None));
        Assert.AreEqual("pass-cli", f.Runner.Runs.Single().Program);
        CollectionAssert.AreEqual(new[] { "item", "view", "--item-title", "OpenAI key" }, f.Runner.Runs.Single().Arguments.ToArray());

        await f.Resolver.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None);
        Assert.HasCount(1, f.Runner.Runs, "run once, then remembered");
    }

    [TestMethod]
    public async Task Command_NeverRunsBeforeItIsApproved()
    {
        var f = new KeyFixture();
        await f.UseAsync(ApiKeySource.Command, "/tmp/imported-script", approved: false);

        StringAssert.Contains(await f.FailureOf(), "only after you approve it");
        Assert.IsEmpty(f.Runner.Runs);

        await f.UseAsync(ApiKeySource.Command, null);
        StringAssert.Contains(await f.FailureOf(), "Enter the command");
    }

    [TestMethod]
    public async Task Command_FailuresSayWhy()
    {
        var f = new KeyFixture();
        await f.UseAsync(ApiKeySource.Command, "pass-cli item view x");

        f.Runner.Output = new CommandOutput(1, string.Empty, "\nError: not logged in\nmore");
        Assert.AreEqual("The key command failed (exit code 1): Error: not logged in", await f.FailureOf());

        f.Runner.Output = new CommandOutput(0, " \n", string.Empty);
        Assert.AreEqual("The key command printed nothing.", await f.FailureOf());

        f.Runner.Failure = new TimeoutException("pass-cli didn't finish within 20 seconds.");
        StringAssert.Contains(await f.FailureOf(), "was stopped: pass-cli didn't finish");

        f.Runner.Failure = new InvalidOperationException("pass-cli couldn't be started: not found");
        Assert.AreEqual("pass-cli couldn't be started: not found", await f.FailureOf());
    }

    [TestMethod]
    public async Task ChangingTheCommand_ReadsTheKeyAgain()
    {
        var f = new KeyFixture();
        await f.UseAsync(ApiKeySource.Command, "first");
        await f.Resolver.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None);

        await f.UseAsync(ApiKeySource.Command, "second");
        await f.Resolver.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "first", "second" }, f.Runner.Runs.Select(r => r.Program).ToArray());
    }

    [TestMethod]
    public async Task KeePassXC_GivesThePasswordOfTheEntryForTheUrl()
    {
        var f = new KeyFixture();
        await f.UseAsync(ApiKeySource.KeePassXC);
        StringAssert.Contains(await f.FailureOf(), "Connect Keynova to KeePassXC");

        await f.Settings.UpdateAsync(s => s with { Ai = s.Ai with { KeePassXC = f.KeePass.Association } });
        StringAssert.Contains(await f.FailureOf(), "KeePassXC has no entry for https://api.openai.com");

        f.KeePass.Passwords["https://api.openai.com"] = "sk-from-keepass";
        Assert.AreEqual("sk-from-keepass", await f.Resolver.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None));

        f.Resolver.Forget(AiProvider.OpenAI);
        f.KeePass.Failure = new KeePassXCException("The KeePassXC database is locked. Unlock it and try again.");
        Assert.AreEqual("The KeePassXC database is locked. Unlock it and try again.", await f.FailureOf());
    }
}

[TestClass]
public sealed class AiServiceTests
{
    private static async Task<List<string>> AskAsync(AiService ai, string prompt)
    {
        var pieces = new List<string>();
        await foreach (var piece in ai.AskAsync(prompt, CancellationToken.None))
        {
            pieces.Add(piece);
        }

        return pieces;
    }

    [TestMethod]
    public async Task AQuestion_GoesToTheChosenProvider_WithItsModelAndKey()
    {
        var f = new KeyFixture(new AiSettings { Enabled = true, Provider = AiProvider.Anthropic, Anthropic = new AiProviderSettings { Model = "claude-sonnet-5-5" } });
        f.Store.Secrets[AiSettings.CredentialName(AiProvider.Anthropic)] = "sk-ant";
        var client = new FakeAiClient();

        var pieces = await AskAsync(new AiService(f.Settings, f.Resolver, client), "  What is Keynova?  ");

        Assert.AreEqual("Hello, world.", string.Concat(pieces));
        var (request, key) = client.Requests.Single();
        Assert.AreEqual((AiProvider.Anthropic, "claude-sonnet-5-5", "What is Keynova?", "sk-ant"), (request.Provider, request.Model, request.Prompt, key));
        Assert.AreEqual(AiService.Instructions, request.Instructions);
    }

    [TestMethod]
    public async Task NothingIsSent_WhileAskAiIsOff()
    {
        var f = new KeyFixture(new AiSettings { Enabled = false });
        var client = new FakeAiClient();

        var error = await Assert.ThrowsExactlyAsync<AiException>(() => AskAsync(new AiService(f.Settings, f.Resolver, client), "hi"));

        StringAssert.Contains(error.Message, "Ask AI is off");
        Assert.IsEmpty(client.Requests);
        Assert.AreEqual(0, f.Store.Reads, "the key isn't even read");
    }

    [TestMethod]
    public async Task EmptyOrHugeQuestions_AreRefused()
    {
        var f = new KeyFixture();
        var ai = new AiService(f.Settings, f.Resolver, new FakeAiClient());

        await Assert.ThrowsExactlyAsync<AiException>(() => AskAsync(ai, "   "));
        await Assert.ThrowsExactlyAsync<AiException>(() => AskAsync(ai, new string('x', AiService.MaxPromptLength + 1)));
    }

    [TestMethod]
    public async Task ARejectedKey_IsForgotten_SoTheNextQuestionReadsItAgain()
    {
        var f = new KeyFixture();
        f.Store.Secrets[AiSettings.CredentialName(AiProvider.OpenAI)] = "sk-old";
        var client = new FakeAiClient { Pieces = [], FailAfterPieces = new AiException(AiErrorKind.Unauthorized, "OpenAI rejected the API key.") };
        var ai = new AiService(f.Settings, f.Resolver, client);

        await Assert.ThrowsExactlyAsync<AiException>(() => AskAsync(ai, "hi"));
        f.Store.Secrets[AiSettings.CredentialName(AiProvider.OpenAI)] = "sk-new";
        client.FailAfterPieces = null;
        await AskAsync(ai, "hi");

        Assert.AreEqual("sk-new", client.Requests.Last().Key);
    }

    [TestMethod]
    public async Task OtherFailures_KeepTheKey()
    {
        var f = new KeyFixture();
        f.Store.Secrets[AiSettings.CredentialName(AiProvider.OpenAI)] = "sk";
        var client = new FakeAiClient { FailAfterPieces = new AiException(AiErrorKind.RateLimited, "slow down") };
        var ai = new AiService(f.Settings, f.Resolver, client);

        await Assert.ThrowsExactlyAsync<AiException>(() => AskAsync(ai, "hi"));
        await Assert.ThrowsExactlyAsync<AiException>(() => AskAsync(ai, "hi"));

        Assert.AreEqual(1, f.Store.Reads);
    }
}
