using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keynova.Application.Settings;
using Keynova.Domain.Input;
using Keynova.Presentation.ViewModels.Settings;

namespace Keynova.UITests;

[TestClass]
public sealed class SettingsWindowTests
{
    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    [TestMethod]
    public void Opens_OnTheGeneralSection() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();

        Assert.AreEqual("Keynova Settings", ui.Window.Title);
        Assert.IsTrue(ui.Window.GeneralPage.IsVisible);
        Assert.IsFalse(ui.Window.ShortcutsPage.IsVisible);
        Assert.IsTrue(ui.Window.LaunchAtLoginToggle.IsChecked);
    });

    [TestMethod]
    public void Sidebar_SwitchesSections() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();

        ui.Window.Navigation.SelectedIndex = 2;
        LauncherUi.Pump();

        Assert.IsTrue(ui.ViewModel.IsShortcuts);
        Assert.IsTrue(ui.Window.ShortcutsPage.IsVisible);
        Assert.IsFalse(ui.Window.GeneralPage.IsVisible);
    });

    [TestMethod]
    public void Toggles_WriteSettingsImmediately() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();

        ui.Window.TrayToggle.IsChecked = false;
        ui.Window.LaunchAtLoginToggle.IsChecked = false;
        LauncherUi.Pump();

        Assert.IsFalse(ui.Settings.Current.General.ShowTrayIcon);
        Assert.IsFalse(ui.AutoStart.IsEnabled());
    });

    [TestMethod]
    public void ThemeChoice_IsSaved() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Appearance);

        ui.Window.ThemeBox.SelectedItem = ui.ViewModel.Themes.Single(t => t.Value == ThemeMode.Light);
        LauncherUi.Pump();

        Assert.AreEqual(ThemeMode.Light, ui.Settings.Current.Appearance.Theme);
    });

    [TestMethod]
    public void LauncherShortcut_IsRecordedFromTheKeyboard() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Shortcuts);

        ui.Window.LauncherShortcutButton.Command!.Execute(null);
        LauncherUi.Pump();
        Assert.IsTrue(ui.ViewModel.LauncherShortcut.IsRecording);

        ui.Press(PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);

        Assert.IsFalse(ui.ViewModel.LauncherShortcut.IsRecording);
        Assert.AreEqual("Ctrl+Shift+Space", ui.Settings.Current.Shortcuts.LauncherShortcut);
        Assert.AreEqual(Shortcut.Parse("Ctrl+Shift+Space"), ui.Hotkeys.Registrations.Last().Shortcut);
    });

    [TestMethod]
    public void Escape_CancelsRecording() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Shortcuts);
        ui.ViewModel.LauncherShortcut.Begin();

        ui.Press(PhysicalKey.Escape);

        Assert.IsFalse(ui.ViewModel.LauncherShortcut.IsRecording);
        Assert.AreEqual("Alt+Space", ui.Settings.Current.Shortcuts.LauncherShortcut);
    });

    [TestMethod]
    public void AddingAnApplicationShortcut_FromTheComboBox() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Shortcuts);

        ui.Window.AddApplicationBox.SelectedItem = ui.ViewModel.AssignableApplications.Single(a => a.Name == "Terminal");
        LauncherUi.Pump();
        ui.Press(PhysicalKey.T, RawInputModifiers.Control | RawInputModifiers.Alt);

        Assert.AreEqual("Ctrl+Alt+T", ui.Settings.Current.Shortcuts.Applications.Single().Shortcut);
        Assert.IsNull(ui.Window.AddApplicationBox.SelectedItem, "the picker resets for the next one");
        var rows = ui.Window.ApplicationShortcutList.GetRealizedContainers().ToList();
        Assert.HasCount(1, rows);
    });

    [TestMethod]
    public void Reset_AsksForConfirmation() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Advanced);

        Assert.IsFalse(ui.Window.ConfirmResetButton.IsEffectivelyVisible);
        ui.ViewModel.BeginResetCommand.Execute(null);
        LauncherUi.Pump();

        Assert.IsTrue(ui.Window.ConfirmResetButton.IsEffectivelyVisible);
    });

    [TestMethod]
    public void ClosingTheWindow_StopsRecording() => HeadlessSetup.Run(() =>
    {
        var ui = new SettingsUi();
        var ended = 0;
        ui.ViewModel.RecordingEnded += (_, _) => ended++;
        ui.ViewModel.LauncherShortcut.Begin();

        ui.Dispose();

        Assert.AreEqual(1, ended);
    });
}

[TestClass]
public sealed class LauncherSettingsEntryTests
{
    [TestMethod]
    public void GearButtonAndCtrlComma_OpenSettings() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var requests = 0;
        ui.ViewModel.SettingsRequested += (_, _) => requests++;

        ui.Window.SettingsButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        ui.Press(PhysicalKey.Comma, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);

        Assert.AreEqual(2, requests);
        Assert.AreEqual(2, ui.HideRequests, "the launcher steps aside for the settings window");
    });
}

[TestClass]
public sealed class SettingsVisualTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    [TestMethod]
    public void Settings_Dark_General() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        VisualRegression.Verify(TestContext, ui.Window, "settings-dark-general");
    });

    [TestMethod]
    public void Settings_Light_General() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.UseTheme(ThemeVariant.Light);
        VisualRegression.Verify(TestContext, ui.Window, "settings-light-general");
    });

    [TestMethod]
    public void Settings_Dark_Shortcuts() => HeadlessSetup.Run(async () =>
    {
        using var ui = new SettingsUi();
        await ui.Settings.UpdateAsync(s => s with
        {
            Shortcuts = s.Shortcuts with
            {
                Applications =
                [
                    new ApplicationShortcut { ApplicationId = "test:jetbrains-rider", Shortcut = "Ctrl+Alt+R" },
                    new ApplicationShortcut { ApplicationId = "test:terminal", Shortcut = "Ctrl+Alt+T", RunAsAdministrator = true, ActivateExisting = false },
                ],
            },
        });
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Show(SettingsSection.Shortcuts);
        VisualRegression.Verify(TestContext, ui.Window, "settings-dark-shortcuts");
    });

    [TestMethod]
    public void Settings_Dark_Appearance() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Show(SettingsSection.Appearance);
        VisualRegression.Verify(TestContext, ui.Window, "settings-dark-appearance");
    });

    [TestMethod]
    public void Settings_Dark_Advanced() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Show(SettingsSection.Advanced);
        VisualRegression.Verify(TestContext, ui.Window, "settings-dark-advanced");
    });
}
