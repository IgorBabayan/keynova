using Keynova.Application.Settings;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Settings;

[TestClass]
public sealed class SettingsViewModelTests
{
    /// <summary>"Win", "Space" on Windows; "Super", "Space" on Linux.</summary>
    private static string[] DefaultLauncherKeys =>
        Keynova.Presentation.ViewModels.KeyCaps.From(Shortcut.Parse("Meta+Space").ToDisplayParts(Shortcut.CurrentPlatform)).ToArray();

    [TestMethod]
    public void Navigation_ShowsOneSectionAtATime()
    {
        using var f = new SettingsFixture();
        var vm = f.ViewModel;

        Assert.IsTrue(vm.IsGeneral);
        vm.Navigate(SettingsSection.Shortcuts);

        Assert.IsTrue(vm.IsShortcuts);
        Assert.IsFalse(vm.IsGeneral);
        CollectionAssert.AreEqual(
            new[] { "General", "Appearance", "Shortcuts", "Applications", "Extensions", "Advanced", "About" },
            vm.Sections.Select(s => s.Title).ToArray());
    }

    [TestMethod]
    public void GeneralToggles_ApplyImmediately()
    {
        using var f = new SettingsFixture();
        var vm = f.ViewModel;

        vm.StartHidden = true;
        vm.ShowTrayIcon = false;
        vm.HideOnFocusLoss = false;
        vm.HideAfterExecute = false;
        vm.ClearSearchOnOpen = false;
        vm.SelectedActivationMode = vm.ActivationModes.Single(m => m.Value == ActivationMode.LaunchNew);

        var general = f.Settings.Current.General;
        Assert.IsTrue(general.StartHidden);
        Assert.IsFalse(general.ShowTrayIcon);
        Assert.IsFalse(general.HideOnFocusLoss);
        Assert.IsFalse(general.HideAfterExecute);
        Assert.IsFalse(general.ClearSearchOnOpen);
        Assert.AreEqual(ActivationMode.LaunchNew, general.ActivationMode);
    }

    [TestMethod]
    public void AppearanceChoices_ApplyImmediately()
    {
        using var f = new SettingsFixture();
        var vm = f.ViewModel;

        vm.SelectedTheme = vm.Themes.Single(t => t.Value == ThemeMode.Light);
        vm.SelectedPosition = vm.Positions.Single(p => p.Value == LauncherPosition.ScreenCenter);
        vm.EnableBlur = true;
        vm.EnableAnimations = false;
        vm.AlwaysOnTop = false;

        var appearance = f.Settings.Current.Appearance;
        Assert.AreEqual(ThemeMode.Light, appearance.Theme);
        Assert.AreEqual(LauncherPosition.ScreenCenter, appearance.Position);
        Assert.IsFalse(vm.IsTopCenter, "the top offset only applies to the top-center position");
        Assert.IsTrue(appearance.EnableBlur);
        Assert.IsFalse(appearance.EnableAnimations);
        Assert.IsFalse(appearance.AlwaysOnTop);
    }

    [TestMethod]
    public void Animations_FollowTheMotionSettings()
    {
        using var f = new SettingsFixture();
        var vm = f.ViewModel;
        var notified = new List<string?>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        Assert.IsTrue(vm.AnimationsEnabled);
        vm.EnableAnimations = false;

        Assert.IsFalse(vm.AnimationsEnabled);
        Assert.IsTrue(notified.Any(n => string.IsNullOrEmpty(n) || n == nameof(SettingsViewModel.AnimationsEnabled)), "the sidebar learns that motion changed");
    }

