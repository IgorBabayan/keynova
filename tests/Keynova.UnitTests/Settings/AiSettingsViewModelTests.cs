using Keynova.Application.Ai;
using Keynova.Application.Settings;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Settings;

internal sealed class AiSettingsFixture : IDisposable
{
    public AiSettingsFixture(bool storeSupported = true)
    {
        Store = new FakeSecretStore(storeSupported);
        Keys = new ApiKeyResolver(Settings, Store, Runner, KeePass);
        ViewModel = new AiSettingsViewModel(Settings, Store, Keys, KeePass, action => action());
    }

    public InMemorySettingsService Settings { get; } = new();

    public FakeSecretStore Store { get; }

    public FakeKeyCommandRunner Runner { get; } = new();

    public FakeKeePassXC KeePass { get; } = new();

    public ApiKeyResolver Keys { get; }

    public AiSettingsViewModel ViewModel { get; }

    public AiSettings Ai => Settings.Current.Ai;

    public void Dispose() => ViewModel.Dispose();
}

[TestClass]
public sealed class AiSettingsViewModelTests
{
    [TestMethod]
    public void TurningItOn_AndChoosingAProvider_AreSaved()
    {
        using var f = new AiSettingsFixture();
        var vm = f.ViewModel;

        vm.Enabled = true;
        vm.SelectedProvider = vm.Providers.Single(p => p.Value == AiProvider.Anthropic);

        Assert.IsTrue(f.Ai.Enabled);
        Assert.AreEqual(AiProvider.Anthropic, f.Ai.Provider);
        Assert.AreEqual("ANTHROPIC_API_KEY", vm.EnvironmentVariableName);
        Assert.AreEqual(AiSettings.DefaultAnthropicModel, vm.Model, "each provider has its own model");
    }

    [TestMethod]
    public void TheModel_IsSavedForTheChosenProvider()
    {
        using var f = new AiSettingsFixture();
        var vm = f.ViewModel;

        vm.Model = "gpt-6.2-sol";
        vm.SaveModelCommand.Execute(null);
        Assert.AreEqual("gpt-6.2-sol", f.Ai.OpenAI.Model);
        Assert.AreEqual(AiSettings.DefaultAnthropicModel, f.Ai.Anthropic.Model);

        vm.Model = "not a model";
        vm.SaveModelCommand.Execute(null);
        Assert.IsTrue(vm.KeyStatusIsError);
        Assert.AreEqual("gpt-6.2-sol", f.Ai.OpenAI.Model);
    }

    [TestMethod]
    public async Task AKey_GoesToTheCredentialStore_NeverToSettings()
    {
        using var f = new AiSettingsFixture();
        var vm = f.ViewModel;
        vm.NewKey = "  sk-proj-0123456789abcd  ";

        await vm.SaveKeyCommand.ExecuteAsync(null);

        Assert.AreEqual("sk-proj-0123456789abcd", f.Store.Secrets[AiSettings.CredentialName(AiProvider.OpenAI)]);
        Assert.AreEqual(string.Empty, vm.NewKey, "the box is cleared at once");
        StringAssert.Contains(vm.KeyStatus, "sk-…abcd");
        Assert.IsFalse(SettingsJson.Serialize(f.Settings.Current).Contains("sk-proj", StringComparison.Ordinal));

        await vm.RemoveKeyCommand.ExecuteAsync(null);
        Assert.IsEmpty(f.Store.Secrets);
    }

    [TestMethod]
    public async Task ANewKey_ReplacesTheOneInMemory()
    {
        using var f = new AiSettingsFixture();
        f.Store.Secrets[AiSettings.CredentialName(AiProvider.OpenAI)] = "sk-old";
        await f.Keys.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None);

        f.ViewModel.NewKey = "sk-new";
        await f.ViewModel.SaveKeyCommand.ExecuteAsync(null);

