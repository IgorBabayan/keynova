using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Presentation.ViewModels.Settings;

namespace Keynova.UITests;

[TestClass]
public sealed class AskAiUiTests
{
    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    private static async IAsyncEnumerable<string> Answer(TaskCompletionSource hold, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return "Rayleigh scattering: ";
        await hold.Task.WaitAsync(cancellationToken);
        yield return "short waves scatter more.";
    }

    [TestMethod]
    public void AnAnswer_IsWrittenOnThePage_ThenEnterCopiesIt() => HeadlessSetup.Run(async () =>
    {
        using var ui = new LauncherUi();
        var hold = new TaskCompletionSource();
        var page = new StreamingDetailView
        {
            Title = "Why is the sky blue?",
            Metadata = [new DetailMetadata("Model", "gpt-6-luna")],
            Stream = ct => Answer(hold, ct),
            Actions = text => [new ItemAction("copy-answer", "Copy Answer", "copy", _ => Task.FromResult(CommandResult.Success("Copied " + text.Length)), HidesLauncher: false)],
        };

        var streaming = ui.ViewModel.OpenStreamAsync(page);
        var writing = ui.Window.FindControl<TextBlock>("DetailWriting")!;
        var text = ui.Window.FindControl<SelectableTextBlock>("DetailText")!;
        for (var i = 0; i < 200 && text.Text != "Rayleigh scattering: "; i++)
        {
            await Task.Delay(10);
            LauncherUi.Pump();
        }

        Assert.IsTrue(ui.Window.FindControl<Border>("DetailPanel")!.IsVisible);
        Assert.IsTrue(writing.IsVisible, "shows that more is coming");
        Assert.AreEqual("Rayleigh scattering: ", text.Text, "the first piece shows before the rest arrives");
        Assert.AreSame(ui.Window.FindControl<Border>("DetailPanel"), ui.Focused);

        hold.SetResult();
        await streaming;
        LauncherUi.Pump();

        Assert.IsFalse(writing.IsVisible);
        Assert.AreEqual("Rayleigh scattering: short waves scatter more.", text.Text);
        ui.Press(PhysicalKey.Enter);
        Assert.AreEqual("Copied 46", ui.ViewModel.Notice);
        ui.Press(PhysicalKey.Escape);
        Assert.IsFalse(ui.ViewModel.IsPageOpen);
    });

    [TestMethod]
    public void TheAskAiSection_ShowsItsOptions_OnceTurnedOn() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Extensions);
        var options = ui.Window.FindControl<StackPanel>("AiOptions")!;
        Assert.IsFalse(options.IsVisible, "off by default");

        ui.Window.FindControl<ToggleSwitch>("AiEnabledToggle")!.IsChecked = true;
        LauncherUi.Pump();

        Assert.IsTrue(ui.Settings.Current.Ai.Enabled);
        Assert.IsTrue(options.IsVisible);
        Assert.IsTrue(ui.Window.FindControl<Border>("AiCredentialStorePanel")!.IsVisible, "the credential store is the default source");
        Assert.AreEqual('•', ui.Window.FindControl<TextBox>("AiKeyBox")!.PasswordChar, "a pasted key isn't shown");
    });

    [TestMethod]
    public void ChoosingRunACommand_ShowsTheCommandBox() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Enabled = true } }).GetAwaiter().GetResult();
        ui.Show(SettingsSection.Extensions);

        ui.Window.FindControl<ComboBox>("AiKeySourceBox")!.SelectedItem = ui.ViewModel.Ai.KeySources.Single(s => s.Value == ApiKeySource.Command);
        LauncherUi.Pump();

        Assert.AreEqual(ApiKeySource.Command, ui.Settings.Current.Ai.OpenAI.KeySource);
        Assert.IsTrue(ui.Window.FindControl<Border>("AiCommandPanel")!.IsVisible);
        Assert.IsFalse(ui.Window.FindControl<Border>("AiCredentialStorePanel")!.IsVisible);

        ui.Window.FindControl<TextBox>("AiCommandBox")!.Text = "op read op://Private/OpenAI/credential";
        ui.Window.FindControl<Button>("AiSaveCommandButton")!.Command!.Execute(null);
        LauncherUi.Pump();

        Assert.IsTrue(ui.Settings.Current.Ai.OpenAI.IsKeyCommandApproved);
    });
}
