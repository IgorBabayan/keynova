using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keynova.Application.Settings;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Controls;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Tests.Shared;

namespace Keynova.UITests;

[TestClass]
public sealed class ScreenReaderTests
{
    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    [TestMethod]
    public void TheSelectedResult_IsReadFromALiveRegion() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var announcer = ui.Window.FindControl<TextBlock>("Announcer")!;

        ui.Type("firefox");

        Assert.AreEqual(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(announcer));
        Assert.AreEqual(ui.ViewModel.Announcement, announcer.Text);
        StringAssert.StartsWith(AccessibleLabels.NameOf(announcer), "Firefox");
        Assert.IsTrue(announcer.IsEffectivelyVisible, "a collapsed element isn't in the accessibility tree");
        Assert.AreEqual(0, announcer.Opacity, "but it isn't drawn");

        ui.Press(PhysicalKey.ArrowDown);
        Assert.AreEqual(ui.ViewModel.Announcement, AccessibleLabels.NameOf(announcer));
    });

    [TestMethod]
    public void TheSearchBox_IsNamedAndExplained() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var peer = ControlAutomationPeer.CreatePeerForElement(ui.Window.SearchBox);

        Assert.IsFalse(string.IsNullOrWhiteSpace(peer.GetName()));
        StringAssert.Contains(peer.GetHelpText(), "Up and Down");
        Assert.AreEqual(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(ui.Window.FindControl<TextBlock>("NoticeText")!), "notices are read out");
    });

    [TestMethod]
    public void EveryInputInSettings_HasAName() => HeadlessSetup.Run(async () =>
    {
        using var ui = new SettingsUi();
        await ui.Settings.UpdateAsync(s => s with { AdditionalApplicationDirectories = ["/home/igor/Tools"] });
        LauncherUi.Pump();

        var unnamed = new List<string>();
        foreach (var section in Enum.GetValues<SettingsSection>())
        {
            ui.Show(section);
            LauncherUi.Pump();
            // A slider's own track buttons are parts of it, not inputs to name: the slider is what is announced.
            foreach (var control in ui.Window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && AccessibleLabels.IsInput(c) && c.TemplatedParent is not Slider))
            {
                if (string.IsNullOrWhiteSpace(AccessibleLabels.NameOf(control)))
                {
                    unnamed.Add($"{section}: {control.GetType().Name} {control.Name}");
                }
            }
        }

        Assert.IsEmpty(unnamed, string.Join(Environment.NewLine, unnamed));
    });

    [TestMethod]
    public void SettingsToggles_AreLabelledByTheirRow() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        var toggle = ui.Window.FindControl<ToggleSwitch>("TrayToggle")!;
        var peer = ControlAutomationPeer.CreatePeerForElement(toggle);

        Assert.AreEqual("Show tray icon", peer.GetName());
        StringAssert.Contains(peer.GetHelpText(), "notification area", "the detail line describes it");
    });

    [TestMethod]
    public void ChoiceItems_AreReadByTheirLabel() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Appearance);
        var theme = ui.Window.FindControl<ListBox>("ThemeBox")!;
        var accent = ui.Window.FindControl<ListBox>("AccentBox")!;

        var themeNames = theme.GetRealizedContainers().Select(c => AccessibleLabels.NameOf(c)).ToArray();

        CollectionAssert.AreEqual(new[] { "System", "Dark", "Light", "High contrast" }, themeNames);
        Assert.AreEqual("Indigo", AccessibleLabels.NameOf(accent.ContainerFromIndex(0)!));
        Assert.AreEqual("General", AccessibleLabels.NameOf(ui.Window.FindControl<ListBox>("Navigation")!.ContainerFromIndex(0)!));
    });
}

[TestClass]
public sealed class SettingsKeyboardTests
{
    [TestMethod]
    public void ControlTab_SwitchesSections_AndWraps() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();

        ui.Press(PhysicalKey.Tab, RawInputModifiers.Control);
        Assert.AreEqual(SettingsSection.Appearance, ui.ViewModel.SelectedSection.Section);
        ui.Press(PhysicalKey.PageDown, RawInputModifiers.Control);
        Assert.AreEqual(SettingsSection.Shortcuts, ui.ViewModel.SelectedSection.Section);
        ui.Press(PhysicalKey.PageUp, RawInputModifiers.Control);
        ui.Press(PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.AreEqual(SettingsSection.General, ui.ViewModel.SelectedSection.Section);
        ui.Press(PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.AreEqual(SettingsSection.About, ui.ViewModel.SelectedSection.Section, "wraps around");
        Assert.IsTrue(ui.Window.FindControl<ListBox>("Navigation")!.IsKeyboardFocusWithin, "focus follows to the sidebar");
    });

    [TestMethod]
    public void SettingsOpen_WithFocusInTheSidebar() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();