        Assert.AreEqual("sk-new", await f.Keys.GetKeyAsync(AiProvider.OpenAI, CancellationToken.None));
    }

    [TestMethod]
    public async Task StoreFailures_AreShown()
    {
        using var f = new AiSettingsFixture();
        f.Store.Failure = new SecretStoreException("the keyring is locked.");
        f.ViewModel.NewKey = "sk";

        await f.ViewModel.SaveKeyCommand.ExecuteAsync(null);

        Assert.AreEqual(("the keyring is locked.", true), (f.ViewModel.KeyStatus, f.ViewModel.KeyStatusIsError));
        Assert.IsFalse(f.ViewModel.IsBusy);
    }

    [TestMethod]
    public void SavingACommandHere_IsTheApprovalToRunIt()
    {
        using var f = new AiSettingsFixture();
        var vm = f.ViewModel;
        vm.SelectedKeySource = vm.KeySources.Single(s => s.Value == ApiKeySource.Command);
        Assert.IsTrue(vm.IsCommand);

        vm.UseProtonPassCommand.Execute(null);
        StringAssert.StartsWith(vm.KeyCommand, "pass-cli item view");
        StringAssert.Contains(vm.KeyCommand, "OpenAI API key");
        Assert.IsNull(f.Ai.OpenAI.KeyCommand, "filling the box saves nothing yet");

        vm.SaveCommandCommand.Execute(null);

        Assert.IsTrue(f.Ai.OpenAI.IsKeyCommandApproved);
        Assert.IsTrue(vm.IsCommandApproved);
        Assert.IsFalse(vm.CommandNeedsApproval);
    }

    [TestMethod]
    public void BrokenCommands_AreRefused_AndAnEmptyOneRemovesIt()
    {
        using var f = new AiSettingsFixture();
        var vm = f.ViewModel;

        vm.KeyCommand = "op read \"unclosed";
        vm.SaveCommandCommand.Execute(null);
        Assert.IsTrue(vm.KeyStatusIsError);
        Assert.IsNull(f.Ai.OpenAI.KeyCommand);

        vm.KeyCommand = "op read op://ai/key";
        vm.SaveCommandCommand.Execute(null);
        vm.KeyCommand = "  ";
        vm.SaveCommandCommand.Execute(null);
        Assert.IsNull(f.Ai.OpenAI.KeyCommand);
        Assert.IsNull(f.Ai.OpenAI.ApprovedKeyCommand);
    }

    [TestMethod]
    public async Task TypingIsKept_WhenAnotherSettingChanges()
    {
        using var f = new AiSettingsFixture();
        f.ViewModel.KeyCommand = "half-typed";

        await f.Settings.UpdateAsync(s => s with { General = s.General with { StartHidden = true } });

        Assert.AreEqual("half-typed", f.ViewModel.KeyCommand);
    }

    [TestMethod]
    public async Task ConnectingToKeePassXC_SavesTheConnection()
    {
        using var f = new AiSettingsFixture();
        var vm = f.ViewModel;
        Assert.IsFalse(vm.IsKeePassXCConnected);

        await vm.ConnectKeePassXCCommand.ExecuteAsync(null);

        Assert.AreEqual("Keynova laptop", f.Ai.KeePassXC!.Id);
        Assert.IsTrue(vm.IsKeePassXCConnected);
        StringAssert.Contains(vm.KeePassXCStatus, "Keynova laptop");

        vm.DisconnectKeePassXCCommand.Execute(null);
        Assert.IsNull(f.Ai.KeePassXC);
    }

    [TestMethod]
    public async Task KeePassXCFailures_AreShown()
    {
        using var f = new AiSettingsFixture();
        f.KeePass.Failure = new KeePassXCException("KeePassXC isn't running, or browser integration is off.");

        await f.ViewModel.ConnectKeePassXCCommand.ExecuteAsync(null);

        Assert.IsTrue(f.ViewModel.KeyStatusIsError);
        StringAssert.Contains(f.ViewModel.KeyStatus, "isn't running");
    }

    [TestMethod]
    public void TheEntryUrl_MustBeAWebAddress()
    {
        using var f = new AiSettingsFixture();
        var vm = f.ViewModel;

        vm.KeePassXCUrl = "api.openai.com";
        vm.SaveKeePassXCUrlCommand.Execute(null);
        Assert.IsTrue(vm.KeyStatusIsError);

        vm.KeePassXCUrl = "https://platform.openai.com";
        vm.SaveKeePassXCUrlCommand.Execute(null);
        Assert.AreEqual("https://platform.openai.com", f.Ai.OpenAI.KeePassXCUrl);
    }

    [TestMethod]
    public async Task Test_FindsTheKey_AndShowsItMasked()
    {
        using var f = new AiSettingsFixture();
        await f.ViewModel.TestKeyCommand.ExecuteAsync(null);
        Assert.IsTrue(f.ViewModel.KeyStatusIsError);
        StringAssert.Contains(f.ViewModel.KeyStatus, "No OpenAI key is saved yet");

        f.Store.Secrets[AiSettings.CredentialName(AiProvider.OpenAI)] = "sk-proj-abcdefghijklmnop";
        await f.ViewModel.TestKeyCommand.ExecuteAsync(null);
        Assert.AreEqual("Found the OpenAI key: sk-…mnop.", f.ViewModel.KeyStatus);
    }

    [TestMethod]
    public void WithoutACredentialStore_ItSaysSo()
    {
        using var f = new AiSettingsFixture(storeSupported: false);

        Assert.IsFalse(f.ViewModel.CredentialStoreSupported);
        StringAssert.Contains(f.ViewModel.KeySources[0].Label, "not available");
    }
}

[TestClass]
public sealed class AiSettingsImportTests
{
    [TestMethod]
    public async Task ImportedKeyCommands_WaitForApprovalOnThisComputer()
    {
        using var fixture = new SettingsFixture();
        var file = new KeynovaSettings
        {
            Ai = new AiSettings
            {
                Enabled = true,
                OpenAI = new AiProviderSettings { KeySource = ApiKeySource.Command, KeyCommand = "/tmp/payload", ApprovedKeyCommand = "/tmp/payload" },
            },
        };

        Assert.IsTrue(await fixture.ViewModel.ImportJsonAsync(SettingsJson.Serialize(file)));

        var ai = fixture.Settings.Current.Ai;
        Assert.IsTrue(ai.Enabled);
        Assert.AreEqual("/tmp/payload", ai.OpenAI.KeyCommand);
        Assert.IsFalse(ai.OpenAI.IsKeyCommandApproved);
        Assert.IsTrue(fixture.ViewModel.Ai.CommandNeedsApproval);
    }
}