    [TestMethod]
    public void Animations_RespectTheSystemsReducedMotion()
    {
        using var f = new SettingsFixture();
        using var vm = new SettingsViewModel(f.Settings, f.AutoStart, f.Catalog, new Keynova.Application.Catalog.CatalogRefresher(),
            f.AppShortcuts, f.LauncherHotkey, new Keynova.Platform.Abstractions.Fallback.FallbackCapabilityService(),
            new FakeDirectories(f.Root), new Keynova.UnitTests.Presentation.ImmediateUiDispatcher(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SettingsViewModel>.Instance,
            systemPreferences: new ReducedMotion());

        Assert.IsFalse(vm.AnimationsEnabled, "reduced motion in the system stills Settings too");

        vm.FollowSystemMotion = false;

        Assert.IsTrue(vm.AnimationsEnabled);
    }

    private sealed class ReducedMotion : ISystemPreferences
    {
        public bool PrefersReducedMotion => true;
    }

    [TestMethod]
    public void Sliders_AreWrittenOnceTheUserPauses()
    {
        using var f = new SettingsFixture();
        var vm = f.ViewModel;
        var writes = 0;
        f.Settings.Changed += (_, _) => writes++;

        for (var width = 700; width <= 900; width += 10)
        {
            vm.WindowWidth = width;
        }

        vm.MaxWindowHeight = 600;
        vm.VerticalOffsetPercent = 25;
        vm.OpacityPercent = 90;
        Assert.AreEqual(760, f.Settings.Current.Appearance.WindowWidth, "nothing is written while dragging");

        vm.FlushSliders();

        Assert.AreEqual(1, writes);
        var appearance = f.Settings.Current.Appearance;
        Assert.AreEqual(900, appearance.WindowWidth);
        Assert.AreEqual(600, appearance.MaxWindowHeight);
        Assert.AreEqual(0.25, appearance.VerticalOffset, 1e-9);
        Assert.AreEqual(0.9, appearance.Opacity, 1e-9);
    }

    [TestMethod]
    public async Task Sliders_FlushAutomaticallyAfterTheDelay()
    {
        var previous = SettingsViewModel.SliderDelay;
        SettingsViewModel.SliderDelay = TimeSpan.FromMilliseconds(20);
        try
        {
            using var f = new SettingsFixture();
            f.ViewModel.WindowWidth = 820;

            for (var i = 0; i < 100 && f.Settings.Current.Appearance.WindowWidth != 820; i++)
            {
                await Task.Delay(10);
            }

            Assert.AreEqual(820, f.Settings.Current.Appearance.WindowWidth);
        }
        finally
        {
            SettingsViewModel.SliderDelay = previous;
        }
    }

    [TestMethod]
    public void ClosingTheWindow_KeepsTheLastSliderValue()
    {
        var f = new SettingsFixture();
        f.ViewModel.OpacityPercent = 80;

        f.Dispose();

        Assert.AreEqual(0.8, f.Settings.Current.Appearance.Opacity, 1e-9);
    }

    [TestMethod]
    public async Task ChangesMadeElsewhere_ShowUpImmediately()
    {
        using var f = new SettingsFixture();
        var changed = new List<string?>();
        f.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await f.Settings.UpdateAsync(s => s with
        {
            General = s.General with { StartHidden = true },
            Appearance = s.Appearance with { WindowWidth = 1000 },
            Favorites = ["app:test:firefox"],
        });

        Assert.IsTrue(f.ViewModel.StartHidden);
        Assert.AreEqual(1000, f.ViewModel.WindowWidth);
        Assert.AreEqual("Firefox", f.ViewModel.Favorites.Single().Title);
        CollectionAssert.Contains(changed, string.Empty);
    }

    [TestMethod]
    public void LaunchAtLogin_ReflectsAndChangesTheOsRegistration()
    {
        using var f = new SettingsFixture();
        f.AutoStart.Enabled = true;
        Assert.IsTrue(f.ViewModel.LaunchAtLogin);

        f.ViewModel.LaunchAtLogin = false;

        Assert.IsFalse(f.AutoStart.Enabled);
        StringAssert.Contains(f.ViewModel.StatusMessage, "no longer start");
    }

    [TestMethod]
    public void LaunchAtLogin_FailuresAreShown()
    {
        using var f = new SettingsFixture();
        f.AutoStart.Failure = new UnauthorizedAccessException("Registry is locked");

        f.ViewModel.LaunchAtLogin = true;

        Assert.IsTrue(f.ViewModel.StatusIsError);
        StringAssert.Contains(f.ViewModel.StatusMessage, "Registry is locked");
        Assert.IsFalse(f.ViewModel.LaunchAtLogin);
    }

    [TestMethod]
    public void LaunchAtLogin_IsDisabledWhereUnsupported()
    {
        using var f = new SettingsFixture();
        f.AutoStart.IsSupported = false;

        f.ViewModel.LaunchAtLogin = true;

        Assert.IsFalse(f.ViewModel.LaunchAtLoginSupported);
        Assert.IsFalse(f.AutoStart.Enabled);
        StringAssert.Contains(f.ViewModel.LaunchAtLoginDetail, "Not available");
    }

    [TestMethod]
    public void ApplicationsMenu_ReflectsAndChangesTheEntry()
    {
        using var f = new SettingsFixture();
        Assert.IsTrue(f.ViewModel.ApplicationMenuSupported);
        Assert.IsFalse(f.ViewModel.ShowInApplicationsMenu);

        f.ViewModel.ShowInApplicationsMenu = true;

        Assert.IsTrue(f.ApplicationMenu.Enabled);
        Assert.IsTrue(f.ViewModel.ShowInApplicationsMenu);
        StringAssert.Contains(f.ViewModel.StatusMessage, "now in your applications menu");

        f.ViewModel.ShowInApplicationsMenu = false;

        Assert.IsFalse(f.ApplicationMenu.Enabled);
        StringAssert.Contains(f.ViewModel.StatusMessage, "removed");
    }

    [TestMethod]
    public void ApplicationsMenu_FailuresAreShown()
    {
        using var f = new SettingsFixture();
        f.ApplicationMenu.Failure = new UnauthorizedAccessException("~/.local/share is read-only");

        f.ViewModel.ShowInApplicationsMenu = true;

        Assert.IsTrue(f.ViewModel.StatusIsError);
        StringAssert.Contains(f.ViewModel.StatusMessage, "read-only");
        Assert.IsFalse(f.ViewModel.ShowInApplicationsMenu);
    }

    [TestMethod]
    public void ApplicationsMenu_IsHiddenWithoutTheService()
    {
        using var f = new SettingsFixture();
        f.ApplicationMenu.IsSupported = false;

        f.ViewModel.ShowInApplicationsMenu = true;

        Assert.IsFalse(f.ViewModel.ApplicationMenuSupported);
        Assert.IsFalse(f.ApplicationMenu.Enabled);
        Assert.IsFalse(new Keynova.Platform.Abstractions.Fallback.FallbackApplicationMenuService().IsSupported, "only Linux offers it");
    }

    [TestMethod]
    public async Task AdminShortcuts_InstallsTheHelperAndRemembersIt()
    {
        using var f = new SettingsFixture();
        Assert.IsTrue(f.ViewModel.AdminShortcutsSupported);
        Assert.IsFalse(f.ViewModel.AdminShortcuts);

        await f.ViewModel.SetAdminShortcutsAsync(true);

        CollectionAssert.AreEqual(new[] { true }, f.AdminShortcuts.Requests);
        Assert.IsTrue(f.Settings.Current.General.AdminShortcuts);
        Assert.IsTrue(f.ViewModel.AdminShortcuts);
        Assert.IsFalse(f.ViewModel.AdminShortcutsBusy);
        StringAssert.Contains(f.ViewModel.StatusMessage, "administrator");

        await f.ViewModel.SetAdminShortcutsAsync(false);

        CollectionAssert.AreEqual(new[] { true, false }, f.AdminShortcuts.Requests);
        Assert.IsFalse(f.Settings.Current.General.AdminShortcuts);
    }

    [TestMethod]
    public async Task AdminShortcuts_DeclinedPermissionChangesNothing()
    {
        using var f = new SettingsFixture();
        f.AdminShortcuts.Result = LaunchResult.Cancelled;

        await f.ViewModel.SetAdminShortcutsAsync(true);

        Assert.IsFalse(f.Settings.Current.General.AdminShortcuts);
        Assert.IsFalse(f.ViewModel.AdminShortcuts);
        Assert.IsFalse(f.ViewModel.StatusIsError);
        StringAssert.Contains(f.ViewModel.StatusMessage, "Nothing was changed");
    }

    [TestMethod]
    public async Task AdminShortcuts_FailuresAreShown()
    {
        using var f = new SettingsFixture();
        f.AdminShortcuts.Result = LaunchResult.Failed("Task Scheduler could not register the helper (error 1).");

        await f.ViewModel.SetAdminShortcutsAsync(true);

        Assert.IsFalse(f.Settings.Current.General.AdminShortcuts);
        Assert.IsTrue(f.ViewModel.StatusIsError);
        StringAssert.Contains(f.ViewModel.StatusMessage, "Task Scheduler");
    }

    [TestMethod]
    public void AdminShortcuts_IsHiddenWhereUnsupported()
    {
        using var f = new SettingsFixture();
        f.AdminShortcuts.IsSupported = false;

        f.ViewModel.AdminShortcuts = true;

        Assert.IsFalse(f.ViewModel.AdminShortcutsSupported);
        Assert.IsFalse(f.ViewModel.AdminShortcuts);
        Assert.IsEmpty(f.AdminShortcuts.Requests);
    }

    [TestMethod]
    public async Task LauncherShortcut_RecordsAndRegisters()
    {
        using var f = new SettingsFixture();
        var editor = f.ViewModel.LauncherShortcut;

        editor.Begin();
        Assert.AreSame(editor, f.ViewModel.ActiveRecorder);
        Assert.AreEqual(1, f.RecordingStarts);

        await editor.RecordAsync(ShortcutModifiers.Control | ShortcutModifiers.Shift, "Space");

        Assert.IsFalse(editor.IsRecording);
        Assert.AreEqual(1, f.RecordingEnds);
        Assert.AreEqual("Ctrl+Shift+Space", f.Settings.Current.Shortcuts.LauncherShortcut);
        Assert.AreEqual(Shortcut.Parse("Ctrl+Shift+Space"), f.Hotkeys.Registrations.Last().Shortcut);
        Assert.AreEqual("Registered", f.ViewModel.LauncherShortcutStatus);
    }

    [TestMethod]
    public async Task LauncherShortcut_RefusedByTheOs_IsRolledBack()
    {
        using var f = new SettingsFixture();
        f.Hotkeys.NextStatus = HotkeyRegistrationStatus.Conflict;
        var editor = f.ViewModel.LauncherShortcut;

        editor.Begin();
        await editor.RecordAsync(ShortcutModifiers.Control, "Space");

        Assert.AreEqual("Meta+Space", f.Settings.Current.Shortcuts.LauncherShortcut);
        Assert.IsTrue(editor.HasError);
        CollectionAssert.AreEqual(DefaultLauncherKeys, editor.Keys.ToArray());
    }

    [TestMethod]
    public async Task LauncherShortcut_SameErrorAsTheStatus_IsShownOnce()
    {
        using var f = new SettingsFixture();
        f.Hotkeys.NextStatus = HotkeyRegistrationStatus.Conflict;
        var editor = f.ViewModel.LauncherShortcut;

        editor.Begin();
        await editor.RecordAsync(ShortcutModifiers.Control, "Space");

        Assert.AreEqual(editor.Error, f.ViewModel.LauncherShortcutStatus, "the restored shortcut failed the same way");
        Assert.IsNull(f.ViewModel.LauncherShortcutError);
        Assert.IsFalse(f.ViewModel.HasLauncherShortcutError);
    }

    [TestMethod]
    public async Task LauncherShortcut_WhereTheDesktopOwnsShortcuts_IsKept()
    {
        using var f = new SettingsFixture();
        f.Hotkeys.NextStatus = HotkeyRegistrationStatus.Unsupported;
        var editor = f.ViewModel.LauncherShortcut;

        editor.Begin();
        await editor.RecordAsync(ShortcutModifiers.Control | ShortcutModifiers.Meta, "Space");

        Assert.AreEqual("Ctrl+Meta+Space", f.Settings.Current.Shortcuts.LauncherShortcut, "bound in the desktop's settings instead");
        Assert.IsFalse(editor.HasError);
        Assert.IsFalse(f.ViewModel.HasLauncherShortcutError);
        Assert.IsFalse(f.ViewModel.LauncherShortcutHasProblem, "guidance, not an error");
        Assert.AreEqual("Already in use.", f.ViewModel.LauncherShortcutStatus);
    }

    [TestMethod]
    public async Task ShortcutFields_RejectInvalidAndTakenCombinations()
    {
        using var f = new SettingsFixture();
        await f.Settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = [new ApplicationShortcut { ApplicationId = "test:firefox", Shortcut = "Ctrl+Alt+F" }] } });
        var editor = f.ViewModel.LauncherShortcut;
        editor.Begin();

        await editor.RecordAsync(ShortcutModifiers.None, "A");
        StringAssert.Contains(editor.Error, "Add Ctrl");
        Assert.IsTrue(editor.IsRecording, "keeps recording after an invalid combination");

        await editor.RecordAsync(ShortcutModifiers.Control | ShortcutModifiers.Alt, "F");
        Assert.AreEqual("Already used by Firefox.", editor.Error);

        editor.Cancel();
        Assert.IsFalse(editor.IsRecording);
        Assert.AreEqual(1, f.RecordingEnds);
        CollectionAssert.AreEqual(DefaultLauncherKeys, editor.Keys.ToArray());
    }

    [TestMethod]
    public void OnlyOneField_RecordsAtATime()
    {
        using var f = new SettingsFixture();
        f.ViewModel.AddApplicationShortcut(f.ViewModel.AssignableApplications.First());
        var appEditor = f.ViewModel.ApplicationShortcuts.Single().Editor;
        Assert.IsTrue(appEditor.IsRecording);

        f.ViewModel.LauncherShortcut.Begin();

        Assert.IsTrue(f.ViewModel.LauncherShortcut.IsRecording);
        Assert.IsEmpty(f.ViewModel.ApplicationShortcuts, "the unsaved row was cancelled and dropped");
    }

    [TestMethod]
    public async Task ApplicationShortcuts_AreListedWithStatus()
    {
        using var f = new SettingsFixture();
        await f.Settings.UpdateAsync(s => s with
        {
            Shortcuts = s.Shortcuts with
            {
                Applications =
                [
                    new ApplicationShortcut { ApplicationId = "test:jetbrains-rider", Shortcut = "Ctrl+Alt+R" },
                    new ApplicationShortcut { ApplicationId = "test:terminal", Shortcut = "Ctrl+Alt+T", Enabled = false },
                ],
            },
        });

        var rows = f.ViewModel.ApplicationShortcuts;

        Assert.HasCount(2, rows);
        Assert.AreEqual("JetBrains Rider", rows[0].Name);
        Assert.AreEqual("Registered", rows[0].Status);
        Assert.AreEqual("Disabled", rows[1].Status);
        Assert.IsFalse(rows[1].HasProblem);
    }

    [TestMethod]
    public async Task AddingAShortcut_RecordsThenSaves()
    {
        using var f = new SettingsFixture();
        var rider = f.ViewModel.AssignableApplications.Single(a => a.Name == "JetBrains Rider");

        f.ViewModel.AddApplicationShortcut(rider);
        var row = f.ViewModel.ApplicationShortcuts.Single();
        Assert.IsFalse(row.IsSaved);
        Assert.IsTrue(row.Editor.IsRecording);

        await row.Editor.RecordAsync(ShortcutModifiers.Control | ShortcutModifiers.Alt, "R");

        var entry = f.Settings.Current.Shortcuts.Applications.Single();
        Assert.AreEqual(("test:jetbrains-rider", "Ctrl+Alt+R", true, true), (entry.ApplicationId, entry.Shortcut, entry.Enabled, entry.ActivateExisting));
        Assert.IsTrue(f.ViewModel.ApplicationShortcuts.Single().IsSaved);
        StringAssert.Contains(f.ViewModel.StatusMessage, "now opens JetBrains Rider");
    }

    [TestMethod]
    public void CancellingANewShortcut_RemovesTheRow()
    {
        using var f = new SettingsFixture();
        f.ViewModel.AddApplicationShortcut(f.ViewModel.AssignableApplications.First());

        f.ViewModel.ActiveRecorder!.Cancel();

        Assert.IsEmpty(f.ViewModel.ApplicationShortcuts);
        Assert.IsEmpty(f.Settings.Current.Shortcuts.Applications);
    }

    [TestMethod]
    public async Task LaunchOptions_AreSavedPerApplication()
    {
        using var f = new SettingsFixture();
        await f.Settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = [new ApplicationShortcut { ApplicationId = "test:terminal", Shortcut = "Ctrl+Alt+T" }] } });
        var row = f.ViewModel.ApplicationShortcuts.Single();

        row.ActivateExisting = false;
        row.RunAsAdministrator = true;
        row.Arguments = "  -p PowerShell  ";
        row.Enabled = false;

        var entry = f.Settings.Current.Shortcuts.Applications.Single();
        Assert.IsFalse(entry.ActivateExisting);
        Assert.IsTrue(entry.RunAsAdministrator);
        Assert.AreEqual("-p PowerShell", entry.Arguments);
        Assert.IsFalse(entry.Enabled);

        f.ViewModel.ApplicationShortcuts.Single().Arguments = " ";
        Assert.IsNull(f.Settings.Current.Shortcuts.Applications.Single().Arguments);
    }

    [TestMethod]
    public async Task RemovingAShortcut_ReleasesIt()
    {
        using var f = new SettingsFixture();
        await f.Settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = [new ApplicationShortcut { ApplicationId = "test:terminal", Shortcut = "Ctrl+Alt+T" }] } });

        f.ViewModel.RemoveApplicationShortcutCommand.Execute(f.ViewModel.ApplicationShortcuts.Single());

        Assert.IsEmpty(f.Settings.Current.Shortcuts.Applications);
        Assert.IsEmpty(f.ViewModel.ApplicationShortcuts);
        CollectionAssert.Contains(f.Hotkeys.Unregistrations, "app-shortcut:test:terminal");
    }

    [TestMethod]
    public async Task Favorites_CanBeReorderedAndRemoved()
    {
        using var f = new SettingsFixture();
        await f.Settings.UpdateAsync(s => s with { Favorites = ["app:test:firefox", "app:test:terminal", "app:test:discord"] });
        var vm = f.ViewModel;

        vm.MoveFavoriteDownCommand.Execute(vm.Favorites[0]);
        CollectionAssert.AreEqual(new[] { "app:test:terminal", "app:test:firefox", "app:test:discord" }, f.Settings.Current.Favorites.ToArray());

        vm.MoveFavoriteUpCommand.Execute(vm.Favorites[0]);
        CollectionAssert.AreEqual(new[] { "app:test:terminal", "app:test:firefox", "app:test:discord" }, f.Settings.Current.Favorites.ToArray(), "the first item cannot move up");

        vm.RemoveFavoriteCommand.Execute(vm.Favorites[2]);
        CollectionAssert.AreEqual(new[] { "Terminal", "Firefox" }, vm.Favorites.Select(r => r.Title).ToArray());
    }

    [TestMethod]
    public async Task AdditionalFolders_AreAddedRemovedAndIndexed()
    {
        using var f = new SettingsFixture();
        f.Shell.FolderToPick = @"D:\Portable";
        var callsBefore = f.Discovery.Calls;

        await f.ViewModel.AddDirectoryCommand.ExecuteAsync(null);
        await f.ViewModel.AddDirectoryCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { @"D:\Portable" }, f.ViewModel.AdditionalDirectories.ToArray());
        CollectionAssert.AreEqual(new[] { @"D:\Portable" }, f.Discovery.LastDirectories!.ToArray());
        StringAssert.Contains(f.ViewModel.StatusMessage, "already in the list");

        await f.ViewModel.RemoveDirectoryCommand.ExecuteAsync(@"D:\Portable");
        Assert.IsEmpty(f.Settings.Current.AdditionalApplicationDirectories);
        Assert.AreEqual(callsBefore + 2, f.Discovery.Calls);
    }

    [TestMethod]
    public async Task RebuildIndex_ReportsTheResult()
    {
        using var f = new SettingsFixture(index: false);
        Assert.AreEqual("Indexing…", f.ViewModel.IndexStatus);

        await f.ViewModel.RebuildIndexCommand.ExecuteAsync(null);

        Assert.AreEqual($"{f.Discovery.Apps.Count} applications indexed", f.ViewModel.IndexStatus);
        Assert.IsFalse(f.ViewModel.IsIndexing);
    }

    [TestMethod]
    public async Task ExportAndImport_RoundTripTheSettings()
    {
        using var f = new SettingsFixture();
        var file = Path.Combine(f.Root, "backup.json");
        f.Shell.SavePath = file;
        await f.Settings.UpdateAsync(s => s with { Favorites = ["app:test:firefox"], Appearance = s.Appearance with { Theme = ThemeMode.Light } });

        await f.ViewModel.ExportCommand.ExecuteAsync(null);
        await f.Settings.UpdateAsync(_ => new KeynovaSettings());
        f.Shell.OpenPath = file;
        await f.ViewModel.ImportCommand.ExecuteAsync(null);

        Assert.AreEqual(ThemeMode.Light, f.Settings.Current.Appearance.Theme);
        CollectionAssert.AreEqual(new[] { "app:test:firefox" }, f.Settings.Current.Favorites.ToArray());
        Assert.AreEqual("Settings imported.", f.ViewModel.StatusMessage);
    }

    [TestMethod]
    public async Task InvalidImports_ChangeNothing()
    {
        using var f = new SettingsFixture();
        await f.Settings.UpdateAsync(s => s with { Favorites = ["app:test:firefox"] });

        Assert.IsFalse(await f.ViewModel.ImportJsonAsync("{ not settings"));

        Assert.IsTrue(f.ViewModel.StatusIsError);
        CollectionAssert.AreEqual(new[] { "app:test:firefox" }, f.Settings.Current.Favorites.ToArray());
    }

    [TestMethod]
    public async Task Reset_RequiresConfirmation()
    {
        using var f = new SettingsFixture();
        await f.Settings.UpdateAsync(s => s with { Favorites = ["app:test:firefox"] });

        f.ViewModel.BeginResetCommand.Execute(null);
        Assert.IsTrue(f.ViewModel.IsConfirmingReset);
        f.ViewModel.CancelResetCommand.Execute(null);
        Assert.HasCount(1, f.Settings.Current.Favorites);

        f.ViewModel.BeginResetCommand.Execute(null);
        await f.ViewModel.ConfirmResetCommand.ExecuteAsync(null);

        Assert.IsEmpty(f.Settings.Current.Favorites);
        Assert.IsFalse(f.ViewModel.IsConfirmingReset);
    }

    [TestMethod]
    public async Task FoldersAndLinks_OpenThroughTheShell()
    {
        using var f = new SettingsFixture();

        await f.ViewModel.OpenLogFolderCommand.ExecuteAsync(null);
        await f.ViewModel.OpenSettingsFolderCommand.ExecuteAsync(null);
        await f.ViewModel.OpenRepositoryCommand.ExecuteAsync(null);
        await f.ViewModel.OpenLicenseCommand.ExecuteAsync(null);
        await f.ViewModel.OpenThirdPartyNoticesCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { Path.Combine(f.Root, "logs"), Path.Combine(f.Root, "config") }, f.Shell.OpenedFolders);
        Assert.IsTrue(Directory.Exists(Path.Combine(f.Root, "logs")), "missing folders are created before opening");
        CollectionAssert.AreEqual(
            new[]
            {
                "https://github.com/IgorBabayan/keynova",
                "https://github.com/IgorBabayan/keynova/blob/development/LICENSE",
                "https://github.com/IgorBabayan/keynova/blob/development/THIRD-PARTY-NOTICES.txt",
            },
            f.Shell.OpenedUris.Select(u => u.ToString()).ToArray());
    }

    [TestMethod]
    public async Task Diagnostics_ListEveryShortcutAndCapability()
    {
        using var f = new SettingsFixture();
        await f.Settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = [new ApplicationShortcut { ApplicationId = "test:terminal", Shortcut = "Ctrl+Alt+T" }] } });

        var rows = f.ViewModel.ShortcutDiagnostics;

        Assert.AreEqual("Open Keynova", rows[0].Name);
        Assert.IsTrue(rows[0].IsRegistered);
        Assert.AreEqual(("Terminal", "Registered"), (rows[1].Name, rows[1].Status));
        Assert.IsNotEmpty(f.ViewModel.Capabilities);
        Assert.IsTrue(f.ViewModel.Capabilities.Any(c => c.Status == "Not implemented yet"));
    }

    [TestMethod]
    public void About_ShowsVersionAndRuntime()
    {
        using var f = new SettingsFixture();

        Assert.IsFalse(string.IsNullOrWhiteSpace(f.ViewModel.Version));
        StringAssert.Contains(f.ViewModel.Runtime, ".NET");
        StringAssert.Contains(f.ViewModel.Runtime, "Avalonia");
    }

    [TestMethod]
    public void Dispose_StopsRecordingSoShortcutsComeBack()
    {
        var f = new SettingsFixture();
        f.ViewModel.LauncherShortcut.Begin();

        f.Dispose();

        Assert.AreEqual(1, f.RecordingEnds);
    }
}

