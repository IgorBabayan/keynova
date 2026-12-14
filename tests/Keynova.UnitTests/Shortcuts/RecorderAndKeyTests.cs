using Avalonia.Input;
using Keynova.Application.Actions;
using Keynova.Application.Settings;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Controls;
using Keynova.Presentation.ViewModels;
using Keynova.UnitTests.Presentation;

namespace Keynova.UnitTests.Shortcuts;

[TestClass]
public sealed class KeyNamesTests
{
    [TestMethod]
    [DataRow(Key.R, "R")]
    [DataRow(Key.D7, "7")]
    [DataRow(Key.NumPad3, "3")]
    [DataRow(Key.F12, "F12")]
    [DataRow(Key.Space, "Space")]
    [DataRow(Key.OemComma, "Comma")]
    [DataRow(Key.OemTilde, "Backtick")]
    [DataRow(Key.PageDown, "PageDown")]
    public void Keys_MapToShortcutNames(Key key, string expected)
    {
        Assert.AreEqual(expected, KeyNames.ToShortcutKey(key));
    }

    [TestMethod]
    public void EveryMappedKey_IsAValidShortcutKey()
    {
        foreach (var key in Enum.GetValues<Key>())
        {
            if (KeyNames.ToShortcutKey(key) is { } name)
            {
                Assert.IsTrue(Shortcut.TryParse("Ctrl+" + name, out _), $"{key} → {name}");
            }
        }
    }

    [TestMethod]
    public void ModifierKeys_AreRecognised()
    {
        Assert.IsTrue(KeyNames.IsModifier(Key.LeftCtrl));
        Assert.IsTrue(KeyNames.IsModifier(Key.RWin));
        Assert.IsFalse(KeyNames.IsModifier(Key.A));
        Assert.AreEqual(ShortcutModifiers.Alt, KeyNames.ModifierOf(Key.RightAlt));
        Assert.IsNull(KeyNames.ToShortcutKey(Key.LeftShift));
        Assert.AreEqual(ShortcutModifiers.Control | ShortcutModifiers.Shift, KeyNames.ToModifiers(KeyModifiers.Control | KeyModifiers.Shift));
    }
}

[TestClass]
public sealed class ShortcutRecorderTests
{
    private static Keynova.Domain.Applications.AppEntry Rider(LauncherFixture f) => f.Catalog.FindApplication("test:jetbrains-rider")!;

    [TestMethod]
    public void Begin_OpensOnceAndAsksForKeys()
    {
        using var f = new LauncherFixture();
        var recorder = f.ViewModel.Recorder;
        var started = 0;
        recorder.Started += (_, _) => started++;

        recorder.Begin(Rider(f));
        recorder.Begin(Rider(f));

        Assert.IsTrue(recorder.IsOpen);
        Assert.AreEqual(1, started);
        Assert.AreEqual("Global shortcut for JetBrains Rider", recorder.Title);
        Assert.AreEqual(ShortcutRecorderViewModel.Hint, recorder.Message);
        Assert.IsFalse(recorder.CanSave);
    }

    [TestMethod]
    public void ValidCombinations_CanBeSaved()
    {
        using var f = new LauncherFixture();
        var recorder = f.ViewModel.Recorder;
        recorder.Begin(Rider(f));

        recorder.ShowModifiers(ShortcutModifiers.Control | ShortcutModifiers.Alt);
        Assert.HasCount(2, recorder.Keys);

        recorder.Record(ShortcutModifiers.Control | ShortcutModifiers.Alt, "R");

        Assert.IsTrue(recorder.CanSave);
        Assert.AreEqual(Shortcut.Parse("Ctrl+Alt+R"), recorder.Candidate);
        Assert.HasCount(3, recorder.Keys);
    }

    [TestMethod]
    public void TypingKeys_AreRejected()
    {
        using var f = new LauncherFixture();
        var recorder = f.ViewModel.Recorder;
        recorder.Begin(Rider(f));

        recorder.Record(ShortcutModifiers.Shift, "R");

        Assert.IsFalse(recorder.CanSave);
        Assert.AreEqual(NoticeKind.Error, recorder.MessageKind);
    }

