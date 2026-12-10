using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Keynova.Presentation.ViewModels.Settings;

namespace Keynova.UITests;

[TestClass]
public sealed class AliasEditorUiTests
{
    private static RawInputModifiers Mod => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    [TestMethod]
    public void SetAlias_FromTheKeyboard_ThenFindTheAppByIt() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Type("rider");
        ui.Press(PhysicalKey.K, Mod);
        ui.Type("alias");
        ui.Press(PhysicalKey.Enter);

        Assert.IsTrue(ui.Window.AliasPanel.IsVisible);
        Assert.AreSame(ui.Window.AliasBox, ui.Focused);

        ui.Type("jr");
        ui.Press(PhysicalKey.Enter);

        Assert.IsFalse(ui.Window.AliasPanel.IsVisible);
        Assert.AreEqual("jr", ui.Aliases.Snapshot["app:test:jetbrains-rider"]);
        Assert.AreSame(ui.Window.SearchBox, ui.Focused);
        Assert.AreEqual("rider", ui.ViewModel.Query, "typing the alias never reached the search box");

        ui.Window.SearchBox.Text = string.Empty;
        ui.Type("jr");
        Assert.AreEqual("JetBrains Rider", ui.ViewModel.SelectedRow!.Title);
    });

    [TestMethod]
    public void Escape_CancelsTheAliasEditor() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.ViewModel.AliasEditor.Begin(ui.Catalog.FindItem("app:test:firefox")!);
        LauncherUi.Pump();
        ui.Type("zz");

        ui.Press(PhysicalKey.Escape);

        Assert.IsFalse(ui.ViewModel.AliasEditor.IsOpen);
        Assert.IsEmpty(ui.Aliases.Snapshot);
        Assert.AreEqual(0, ui.HideRequests);
    });
}

[TestClass]
public sealed class ExtensionsPageTests
{
    [TestMethod]
    public void Commands_CanBeTurnedOff() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Extensions);

        Assert.IsTrue(ui.Window.ExtensionsPage.IsVisible);
        ui.ViewModel.Commands.Single(c => c.Id == "keynova.quit").Enabled = false;
        LauncherUi.Pump();

        CollectionAssert.AreEqual(new[] { "keynova.quit" }, ui.Settings.Current.DisabledCommands.ToArray());
    });

    [TestMethod]
    public void ClearHistory_IsDisabledWhenThereIsNone() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Applications);
        Assert.IsFalse(ui.Window.ClearUsageButton.IsEnabled);

        ui.Usage.Record("app:test:firefox", DateTimeOffset.UtcNow);
        LauncherUi.Pump();

        Assert.IsTrue(ui.Window.ClearUsageButton.IsEnabled);
    });
}

[TestClass]
public sealed class StorageVisualTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    [TestMethod]
    public void Launcher_Dark_Recent() => HeadlessSetup.Run(async () =>
    {
        using var ui = new LauncherUi();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 4; i++)
        {
            ui.Usage.Record("app:test:visual-studio-code", now);
        }

        ui.Usage.Record("app:test:terminal", now);
        await ui.Aliases.SetAsync("app:test:visual-studio-code", "code");
        await ui.Settings.UpdateAsync(s => s with { Favorites = ["app:test:jetbrains-rider"] });
        LauncherUi.UseTheme(ThemeVariant.Dark);
        VisualRegression.Verify(TestContext, ui, "launcher-dark-recent");
    });

    [TestMethod]
    public void Launcher_Dark_AliasEditor() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Type("firefox");
        ui.ViewModel.AliasEditor.Begin(ui.Catalog.FindItem("app:test:firefox")!);
        ui.ViewModel.AliasEditor.Text = "ff";
        LauncherUi.Pump();
        VisualRegression.Verify(TestContext, ui, "launcher-dark-alias");
    });

    [TestMethod]
    public void Settings_Dark_Extensions() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.ViewModel.Commands.Single(c => c.Id == "keynova.toggle-launch-at-login").Enabled = false;
        ui.Show(SettingsSection.Extensions);
        VisualRegression.Verify(TestContext, ui.Window, "settings-dark-extensions");
    });

    [TestMethod]
    public void Settings_Dark_Applications() => HeadlessSetup.Run(async () =>
    {
        using var ui = new SettingsUi();
        ui.Usage.Record("app:test:firefox", DateTimeOffset.UtcNow);
        await ui.Aliases.SetAsync("app:test:firefox", "ff");
        await ui.Settings.UpdateAsync(s => s with { Favorites = ["app:test:jetbrains-rider", "app:test:terminal"] });
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Show(SettingsSection.Applications);
        VisualRegression.Verify(TestContext, ui.Window, "settings-dark-applications");
    });
}

[TestClass]
public sealed class DropdownVisualTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    [TestMethod]
    public void Settings_Dark_OpenDropdown() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Show(SettingsSection.Appearance);
        ui.Window.MonitorBox.IsDropDownOpen = true;
        LauncherUi.Pump();

        var popup = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(ui.Window.MonitorBox)
            .OfType<Avalonia.Controls.Primitives.Popup>().Single();
        Assert.IsTrue(popup.IsOpen);
        var host = Avalonia.Controls.TopLevel.GetTopLevel(popup.Child) ?? throw new AssertFailedException("The dropdown has no popup window.");
        // Headless rendering draws popups in the window's overlay layer, so the window frame shows the open list.
        VisualRegression.Verify(TestContext, host, "settings-dark-dropdown-open");
    });
}