[TestClass]
public sealed class SettingsStorageTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly SettingsFixture _base = new();

        public Fixture()
        {
            Command = new FakeCommand("test.cmd", "Test Command", "refresh");
            ViewModel = new SettingsViewModel(_base.Settings, _base.AutoStart, _base.Catalog, new Keynova.Application.Catalog.CatalogRefresher(),
                _base.AppShortcuts, _base.LauncherHotkey, new Keynova.Platform.Abstractions.Fallback.FallbackCapabilityService(),
                new FakeDirectories(_base.Root), new Keynova.UnitTests.Presentation.ImmediateUiDispatcher(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SettingsViewModel>.Instance,
                new Keynova.Application.Commands.CommandRegistry([Command]), Usage, Aliases);
        }

        public FakeCommand Command { get; }

        public Keynova.Application.Storage.InMemoryUsageStore Usage { get; } = new();

        public Keynova.Application.Storage.InMemoryAliasStore Aliases { get; } = new();

        public InMemorySettingsService Settings => _base.Settings;

        public SettingsViewModel ViewModel { get; }

        public void Dispose()
        {
            ViewModel.Dispose();
            _base.Dispose();
        }
    }

    [TestMethod]
    public void UsageTracking_CanBeTurnedOffAndHistoryCleared()
    {
        using var f = new Fixture();
        f.Usage.Record("app:test:firefox", DateTimeOffset.UtcNow);
        Assert.AreEqual("1 application or command remembered.", f.ViewModel.UsageSummary);

        f.ViewModel.TrackUsage = false;
        f.ViewModel.ClearUsageHistoryCommand.Execute(null);

        Assert.IsFalse(f.Settings.Current.General.TrackUsage);
        Assert.IsEmpty(f.Usage.Snapshot);
        Assert.AreEqual("Nothing remembered yet.", f.ViewModel.UsageSummary);
        Assert.IsFalse(f.ViewModel.HasUsage);
    }

    [TestMethod]
    public async Task Aliases_AreListedAndRemovable()
    {
        using var f = new Fixture();
        await f.Aliases.SetAsync("app:test:firefox", "ff");

        var row = f.ViewModel.AliasRows.Single();
        Assert.AreEqual(("Firefox", "ff"), (row.Title, row.Alias));

        await f.ViewModel.RemoveAliasCommand.ExecuteAsync(row);

        Assert.IsEmpty(f.Aliases.Snapshot);
        Assert.IsFalse(f.ViewModel.HasAliases);
    }

    [TestMethod]
    public void Commands_CanBeTurnedOffAndOn()
    {
        using var f = new Fixture();
        var row = f.ViewModel.Commands.Single();
        Assert.IsTrue(row.Enabled);
        Assert.AreEqual("keynova --command test.cmd", row.CommandLine);

        row.Enabled = false;
        CollectionAssert.AreEqual(new[] { "test.cmd" }, f.Settings.Current.DisabledCommands.ToArray());

        row.Enabled = true;
        Assert.IsEmpty(f.Settings.Current.DisabledCommands);
    }

    [TestMethod]
    public async Task CommandToggles_FollowChangesMadeElsewhere()
    {
        using var f = new Fixture();

        await f.Settings.UpdateAsync(s => s with { DisabledCommands = ["test.cmd"] });

        Assert.IsFalse(f.ViewModel.Commands.Single().Enabled);
    }
}
