using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows;
using Keynova.Platform.Windows.Discovery;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Windows;

// Platform-independent logic of the Windows integration. The native calls themselves are covered by
// manual tests on Windows.
[TestClass]
public sealed class WindowsIntegrationLogicTests
{
    [TestMethod]
    [DataRow("A", 0x41u)]
    [DataRow("Z", 0x5Au)]
    [DataRow("0", 0x30u)]
    [DataRow("9", 0x39u)]
    [DataRow("F1", 0x70u)]
    [DataRow("F24", 0x87u)]
    [DataRow("Space", 0x20u)]
    [DataRow("Enter", 0x0Du)]
    [DataRow("Comma", 0xBCu)]
    [DataRow("Backtick", 0xC0u)]
    public void VirtualKeys_MatchWin32Codes(string key, uint expected)
    {
        Assert.IsTrue(WindowsVirtualKeys.TryGetVirtualKey(key, out var actual));
        Assert.AreEqual(expected, actual);
    }

    [TestMethod]
    public void EverySupportedKey_HasAVirtualKey()
    {
        foreach (var key in Shortcut.SupportedKeys)
        {
            Assert.IsTrue(WindowsVirtualKeys.TryGetVirtualKey(key, out _), key);
        }

        for (var c = 'A'; c <= 'Z'; c++)
        {
            Assert.IsTrue(WindowsVirtualKeys.TryGetVirtualKey(c.ToString(), out _));
        }
    }

    [TestMethod]
    public void Modifiers_MapToRegisterHotKeyFlags()
    {
        Assert.AreEqual(0x1u, WindowsVirtualKeys.ToModifierFlags(ShortcutModifiers.Alt));
        Assert.AreEqual(0x2u, WindowsVirtualKeys.ToModifierFlags(ShortcutModifiers.Control));
        Assert.AreEqual(0x4u, WindowsVirtualKeys.ToModifierFlags(ShortcutModifiers.Shift));
        Assert.AreEqual(0x8u, WindowsVirtualKeys.ToModifierFlags(ShortcutModifiers.Meta));
        Assert.AreEqual(0xFu, WindowsVirtualKeys.ToModifierFlags(ShortcutModifiers.Alt | ShortcutModifiers.Control | ShortcutModifiers.Shift | ShortcutModifiers.Meta));
    }

    [TestMethod]
    [DataRow("Uninstall Firefox", null, true)]
    [DataRow("Firefox", @"C:\Program Files\Mozilla\uninstall\helper.exe", true)]
    [DataRow("Notepad++", @"C:\Program Files\Notepad++\unins000.exe", true)]
    [DataRow("Firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe", false)]
    [DataRow("Universal Installer", null, false)]
    [DataRow("Revo Uninstaller", @"C:\Program Files\VS Revo Group\Revo Uninstaller\RevoUnin.exe", false)]
    [DataRow("Uninstaller Pro", @"C:\Tools\UninstallerPro.exe", false)]
    public void Uninstallers_AreRecognised(string name, string? target, bool expected)
    {
        Assert.AreEqual(expected, StartMenuScanner.IsUninstaller(name, target));
    }

    [TestMethod]
    [DataRow(@"C:\Start\App.lnk", @"C:\Apps\app.exe", true)]
    [DataRow(@"C:\Start\Script.lnk", @"C:\Apps\run.cmd", true)]
    [DataRow(@"C:\Start\Office.lnk", null, true)]
    [DataRow(@"C:\Start\Readme.lnk", @"C:\Apps\readme.pdf", false)]
    [DataRow(@"C:\Apps\tool.exe", @"C:\Apps\tool.exe", true)]
    [DataRow(@"C:\Start\App.appref-ms", null, false)]
    public void CanElevate_OnlyForExecutables(string launchTarget, string? executable, bool expected)
    {
        var launcher = new WindowsApplicationLauncher(NullLogger<WindowsApplicationLauncher>.Instance);
        var entry = new AppEntry { Id = "x", DisplayName = "X", LaunchTarget = launchTarget, ExecutablePath = executable };

        Assert.AreEqual(expected, launcher.CanElevate(entry));
    }

    [TestMethod]
    public void CapabilityReport_IsHonestAboutGaps()
    {
        var capabilities = new WindowsCapabilityService().GetCapabilities().ToDictionary(c => c.Id);

        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.GlobalHotkeys].Status);
        StringAssert.Contains(capabilities[CapabilityIds.GlobalHotkeys].Detail, "keyboard hook for Win shortcuts");
        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.Elevation].Status);
        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.StoreApplications].Status);
        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.Paste].Status);
        StringAssert.Contains(capabilities[CapabilityIds.Paste].Detail, "administrator", "the UIPI limit is stated");
        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.AutoStart].Status);
        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.WindowActivation].Status);
        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.WindowSwitcher].Status);
        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.Processes].Status);
        StringAssert.Contains(capabilities[CapabilityIds.Processes].Detail, "administrator");
        StringAssert.Contains(capabilities[CapabilityIds.WindowSwitcher].Detail, "administrator", "the UIPI limit is stated");
        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.Tray].Status);
    }
}