    [TestMethod]
    public async Task Duplicates_AreRejectedWithTheirOwner()
    {
        using var f = new LauncherFixture();
        await f.Settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = [new ApplicationShortcut { ApplicationId = "test:firefox", Shortcut = "Ctrl+Alt+F" }] } });
        var recorder = f.ViewModel.Recorder;
        recorder.Begin(Rider(f));

        recorder.Record(ShortcutModifiers.Control | ShortcutModifiers.Alt, "F");
        Assert.AreEqual("Already used by Firefox.", recorder.Message);

        recorder.Record(ShortcutModifiers.Meta, "Space");
        Assert.AreEqual("Already used by the Keynova launcher.", recorder.Message);
        Assert.IsFalse(recorder.CanSave);
    }

    [TestMethod]
    public async Task Saving_RegistersTheShortcut()
    {
        using var f = new LauncherFixture();
        var recorder = f.ViewModel.Recorder;
        var ended = 0;
        recorder.Ended += (_, _) => ended++;
        recorder.Begin(Rider(f));
        recorder.Record(ShortcutModifiers.Control | ShortcutModifiers.Alt, "R");

        await f.ViewModel.SaveRecordingAsync();

        Assert.IsFalse(recorder.IsOpen);
        Assert.AreEqual(1, ended);
        Assert.AreEqual("Ctrl+Alt+R", f.Settings.Current.Shortcuts.Applications.Single().Shortcut);
        Assert.IsTrue(f.Shortcuts.StatusFor("test:jetbrains-rider")!.IsRegistered);
        Assert.AreEqual(NoticeKind.Success, f.ViewModel.NoticeKind);
        StringAssert.Contains(f.ViewModel.Notice, "now opens JetBrains Rider");
    }

    [TestMethod]
    public async Task OsConflicts_RestoreThePreviousShortcut()
    {
        using var f = new LauncherFixture();
        await f.Settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = [new ApplicationShortcut { ApplicationId = "test:jetbrains-rider", Shortcut = "Ctrl+Alt+J" }] } });
        var recorder = f.ViewModel.Recorder;
        recorder.Begin(Rider(f));
        Assert.AreEqual(Shortcut.Parse("Ctrl+Alt+J"), recorder.Candidate, "the current shortcut is shown first");

        f.Hotkeys.NextStatus = HotkeyRegistrationStatus.Conflict;
        recorder.Record(ShortcutModifiers.Control | ShortcutModifiers.Alt, "K");
        await f.ViewModel.SaveRecordingAsync();

        Assert.AreEqual("Ctrl+Alt+J", f.Settings.Current.Shortcuts.Applications.Single().Shortcut);
        Assert.AreEqual(NoticeKind.Error, f.ViewModel.NoticeKind);
    }

    [TestMethod]
    public void Escape_CancelsTheRecorderBeforeHiding()
    {
        using var f = new LauncherFixture();
        var hidden = 0;
        f.ViewModel.HideRequested += (_, _) => hidden++;
        f.ViewModel.Recorder.Begin(Rider(f));

        f.ViewModel.Escape();

        Assert.IsFalse(f.ViewModel.Recorder.IsOpen);
        Assert.AreEqual(0, hidden);
    }

    [TestMethod]
    public void HidingTheLauncher_NeverLeavesShortcutsSuspended()
    {
        using var f = new LauncherFixture();
        var ended = 0;
        f.ViewModel.Recorder.Ended += (_, _) => ended++;
        f.ViewModel.Recorder.Begin(Rider(f));

        f.ViewModel.OnHidden();

        Assert.IsFalse(f.ViewModel.Recorder.IsOpen);
        Assert.AreEqual(1, ended);
    }

    [TestMethod]
    public async Task Actions_OfferAssignChangeAndRemove()
    {
        using var f = new LauncherFixture();
        f.ViewModel.Query = "rider";

        var ids = f.ViewModel.GetActions(f.ViewModel.SelectedRow!.Item).Select(a => a.Id).ToList();
        CollectionAssert.Contains(ids, ActionIds.AssignShortcut);
        CollectionAssert.DoesNotContain(ids, ActionIds.RemoveShortcut);
        Assert.IsLessThan(ids.IndexOf(ActionIds.AddFavorite), ids.IndexOf(ActionIds.AssignShortcut));

        await f.Settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = [new ApplicationShortcut { ApplicationId = "test:jetbrains-rider", Shortcut = "Ctrl+Alt+R" }] } });
        var actions = f.ViewModel.GetActions(f.ViewModel.SelectedRow!.Item);
        Assert.AreEqual("Change Global Shortcut…", actions.Single(a => a.Id == ActionIds.AssignShortcut).Title);

        await f.ViewModel.ExecuteAsync(actions.Single(a => a.Id == ActionIds.RemoveShortcut));
        Assert.IsEmpty(f.Settings.Current.Shortcuts.Applications);
    }

    [TestMethod]
    public async Task AssignedShortcuts_AreShownOnResultRows()
    {
        using var f = new LauncherFixture();
        await f.Settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = [new ApplicationShortcut { ApplicationId = "test:jetbrains-rider", Shortcut = "Ctrl+Alt+R" }] } });

        f.ViewModel.Query = "rider";

        var row = f.ViewModel.Results[0];
        Assert.IsTrue(row.AccessoryIsShortcut);
        Assert.AreEqual(OperatingSystem.IsMacOS() ? "⌃ ⌥ R" : "Ctrl Alt R", row.Accessory);
    }

    [TestMethod]
    public async Task OpenApplication_ActivatesRunningApps_UnlessConfiguredOtherwise()
    {
        using var f = new LauncherFixture();
        f.Activation.Running.Add("test:firefox");
        f.ViewModel.Query = "firefox";

        await f.ViewModel.ExecuteSelectedAsync();
        Assert.HasCount(1, f.Activation.Activated);
        Assert.IsEmpty(f.Launcher.Launches);

        await f.Settings.UpdateAsync(s => s with { General = s.General with { ActivationMode = ActivationMode.LaunchNew } });
        f.ViewModel.Query = "firefox ";
        await f.ViewModel.ExecuteSelectedAsync();
        Assert.HasCount(1, f.Launcher.Launches);
        CollectionAssert.DoesNotContain(f.ViewModel.GetActions(f.ViewModel.SelectedRow!.Item).Select(a => a.Id).ToList(), ActionIds.OpenNewInstance);
    }
}
