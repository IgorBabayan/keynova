using Keynova.Application.Launcher;
using Keynova.Application.Settings;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Application;

[TestClass]
public sealed class LauncherHotkeyCoordinatorTests
{
    private sealed class CountingLauncher : ILauncherController
    {
        public int Toggles { get; private set; }

        public void Show()
        {
        }

        public void Hide()
        {
        }

        public void Toggle() => Toggles++;
    }

    private readonly FakeHotkeyService _hotkeys = new();
    private readonly InMemorySettingsService _settings = new();
    private readonly CountingLauncher _launcher = new();

    private LauncherHotkeyCoordinator Create() =>
        new(_hotkeys, _settings, _launcher, NullLogger<LauncherHotkeyCoordinator>.Instance);

    [TestMethod]
    public void Start_RegistersTheConfiguredShortcut()
    {
        using var coordinator = Create();
        coordinator.Start();

        Assert.AreEqual((LauncherHotkeyCoordinator.HotkeyId, Shortcut.Parse("Meta+Space")), _hotkeys.Registrations.Single());
        Assert.IsTrue(coordinator.Status!.IsRegistered);
    }

    [TestMethod]
    public void PressingTheShortcut_TogglesTheLauncher()
    {
        using var coordinator = Create();
        coordinator.Start();

        _hotkeys.Press(LauncherHotkeyCoordinator.HotkeyId);
        _hotkeys.Press(LauncherHotkeyCoordinator.HotkeyId);

        Assert.AreEqual(2, _launcher.Toggles);
    }

    [TestMethod]
    public async Task ChangingTheShortcut_ReRegistersIt()
    {
        using var coordinator = Create();
        coordinator.Start();

        await _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { LauncherShortcut = "Ctrl+Shift+Space" } });

        Assert.HasCount(2, _hotkeys.Registrations);
        Assert.AreEqual(Shortcut.Parse("Ctrl+Shift+Space"), _hotkeys.Registrations[1].Shortcut);
    }

    [TestMethod]
    public async Task UnrelatedSettingsChanges_DoNotReRegister()
    {
        using var coordinator = Create();
        coordinator.Start();

        await _settings.UpdateAsync(s => s with { Appearance = s.Appearance with { Theme = ThemeMode.Light } });

        Assert.HasCount(1, _hotkeys.Registrations);
    }

    [TestMethod]
    public void Conflicts_AreReportedNotIgnored()
    {
        _hotkeys.NextStatus = HotkeyRegistrationStatus.Conflict;
        using var coordinator = Create();
        HotkeyRegistration? reported = null;
        coordinator.StatusChanged += (_, status) => reported = status;

        coordinator.Start();

        Assert.AreEqual(HotkeyRegistrationStatus.Conflict, reported!.Status);
        Assert.IsFalse(string.IsNullOrEmpty(reported.Error));
    }

    [TestMethod]
    public async Task InvalidShortcuts_AreReportedWithoutRegistering()
    {
        await _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { LauncherShortcut = "A" } });
        using var coordinator = Create();

        coordinator.Start();

        Assert.IsEmpty(_hotkeys.Registrations);
        Assert.AreEqual(HotkeyRegistrationStatus.Invalid, coordinator.Status!.Status);
    }

    [TestMethod]
    public async Task DisablingTheShortcut_UnregistersIt()
    {
        using var coordinator = Create();
        coordinator.Start();

        await _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { LauncherShortcutEnabled = false } });

        Assert.IsNull(coordinator.Status);
        CollectionAssert.Contains(_hotkeys.Unregistrations, LauncherHotkeyCoordinator.HotkeyId);
    }

    [TestMethod]
    public void Dispose_UnregistersTheShortcut()
    {
        var coordinator = Create();
        coordinator.Start();

        coordinator.Dispose();

        CollectionAssert.Contains(_hotkeys.Unregistrations, LauncherHotkeyCoordinator.HotkeyId);
    }
}

[TestClass]
public sealed class LauncherHotkeySuspensionTests
{
    private sealed class NoLauncher : ILauncherController
    {
        public void Show()
        {
        }

        public void Hide()
        {
        }

        public void Toggle()
        {
        }
    }

    [TestMethod]
    public async Task Suspend_ReleasesTheShortcutUntilResumed()
    {
        var hotkeys = new FakeHotkeyService();
        var settings = new InMemorySettingsService();
        using var coordinator = new LauncherHotkeyCoordinator(hotkeys, settings, new NoLauncher(), NullLogger<LauncherHotkeyCoordinator>.Instance);
        coordinator.Start();

        coordinator.Suspend();
        await settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { LauncherShortcut = "Ctrl+Space" } });
        Assert.HasCount(1, hotkeys.Registrations, "changes wait while suspended");
        CollectionAssert.Contains(hotkeys.Unregistrations, LauncherHotkeyCoordinator.HotkeyId);

        coordinator.Resume();
        Assert.AreEqual(Shortcut.Parse("Ctrl+Space"), hotkeys.Registrations.Last().Shortcut);
        Assert.IsTrue(coordinator.Status!.IsRegistered);
    }
}
