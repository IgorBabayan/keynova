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
    [DataRow(null, null)]
    [DataRow("   ", null)]
    [DataRow("  Browse the web ", "Browse the web")]
    [DataRow("@home helper", "@home helper")]
    [DataRow(@"@%SystemRoot%\system32\shell32.dll,-22534", "Performs text-based (command-line) functions.")]
    [DataRow("@{Pkg_8wekyb3d8bbwe?ms-resource://Pkg/Resources/Description}", "Packaged description")]
    [DataRow(@"@%SystemRoot%\system32\missing.dll,-1", null)]
    public void ShortcutComments_AreTrimmed_AndResourceReferencesResolved(string? description, string? expected)
    {
        var resolved = new Dictionary<string, string>
        {
            [@"@%SystemRoot%\system32\shell32.dll,-22534"] = " Performs text-based (command-line) functions. ",
            ["@{Pkg_8wekyb3d8bbwe?ms-resource://Pkg/Resources/Description}"] = "Packaged description",
        };

        Assert.AreEqual(expected, StartMenuScanner.ShortcutComment(description, s => resolved.GetValueOrDefault(s)));
    }

    [TestMethod]
    public void ResourceReferences_WithoutAResolver_AreLeftOut()
    {
        Assert.IsNull(StartMenuScanner.ShortcutComment(@"@%SystemRoot%\system32\shell32.dll,-22534", null));
        Assert.AreEqual("Plain", StartMenuScanner.ShortcutComment("Plain", null));
    }

    [TestMethod]
    [DataRow("@shell32.dll,-1", true)]
    [DataRow("@{Pkg?ms-resource://x}", true)]
    [DataRow("@home", false)]
    [DataRow("@", false)]
    [DataRow("Comment, -1", false)]
    public void IndirectStrings_AreRecognised(string text, bool expected)
    {
        Assert.AreEqual(expected, StartMenuScanner.IsIndirectString(text));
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
        Assert.AreEqual(CapabilityStatus.Available, capabilities[CapabilityIds.AlertSound].Status);
        StringAssert.Contains(capabilities[CapabilityIds.AlertSound].Detail, "sound scheme");
    }

    [TestMethod]
    public void AlertSound_PlaysTheSchemesNotificationSound_WithoutWaitingOrFallingBackToABeep()
    {
        var played = new List<(string Alias, uint Flags)>();
        var sound = new WindowsAlertSoundService(playSound: (alias, flags) =>
        {
            played.Add((alias, flags));
            return true;
        });

        Assert.IsTrue(sound.IsSupported);
        sound.Play();

        Assert.HasCount(1, played);
        Assert.AreEqual("Notification.Default", played[0].Alias);
        Assert.AreEqual(WindowsAlertSoundService.SND_ALIAS, played[0].Flags & WindowsAlertSoundService.SND_ALIAS);
        Assert.AreEqual(WindowsAlertSoundService.SND_ASYNC, played[0].Flags & WindowsAlertSoundService.SND_ASYNC, "never blocks the UI thread");
        Assert.AreEqual(WindowsAlertSoundService.SND_NODEFAULT, played[0].Flags & WindowsAlertSoundService.SND_NODEFAULT, "a scheme set to (None) stays silent");
        Assert.AreEqual(WindowsAlertSoundService.SND_SYSTEM, played[0].Flags & WindowsAlertSoundService.SND_SYSTEM, "plays at the system-sounds volume");
    }

    [TestMethod]
    public void AlertSound_NeverThrows()
    {
        new WindowsAlertSoundService(playSound: (_, _) => false).Play();
        new WindowsAlertSoundService(playSound: (_, _) => throw new DllNotFoundException("winmm.dll")).Play();
    }
}
