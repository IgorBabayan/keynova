using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.Hosting;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Tests.Shared;

namespace Keynova.UITests;

[TestClass]
public sealed class PageUiTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    private static readonly DetailView Notes = new()
    {
        Title = "Keynova 1.2 release notes",
        Text = "Faster search across large Start Menus.\nNight Owl and Catppuccin colour schemes.\nExtensions with lists, pages and forms.",
        Metadata = [new DetailMetadata("Released", "10 December 2026"), new DetailMetadata("Size", "38 MB")],
        Actions = [new ItemAction("copy", "Copy Notes", "copy", _ => Task.FromResult(CommandResult.Success("Copied.")), HidesLauncher: false)],
    };

    [TestMethod]
    public void ADetailPage_CoversTheResults_AndEscapeGoesBack() => HeadlessSetup.Run(async () =>
    {
        using var ui = new LauncherUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        await ui.ViewModel.OpenDetailAsync(new FakeDetailCommand(Notes));
        LauncherUi.Pump();

        Assert.IsTrue(ui.Window.FindControl<Border>("DetailPanel")!.IsVisible);
        Assert.AreSame(ui.Window.FindControl<Border>("DetailPanel"), ui.Focused, "typing doesn't go to the search box");
        VisualRegression.Verify(TestContext, ui, "launcher-dark-detail");

        ui.Press(PhysicalKey.Enter);
        Assert.AreEqual("Copied.", ui.ViewModel.Notice);
        ui.Press(PhysicalKey.Escape);
        Assert.IsFalse(ui.ViewModel.IsPageOpen);
        Assert.AreSame(ui.Window.SearchBox, ui.Focused);
    });

    [TestMethod]
    public void AForm_TakesInput_AndEnterSubmits() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        var command = new FakeFormCommand();
        ui.ViewModel.OpenForm(command);
        LauncherUi.Pump();
        LauncherUi.Pump();

        var title = ui.Window.FindControl<ItemsControl>("FormFields")!.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
        Assert.AreSame(title, ui.Focused, "the first field has focus");
        VisualRegression.Verify(TestContext, ui, "launcher-dark-form");

        ui.Press(PhysicalKey.Enter);
        StringAssert.Contains(ui.ViewModel.Form.Error, "required");
        ui.Type("Groceries");
        ui.Press(PhysicalKey.Enter);

        Assert.AreEqual("Groceries", command.Submissions.Single()["title"]);
        Assert.IsFalse(ui.ViewModel.Form.IsOpen);
    });

    [TestMethod]
    public void EnterInAMultilineField_AddsALine() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var command = new FakeFormCommand();
        ui.ViewModel.OpenForm(command);
        LauncherUi.Pump();
        LauncherUi.Pump();
        var body = ui.Window.FindControl<ItemsControl>("FormFields")!.GetVisualDescendants().OfType<TextBox>().Single(t => t.AcceptsReturn && t.IsEffectivelyVisible);
        body.Focus();
        LauncherUi.Pump();

        ui.Press(PhysicalKey.Enter);

        Assert.IsEmpty(command.Submissions, "Enter in a multi-line field is a new line");
        Assert.IsTrue(ui.ViewModel.Form.IsOpen);
    });
}

[TestClass]
public sealed class ColorSchemeUiTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() =>
    {
        ThemeController.ApplyAccent(Avalonia.Application.Current!, Keynova.Application.Settings.AccentColor.Indigo);
        LauncherUi.UseTheme(ThemeVariant.Dark);
    });

    [TestMethod]
    [DataRow("night-owl", "launcher-night-owl")]
    [DataRow("catppuccin-mocha", "launcher-catppuccin-mocha")]
    [DataRow("catppuccin-latte", "launcher-catppuccin-latte")]
    public void BundledSchemes_Render(string id, string baseline) => HeadlessSetup.Run(() =>
    {
        var manifest = ExtensionManifest.Load(BundledThemes());
        var theme = manifest.Themes.Single(t => t.Id == id);
        var scheme = new Keynova.Application.Settings.ColorScheme($"{manifest.Id}/{theme.Id}", theme.Name, theme.IsDark, theme.Colors, manifest.Name);
        using var ui = new LauncherUi();
        var variant = SchemeTheme.VariantFor(scheme);
        SchemeTheme.Install(Avalonia.Application.Current!, variant, scheme);
        LauncherUi.UseTheme(variant);
        ui.Type("vs");

        VisualRegression.Verify(TestContext, ui, baseline);
    });

    [TestMethod]
    public void TheExtensionApproval_IsShownBeforeTurningOn() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Show(Keynova.Presentation.ViewModels.Settings.SettingsSection.Extensions);
        var weather = ui.ViewModel.Extensions.Extensions.Single(e => e.Id == "com.example.weather");

        weather.Enabled = true;
        LauncherUi.Pump();

        Assert.IsTrue(weather.IsAskingApproval);
        Assert.IsEmpty(ui.Extensions.Toggles, "nothing is turned on yet");
        VisualRegression.Verify(TestContext, ui.Window, "settings-dark-extension-approval");
        weather.AllowCommand.Execute(null);
        LauncherUi.Pump();
        Assert.AreEqual(("com.example.weather", true), ui.Extensions.Toggles.Single());
    });

    private static string BundledThemes([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "src", "Keynova.Desktop", "extensions", "keynova.themes"));
}