        Assert.IsTrue(ui.Window.FindControl<ListBox>("Navigation")!.IsKeyboardFocusWithin);
        ui.Press(PhysicalKey.ArrowDown);
        Assert.AreEqual(SettingsSection.Appearance, ui.ViewModel.SelectedSection.Section, "arrows pick a section");
    });

    [TestMethod]
    public void F6_MovesBetweenTheSidebarAndTheSection() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        var navigation = ui.Window.FindControl<ListBox>("Navigation")!;

        ui.Press(PhysicalKey.F6);
        Assert.IsFalse(navigation.IsKeyboardFocusWithin);
        Assert.IsTrue(ui.Window.FindControl<StackPanel>("GeneralPage")!.IsKeyboardFocusWithin, "the first control of General");

        ui.Press(PhysicalKey.F6);
        Assert.IsTrue(navigation.IsKeyboardFocusWithin);
    });

    [TestMethod]
    public void Escape_ClosesSettings_ButFirstClosesAnOpenDropdown() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Appearance);
        var monitor = ui.Window.FindControl<ComboBox>("MonitorBox")!;
        monitor.Focus(NavigationMethod.Tab);
        monitor.IsDropDownOpen = true;
        LauncherUi.Pump();
        var closed = false;
        ui.Window.Closed += (_, _) => closed = true;

        ui.Press(PhysicalKey.Escape);
        Assert.IsFalse(monitor.IsDropDownOpen);
        Assert.IsFalse(closed, "the first Escape only closed the dropdown");

        ui.Press(PhysicalKey.Escape);
        Assert.IsTrue(closed);
    });

    [TestMethod]
    public void Escape_WhileRecording_CancelsTheRecording() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        ui.Show(SettingsSection.Shortcuts);
        var closed = false;
        ui.Window.Closed += (_, _) => closed = true;
        ui.ViewModel.LauncherShortcut.BeginCommand.Execute(null);
        LauncherUi.Pump();

        ui.Press(PhysicalKey.Escape);

        Assert.IsFalse(ui.ViewModel.LauncherShortcut.IsRecording);
        Assert.IsFalse(closed);
    });
}

[TestClass]
public sealed class HighContrastUiTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() =>
    {
        // High contrast lends Fluent's palette its highlight colour; give the default accent back.
        ThemeController.ApplyAccent(Avalonia.Application.Current!, AccentColor.Indigo);
        LauncherUi.UseTheme(ThemeVariant.Dark);
    });

    private sealed class ContrastPreferences(bool prefers, HighContrastPalette? palette = null) : ISystemPreferences
    {
        public bool PrefersReducedMotion => false;

        public bool PrefersHighContrast { get; set; } = prefers;

        public HighContrastPalette? HighContrastColors => palette;
    }

    internal static void UseHighContrast(HighContrastPalette? palette = null)
    {
        palette ??= HighContrastTheme.DefaultPalette;
        var variant = HighContrastTheme.IsLight(palette) ? KeynovaThemes.HighContrastLight : KeynovaThemes.HighContrastDark;
        HighContrastTheme.Install(Avalonia.Application.Current!, variant, palette);
        LauncherUi.UseTheme(variant);
    }

    [TestMethod]
    public void Launcher_HighContrast() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        UseHighContrast();
        ui.Type("vs");
        VisualRegression.Verify(TestContext, ui, "launcher-highcontrast-search");
    });

    [TestMethod]
    public void Launcher_HighContrast_SystemLightPalette() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        // Windows' "Desert" contrast theme.
        UseHighContrast(new HighContrastPalette(0xFFFFFAEF, 0xFF3D3D3D, 0xFF903909, 0xFFFFF5E3, 0xFF676767, 0xFF1C5E75));
        ui.Type("vs");
        VisualRegression.Verify(TestContext, ui, "launcher-highcontrast-light-search");
    });

    [TestMethod]
    public void Settings_HighContrast() => HeadlessSetup.Run(() =>
    {
        using var ui = new SettingsUi();
        UseHighContrast();
        ui.Show(SettingsSection.Appearance);
        VisualRegression.Verify(TestContext, ui.Window, "settings-highcontrast-appearance");
    });

    [TestMethod]
    public void TheSystemsContrastTheme_IsFollowed_WhenTheThemeIsSystem() => HeadlessSetup.Run(async () =>
    {
        var settings = new InMemorySettingsService();
        var preferences = new ContrastPreferences(true, new HighContrastPalette(0xFF202020, 0xFFFFFFFF, 0xFF8EE3F0, 0xFF263B50, 0xFFA6A6A6, 0xFF75E9FC));
        var theme = new ThemeController(settings, new AvaloniaUiDispatcher(), preferences);
        var application = Avalonia.Application.Current!;

        theme.Attach(application);
        await WaitFor(() => application.RequestedThemeVariant == KeynovaThemes.HighContrastDark);
        Assert.IsTrue(application.TryGetResource("SelectionBorderBrush", KeynovaThemes.HighContrastDark, out var border));
        Assert.AreEqual(Avalonia.Media.Color.FromUInt32(0xFF8EE3F0), ((Avalonia.Media.SolidColorBrush)border!).Color, "the system's own highlight colour");

        await settings.UpdateAsync(s => s with { Appearance = s.Appearance with { Theme = ThemeMode.Dark } });
        await WaitFor(() => application.RequestedThemeVariant == ThemeVariant.Dark);

        await settings.UpdateAsync(s => s with { Appearance = s.Appearance with { Theme = ThemeMode.System } });
        preferences.PrefersHighContrast = false;
        theme.Refresh();
        await WaitFor(() => application.RequestedThemeVariant == ThemeVariant.Default);
    });

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
            LauncherUi.Pump();
        }

        Assert.IsTrue(condition());
    }
}
