using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Settings;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Shortcuts;

[TestClass]
public sealed class ApplicationShortcutManagerTests
{
    private readonly FakeHotkeyService _hotkeys = new();
    private readonly InMemorySettingsService _settings = new();
    private readonly FakeLauncher _launcher = new();
    private readonly FakeActivation _activation = new();
    private readonly FakeDiscoveryService _discovery = new();
    private ApplicationCatalog _catalog = null!;
    private ApplicationShortcutManager _manager = null!;

    [TestInitialize]
    public void Setup()
    {
        _catalog = new ApplicationCatalog(_discovery, new CommandRegistry([]), _settings, new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance);
        _manager = new ApplicationShortcutManager(_hotkeys, _settings, _catalog, TestOpeners.Create(_launcher, _activation), NullLogger<ApplicationShortcutManager>.Instance);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _manager.Dispose();
        _catalog.Dispose();
    }

    private Task Assign(params ApplicationShortcut[] shortcuts) =>
        _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = shortcuts } });

    private static ApplicationShortcut Entry(string appId, string shortcut, bool enabled = true) =>
        new() { ApplicationId = appId, Shortcut = shortcut, Enabled = enabled };

    private static string HotkeyId(string appId) => ApplicationShortcutManager.HotkeyIdPrefix + appId;

    [TestMethod]
    public async Task EnabledShortcuts_AreRegisteredOnStart()
    {
        await Assign(Entry("test:jetbrains-rider", "Ctrl+Alt+R"), Entry("test:firefox", "Ctrl+Alt+F", enabled: false));

        _manager.Start();

        Assert.AreEqual((HotkeyId("test:jetbrains-rider"), Shortcut.Parse("Ctrl+Alt+R")), _hotkeys.Registrations.Single());
        Assert.IsTrue(_manager.StatusFor("test:jetbrains-rider")!.IsRegistered);
        Assert.IsNull(_manager.StatusFor("test:firefox"));
    }

    [TestMethod]
    public async Task ChangedShortcuts_AreReRegisteredAndRemovedOnesReleased()
    {
        _manager.Start();
        await Assign(Entry("test:terminal", "Ctrl+Alt+T"), Entry("test:discord", "Ctrl+Alt+D"));

        await Assign(Entry("test:terminal", "Ctrl+Alt+Y"));

        CollectionAssert.Contains(_hotkeys.Unregistrations, HotkeyId("test:terminal"));
        CollectionAssert.Contains(_hotkeys.Unregistrations, HotkeyId("test:discord"));
        Assert.AreEqual(Shortcut.Parse("Ctrl+Alt+Y"), _hotkeys.Registrations.Last().Shortcut);
        Assert.IsNull(_manager.StatusFor("test:discord"));
    }

    [TestMethod]
    public async Task ChangingOnlyLaunchOptions_KeepsTheRegistration()
    {
        _manager.Start();
        await Assign(Entry("test:terminal", "Ctrl+Alt+T"));

        await Assign(Entry("test:terminal", "Ctrl+Alt+T") with { RunAsAdministrator = true });

        Assert.HasCount(1, _hotkeys.Registrations);
        Assert.IsEmpty(_hotkeys.Unregistrations);
    }

    [TestMethod]
    public async Task InvalidAndConflictingShortcuts_HaveAStatus()
    {
        _manager.Start();
        await Assign(Entry("test:terminal", "T"));
        Assert.AreEqual(HotkeyRegistrationStatus.Invalid, _manager.StatusFor("test:terminal")!.Status);

        _hotkeys.NextStatus = HotkeyRegistrationStatus.Conflict;
        await Assign(Entry("test:discord", "Ctrl+Alt+D"));
        Assert.AreEqual(HotkeyRegistrationStatus.Conflict, _manager.StatusFor("test:discord")!.Status);
    }

    [TestMethod]
    public async Task Pressing_ActivatesTheRunningApplication()
    {
        await _catalog.RefreshAsync();
        _activation.Running.Add("test:jetbrains-rider");
        await Assign(Entry("test:jetbrains-rider", "Ctrl+Alt+R"));
        _manager.Start();

        _hotkeys.Press(HotkeyId("test:jetbrains-rider"));
        await WaitUntil(() => _activation.Activated.Count == 1);

        Assert.IsEmpty(_launcher.Launches);
    }

    [TestMethod]
    public async Task Pressing_LaunchesWithTheConfiguredOptions()
    {
        await _catalog.RefreshAsync();
        await Assign(Entry("test:terminal", "Ctrl+Alt+T") with { RunAsAdministrator = true, Arguments = "-p PowerShell" });
        _manager.Start();

        await _manager.TriggerAsync("test:terminal");

        var (entry, elevated) = _launcher.Launches.Single();
        Assert.IsTrue(elevated);
        Assert.AreEqual("-p PowerShell", entry.Arguments);
        Assert.AreEqual(@"C:\Apps\wt.exe", entry.LaunchTarget);
    }

    [TestMethod]
    public async Task NewInstanceMode_NeverActivates()
    {
        await _catalog.RefreshAsync();
        _activation.Running.Add("test:terminal");
        await Assign(Entry("test:terminal", "Ctrl+Alt+T") with { ActivateExisting = false });

        await _manager.TriggerAsync("test:terminal");

        Assert.IsEmpty(_activation.Activated);
        Assert.HasCount(1, _launcher.Launches);
    }

    [TestMethod]
    public async Task UninstalledApplications_AreReported()
    {
        await _catalog.RefreshAsync();
        await Assign(Entry("test:gone", "Ctrl+Alt+G"));
        string? reported = null;
        _manager.OpenFailed += (_, message) => reported = message;

        await _manager.TriggerAsync("test:gone");

        StringAssert.Contains(reported, "no longer installed");
        Assert.IsEmpty(_launcher.Launches);
    }

    [TestMethod]
    public async Task LaunchFailures_AreReported()
    {
        await _catalog.RefreshAsync();
        _launcher.NextResult = LaunchResult.Failed("Access denied");
        await Assign(Entry("test:discord", "Ctrl+Alt+D"));
        string? reported = null;
        _manager.OpenFailed += (_, message) => reported = message;

        await _manager.TriggerAsync("test:discord");

        Assert.AreEqual("Access denied", reported);
    }

    [TestMethod]
    public async Task PressingBeforeTheFirstIndex_WaitsForIt()
    {
        await Assign(Entry("test:discord", "Ctrl+Alt+D"));
        var pending = _manager.TriggerAsync("test:discord");

        await _catalog.RefreshAsync();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.HasCount(1, _launcher.Launches);
    }

    [TestMethod]
    public async Task Suspend_ReleasesEverythingUntilResumed()
    {
        await Assign(Entry("test:terminal", "Ctrl+Alt+T"));
        _manager.Start();

        _manager.Suspend();
        Assert.IsNull(_manager.StatusFor("test:terminal"));
        CollectionAssert.Contains(_hotkeys.Unregistrations, HotkeyId("test:terminal"));

        await Assign(Entry("test:terminal", "Ctrl+Alt+T"), Entry("test:discord", "Ctrl+Alt+D"));
        Assert.HasCount(1, _hotkeys.Registrations, "nothing is registered while suspended");

        _manager.Resume();
        Assert.HasCount(3, _hotkeys.Registrations);
        Assert.IsTrue(_manager.StatusFor("test:discord")!.IsRegistered);
    }

    [TestMethod]
    public async Task Dispose_ReleasesAllShortcuts()
    {
        await Assign(Entry("test:terminal", "Ctrl+Alt+T"));
        _manager.Start();

        _manager.Dispose();

        CollectionAssert.Contains(_hotkeys.Unregistrations, HotkeyId("test:terminal"));
    }

    [TestMethod]
    public void Conflicts_IncludeTheLauncherAndOtherApplications()
    {
        var settings = new KeynovaSettings
        {
            Shortcuts = new ShortcutSettings
            {
                Applications = [Entry("a", "Ctrl+Alt+R"), Entry("off", "Ctrl+Alt+O", enabled: false)],
            },
        }.Normalize();
        string? Name(string id) => id == "a" ? "JetBrains Rider" : null;

        Assert.AreEqual("the Keynova launcher", ApplicationShortcutManager.FindConflict(settings, Shortcut.Parse("Meta+Space"), null, Name));
        Assert.AreEqual("JetBrains Rider", ApplicationShortcutManager.FindConflict(settings, Shortcut.Parse("alt+ctrl+r"), "b", Name));
        Assert.IsNull(ApplicationShortcutManager.FindConflict(settings, Shortcut.Parse("Ctrl+Alt+R"), "a", Name), "an application never conflicts with itself");
        Assert.IsNull(ApplicationShortcutManager.FindConflict(settings, Shortcut.Parse("Ctrl+Alt+O"), null, Name), "disabled shortcuts are free");
        Assert.IsNull(ApplicationShortcutManager.FindConflict(settings, Shortcut.Parse("Ctrl+Alt+Z"), null, Name));
    }

    [TestMethod]
    public void Settings_KeepOneValidShortcutPerApplication()
    {
        var normalized = new ShortcutSettings
        {
            Applications = [Entry("a", "Ctrl+Alt+A"), Entry("", "Ctrl+Alt+B"), Entry("c", " "), Entry("a", "Ctrl+Alt+Z")],
        }.Normalize();

        Assert.AreEqual("Ctrl+Alt+Z", normalized.Applications.Single().Shortcut);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.IsTrue(condition());
    }
}
