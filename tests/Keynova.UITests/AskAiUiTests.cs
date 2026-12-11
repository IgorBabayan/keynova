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

[TestClass]
public sealed class SearchShortcutUiTests
{
    [TestMethod]
    public void SearchShortcuts_AreListed_AndCanBeAddedFromSettings() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Extensions);

        var list = ui.Window.FindControl<ItemsControl>("SearchShortcutList")!;
        Assert.AreEqual(SearchShortcuts.Defaults.Count, list.ItemCount);
        var editor = ui.Window.FindControl<Border>("SearchShortcutEditor")!;
        Assert.IsFalse(editor.IsVisible);
        Assert.IsFalse(ui.Window.FindControl<Button>("RestoreSearchShortcutsButton")!.IsVisible, "nothing to restore yet");

        ui.Window.FindControl<Button>("AddSearchShortcutButton")!.Command!.Execute(null);
        LauncherUi.Pump();
        Assert.IsTrue(editor.IsVisible);
        Assert.IsTrue(ui.Window.FindControl<TextBox>("ShortcutUrlBox")!.IsVisible);

        ui.Window.FindControl<TextBox>("ShortcutNameBox")!.Text = "YouTube";
        ui.Window.FindControl<TextBox>("ShortcutKeywordBox")!.Text = "yt";
        ui.Window.FindControl<TextBox>("ShortcutUrlBox")!.Text = "https://www.youtube.com/results?search_query={query}";
        ui.Window.FindControl<Button>("SaveSearchShortcutButton")!.Command!.Execute(null);
        LauncherUi.Pump();

        Assert.AreEqual("yt", ui.Settings.Current.SearchShortcuts[^1].Keyword);
        Assert.AreEqual(SearchShortcuts.Defaults.Count + 1, list.ItemCount);
        Assert.IsFalse(editor.IsVisible);
    });

    [TestMethod]
    public void EditingAnAiShortcut_HidesTheUrl() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Extensions);

        ui.ViewModel.CommandSettings.EditShortcutCommand.Execute(ui.ViewModel.CommandSettings.SearchShortcuts.Single(r => r.Keyword == "gpt"));
        LauncherUi.Pump();

        Assert.IsTrue(ui.Window.FindControl<Border>("SearchShortcutEditor")!.IsVisible);
        Assert.IsFalse(ui.Window.FindControl<TextBox>("ShortcutUrlBox")!.IsVisible);
    });
}

[TestClass]
public sealed class SnippetUiTests
{
    [TestMethod]
    public void Snippets_CanBeAddedFromSettings() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Extensions);

        var list = ui.Window.FindControl<ItemsControl>("SnippetList")!;
        var editor = ui.Window.FindControl<Border>("SnippetEditor")!;
        Assert.AreEqual(0, list.ItemCount);
        Assert.IsFalse(editor.IsVisible);

        ui.Window.FindControl<Button>("AddSnippetButton")!.Command!.Execute(null);
        LauncherUi.Pump();
        Assert.IsTrue(editor.IsVisible);
        var text = ui.Window.FindControl<TextBox>("SnippetTextBox")!;
        Assert.IsTrue(text.AcceptsReturn, "snippets can span lines");

        ui.Window.FindControl<TextBox>("SnippetNameBox")!.Text = "Signature";
        ui.Window.FindControl<TextBox>("SnippetKeywordBox")!.Text = "sig";
        text.Text = "Kind regards,\nIgor";
        ui.Window.FindControl<Button>("SaveSnippetButton")!.Command!.Execute(null);
        LauncherUi.Pump();

        Assert.AreEqual("sig", ui.Settings.Current.Snippets.Single().Keyword);
        Assert.AreEqual(1, list.ItemCount);
        Assert.IsFalse(editor.IsVisible);
    });
}
