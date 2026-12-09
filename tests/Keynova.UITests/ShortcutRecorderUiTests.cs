using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Keynova.Application.Settings;
using Keynova.Domain.Input;
using Keynova.Presentation.ViewModels;

namespace Keynova.UITests;

[TestClass]
public sealed class ShortcutRecorderUiTests
{
    private static RawInputModifiers Mod => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void OpenRecorderFor(LauncherUi ui, string query)
    {
        ui.Type(query);
        ui.Press(PhysicalKey.K, Mod);
        ui.Type("assign");
        ui.Press(PhysicalKey.Enter);
    }

    [TestMethod]
    public void AssignGlobalShortcut_RecordsAndSavesFromTheKeyboard() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        OpenRecorderFor(ui, "rider");

        Assert.IsTrue(ui.Window.RecorderPanel.IsVisible);
        Assert.AreSame(ui.Window.RecorderPanel, ui.Focused, "the recorder takes focus away from the search box");

        ui.Press(PhysicalKey.R, RawInputModifiers.Control | RawInputModifiers.Alt);
        Assert.IsTrue(ui.ViewModel.Recorder.CanSave);

        ui.Press(PhysicalKey.Enter);
        LauncherUi.Pump();

        Assert.IsFalse(ui.Window.RecorderPanel.IsVisible);
        Assert.AreEqual("Ctrl+Alt+R", ui.Settings.Current.Shortcuts.Applications.Single().Shortcut);
        Assert.AreEqual(Shortcut.Parse("Ctrl+Alt+R"), ui.Hotkeys.Registrations.Last().Shortcut);
        Assert.AreSame(ui.Window.SearchBox, ui.Focused);
        Assert.IsTrue(ui.ViewModel.Results[0].AccessoryIsShortcut);
    });

    [TestMethod]
    public void TypingWhileRecording_DoesNotChangeTheSearch() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        OpenRecorderFor(ui, "rider");

        ui.Type("xyz");

        Assert.AreEqual("rider", ui.ViewModel.Query);
    });

    [TestMethod]
    public void Escape_CancelsWithoutSaving() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        OpenRecorderFor(ui, "rider");
        ui.Press(PhysicalKey.R, RawInputModifiers.Control | RawInputModifiers.Alt);

        ui.Press(PhysicalKey.Escape);

        Assert.IsFalse(ui.ViewModel.Recorder.IsOpen);
        Assert.IsEmpty(ui.Settings.Current.Shortcuts.Applications);
        Assert.AreEqual(0, ui.HideRequests);
    });

    [TestMethod]
    public void Backspace_ClearsTheRecordedKeys() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        OpenRecorderFor(ui, "rider");
        ui.Press(PhysicalKey.R, RawInputModifiers.Control | RawInputModifiers.Alt);

        ui.Press(PhysicalKey.Backspace);

        Assert.IsFalse(ui.ViewModel.Recorder.HasKeys);
        Assert.IsFalse(ui.ViewModel.Recorder.CanSave);
    });

    [TestMethod]
    public void ConflictingCombinations_ExplainWhoOwnsThem() => HeadlessSetup.Run(async () =>
    {
        using var ui = new LauncherUi();
        await ui.Settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = [new ApplicationShortcut { ApplicationId = "test:firefox", Shortcut = "Ctrl+Alt+F" }] } });
        OpenRecorderFor(ui, "rider");

        ui.Press(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Alt);
        ui.Press(PhysicalKey.Enter);

        Assert.IsTrue(ui.ViewModel.Recorder.IsOpen, "Enter does nothing while the combination is taken");
        Assert.AreEqual("Already used by Firefox.", ui.ViewModel.Recorder.Message);
    });
}

[TestClass]
public sealed class ShortcutRecorderVisualTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    [TestMethod]
    public void Launcher_Dark_ShortcutRecorder() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Type("rider");
        ui.ViewModel.Recorder.Begin(ui.Catalog.FindApplication("test:jetbrains-rider")!);
        ui.ViewModel.Recorder.Record(ShortcutModifiers.Control | ShortcutModifiers.Alt, "R");
        VisualRegression.Verify(TestContext, ui, "launcher-dark-recorder");
    });
}
