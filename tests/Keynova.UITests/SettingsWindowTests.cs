using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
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
    public void Sidebar_SelectionGlidesBetweenSections() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        var highlight = ui.Window.FindControl<Border>("NavigationHighlight")!;
        LauncherUi.Pump();

        Assert.IsTrue(ui.ViewModel.AnimationsEnabled);
        Assert.IsTrue(highlight.IsVisible);
        Assert.AreEqual(NavRowBounds(ui, 0), ui.Window.NavigationSelection!.Target);
        Assert.IsNull(highlight.Transitions, "the first placement jumps straight to the row");
        Assert.AreEqual(Brushes.Transparent, NavRow(ui, 0).Background, "the row leaves the selection to the highlight");

        ui.Window.Navigation.SelectedIndex = 3;
        LauncherUi.Pump();

        Assert.AreEqual(NavRowBounds(ui, 3), ui.Window.NavigationSelection.Target);
        Assert.IsNotNull(highlight.Transitions, "moving between sections eases instead of jumping");
        Assert.IsInstanceOfType<Avalonia.Animation.Easings.CubicEaseOut>(((Avalonia.Animation.TransformOperationsTransition)highlight.Transitions[0]).Easing);
    });

    [TestMethod]
    public void Sidebar_SelectionStepsAsideWhenMotionIsOff() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.ViewModel.EnableAnimations = false;
        LauncherUi.Pump();
        LauncherUi.Pump();

        ui.Window.Navigation.SelectedIndex = 2;
        LauncherUi.Pump();

        Assert.IsFalse(ui.Window.FindControl<Border>("NavigationHighlight")!.IsVisible);
        Assert.AreNotEqual(Brushes.Transparent, NavRow(ui, 2).Background, "the row shows the selection instantly");
        Assert.AreEqual(Brushes.Transparent, NavRow(ui, 0).Background);
    });

    [TestMethod]
    public void Sidebar_HoverFadesInLikeTheLauncher() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.Pump();
        var row = NavRow(ui, 4);
        var fill = HoverFill(row);
        Assert.AreEqual(0, fill.Opacity);
        Assert.IsTrue(fill.Transitions!.OfType<Avalonia.Animation.DoubleTransition>().Any(t => t.Property == Visual.OpacityProperty));

        ui.Window.MouseMove(Centre(ui, row));
        Assert.IsTrue(PumpUntil(() =>
        {
            Assert.AreEqual(Brushes.Transparent, row.Background, "the row's own background never animates");
            return fill.Opacity >= 1;
        }), $"the hover colour fades in fully (opacity {fill.Opacity})");

        ui.Window.MouseMove(new Point(ui.Window.Bounds.Width - 1, ui.Window.Bounds.Height - 1));
        Assert.IsTrue(PumpUntil(() => fill.Opacity <= 0), $"and fades out when the pointer leaves (opacity {fill.Opacity})");
    });

    [TestMethod]
    public void Sidebar_HoverDoesNotCoverTheSelectedSection() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.Pump();
        var row = NavRow(ui, 0);

        ui.Window.MouseMove(Centre(ui, row));
        // Longer than the fade would take: it must still be clear.
        Assert.IsFalse(PumpUntil(() => HoverFill(row).Opacity > 0, TimeSpan.FromMilliseconds(400)));
        Assert.IsTrue(ui.Window.FindControl<Border>("NavigationHighlight")!.IsVisible, "the gliding highlight shows the selection");
    });

    [TestMethod]
    public void Sidebar_HoverUsesAColourDistinctFromTheSidebar() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        LauncherUi.Pump();
        var fill = HoverFill(NavRow(ui, 1));
        var sidebar = ui.Window.FindControl<Border>("Sidebar")!;

        Assert.AreNotEqual(((ISolidColorBrush)sidebar.Background!).Color, ((ISolidColorBrush)fill.Background!).Color, "hover is visible on the sidebar");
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
    public void ApplicationsMenuToggle_ChangesTheEntry() => HeadlessSetup.Run(() =>
    {
        var menu = new SettingsUi.FakeApplicationMenu();
        using var ui = new SettingsUi(applicationMenu: menu);
        Assert.IsTrue(ui.Window.ApplicationMenuToggle.IsEffectivelyVisible);

        ui.Window.ApplicationMenuToggle.IsChecked = true;
        LauncherUi.Pump();

        Assert.IsTrue(menu.Enabled);
    });

    private sealed class UpdateChecker : Keynova.Application.Updates.IUpdateChecker
    {
        public Task<Keynova.Application.Updates.UpdateCheckResult> CheckAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new Keynova.Application.Updates.UpdateCheckResult(
                Keynova.Application.Updates.UpdateStatus.Available, "Keynova 0.3.7 is available (you have 0.3.5).", "0.3.7", new Uri("https://github.com/IgorBabayan/keynova/releases/tag/v0.3.7")));
    }

    private sealed class UpdateInstaller(bool canInstall) : Keynova.Application.Updates.IUpdateInstaller
    {
        public bool CanInstall => canInstall;

        public Task<Keynova.Application.Updates.UpdateInstallResult> InstallAsync(string version, IProgress<int>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(new Keynova.Application.Updates.UpdateInstallResult(false, "not in tests"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AnAvailableUpdate_OffersDownloadAndInstall_WhereKeynovaCanUpdateItself(bool canInstall) => HeadlessSetup.Run(async () =>
    {
        var updates = new Keynova.Application.Updates.UpdateService(new UpdateChecker(), installer: new UpdateInstaller(canInstall));
        using var ui = new SettingsUi(updates: updates);
        ui.ViewModel.Navigate(Keynova.Presentation.ViewModels.Settings.SettingsSection.About);
        LauncherUi.Pump();
        Assert.IsFalse(ui.Window.InstallUpdateButton.IsEffectivelyVisible, "nothing found yet");
        Assert.IsFalse(ui.Window.DownloadUpdateButton.IsEffectivelyVisible);

        await ui.ViewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        LauncherUi.Pump();

        Assert.AreEqual("Download and install", ui.Window.InstallUpdateButton.Content);
        Assert.AreEqual(canInstall, ui.Window.InstallUpdateButton.IsEffectivelyVisible);
        Assert.AreEqual(!canInstall, ui.Window.DownloadUpdateButton.IsEffectivelyVisible, "a portable copy still opens the release page");
    });

    [TestMethod]
    public void ApplicationsMenuToggle_IsHiddenWhereUnsupported() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();

        Assert.IsFalse(ui.Window.ApplicationMenuToggle.IsEffectivelyVisible);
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
        Assert.AreEqual("Meta+Space", ui.Settings.Current.Shortcuts.LauncherShortcut);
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

    private static Border NavRow(SettingsUi ui, int index) =>
        ui.Window.Navigation.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("nav-row"));

    private static Rect NavRowBounds(SettingsUi ui, int index)
    {
        var row = NavRow(ui, index);
        var highlight = ui.Window.FindControl<Border>("NavigationHighlight")!;
        return new Rect(row.TranslatePoint(default, highlight.GetVisualParent()!)!.Value, row.Bounds.Size);
    }

    private static Border HoverFill(Border row) =>
        row.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("hover-fill"));

    private static Point Centre(SettingsUi ui, Border row) =>
        row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), ui.Window)!.Value;

    /// <summary>Pumps frames until <paramref name="done"/> holds or the time is up (default 2 s); false on timeout.</summary>
    private static bool PumpUntil(Func<bool> done, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(2));
        while (!done())
        {
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            LauncherUi.Pump();
            Thread.Sleep(5);
        }

        return true;
    }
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
