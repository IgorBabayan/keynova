using Keynova.Domain.Input;
using Keynova.Platform.Windows.Native;

namespace Keynova.UnitTests.Windows;

// The decisions of the low-level keyboard hook behind Win shortcuts. The hook itself is covered by manual
// tests on Windows.
[TestClass]
public sealed class MetaKeyRouterTests
{
    private const uint Space = 0x20;
    private const uint A = 0x41;
    private const uint LeftWin = 0x5B;
    private const ShortcutModifiers Win = ShortcutModifiers.Meta;

    [TestMethod]
    public void WinSpace_FiresAndHidesTheKeyUntilItIsReleased()
    {
        var router = new MetaKeyRouter();
        router.Add(Space, Win, nativeId: 7);

        Assert.AreEqual(MetaKeyAction.Fire, router.OnKey(Space, down: true, Win, captureHere: false, out var id));
        Assert.AreEqual(7, id);
        Assert.AreEqual(MetaKeyAction.Swallow, router.OnKey(Space, down: true, Win, false, out _), "auto-repeat does not fire again");
        Assert.AreEqual(MetaKeyAction.Swallow, router.OnKey(Space, down: false, Win, false, out _));
        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(Space, down: true, ShortcutModifiers.None, false, out _), "space types normally again");
        Assert.AreEqual(MetaKeyAction.Fire, router.OnKey(Space, down: true, Win, false, out _), "fires on the next press");
    }

    [TestMethod]
    public void OnlyTheExactModifiersMatch()
    {
        var router = new MetaKeyRouter();
        router.Add(Space, Win, 1);
        router.Add(Space, Win | ShortcutModifiers.Shift, 2);

        Assert.AreEqual(MetaKeyAction.Fire, router.OnKey(Space, true, Win | ShortcutModifiers.Shift, false, out var id));
        Assert.AreEqual(2, id);
        router.OnKey(Space, false, Win, false, out _);
        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(Space, true, Win | ShortcutModifiers.Control, false, out _));
        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(Space, true, ShortcutModifiers.Alt, false, out _), "Alt+Space is left to RegisterHotKey");
    }

    [TestMethod]
    public void UnusedKeysAndModifiers_PassThrough()
    {
        var router = new MetaKeyRouter();
        router.Add(Space, Win, 1);

        Assert.IsFalse(router.MayHandle(A), "the fast path rejects keys no shortcut ends with");
        Assert.IsFalse(router.MayHandle(LeftWin));
        Assert.IsFalse(router.MayHandle(0x1FF));
        Assert.IsTrue(router.MayHandle(Space));
        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(A, true, Win, false, out _), "Win+A stays with Windows");
        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(LeftWin, true, Win, false, out _));
        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(Space, false, Win, false, out _), "a release without a press is not ours");
    }

    [TestMethod]
    public void RemovingTheLastShortcut_DeactivatesTheHook()
    {
        var router = new MetaKeyRouter();
        Assert.IsFalse(router.IsActive);

        router.Add(Space, Win, 1);
        router.Add(A, Win | ShortcutModifiers.Alt, 2);
        Assert.IsTrue(router.IsActive);
        Assert.AreEqual(2, router.Count);

        Assert.IsTrue(router.Remove(1));
        Assert.IsFalse(router.Remove(1));
        Assert.IsFalse(router.MayHandle(Space));
        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(Space, true, Win, false, out _));
        Assert.IsTrue(router.Remove(2));
        Assert.IsFalse(router.IsActive);
    }

    [TestMethod]
    public void RegisteringTheSameCombinationAgain_ReplacesIt()
    {
        var router = new MetaKeyRouter();
        router.Add(Space, Win, 1);
        router.Add(Space, Win, 2);

        Assert.AreEqual(1, router.Count);
        Assert.AreEqual(MetaKeyAction.Fire, router.OnKey(Space, true, Win, false, out var id));
        Assert.AreEqual(2, id);
        router.OnKey(Space, false, Win, false, out _);

        Assert.IsFalse(router.Remove(1), "the replaced registration is gone");
        Assert.IsTrue(router.Remove(2));
        Assert.IsFalse(router.MayHandle(Space));
    }

    [TestMethod]
    public void ReAddingAnId_MovesIt()
    {
        var router = new MetaKeyRouter();
        router.Add(Space, Win, 1);
        router.Add(A, Win, 1);

        Assert.AreEqual(1, router.Count);
        Assert.IsFalse(router.MayHandle(Space));
        Assert.AreEqual(MetaKeyAction.Fire, router.OnKey(A, true, Win, false, out _));
    }

    [TestMethod]
    public void Recording_CapturesWinCombinationsInKeynovasWindowOnly()
    {
        var router = new MetaKeyRouter { Capturing = true };
        Assert.IsTrue(router.IsActive);
        Assert.IsTrue(router.MayHandle(Space));
        Assert.IsFalse(router.MayHandle(LeftWin), "modifiers alone are left to the window");

        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(Space, true, Win, captureHere: false, out _), "another app is in front");
        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(Space, true, ShortcutModifiers.Control, captureHere: true, out _), "the window sees Ctrl combinations itself");
        Assert.AreEqual(MetaKeyAction.Capture, router.OnKey(Space, true, Win, captureHere: true, out _));
        Assert.AreEqual(MetaKeyAction.Swallow, router.OnKey(Space, false, Win, true, out _));

        router.Capturing = false;
        Assert.IsFalse(router.IsActive);
    }

    [TestMethod]
    public void Recording_IgnoresKeysThatCannotBeShortcuts()
    {
        var router = new MetaKeyRouter { Capturing = true };

        Assert.AreEqual(MetaKeyAction.Pass, router.OnKey(0xE8, true, Win, true, out _), "unassigned keys have no name");
    }

    [TestMethod]
    [DataRow(0x20u, "Space")]
    [DataRow(0x41u, "A")]
    [DataRow(0x39u, "9")]
    [DataRow(0x87u, "F24")]
    [DataRow(0xBBu, "Equals")]
    [DataRow(0xC0u, "Backtick")]
    public void VirtualKeys_HaveCanonicalNames(uint virtualKey, string expected)
    {
        Assert.IsTrue(WindowsVirtualKeys.TryGetKeyName(virtualKey, out var name));
        Assert.AreEqual(expected, name);
        Assert.IsTrue(Shortcut.TryParse("Win+" + name, out _));
    }

    [TestMethod]
    public void EveryKeyName_RoundTrips()
    {
        foreach (var key in Shortcut.SupportedKeys.Where(k => k != "Plus"))
        {
            Assert.IsTrue(WindowsVirtualKeys.TryGetVirtualKey(key, out var virtualKey), key);
            Assert.IsTrue(WindowsVirtualKeys.TryGetKeyName(virtualKey, out var name), key);
            Assert.AreEqual(key, name);
        }

        Assert.IsFalse(WindowsVirtualKeys.TryGetKeyName(0xE8, out _));
        Assert.IsFalse(WindowsVirtualKeys.TryGetKeyName(300, out _));
    }

    [TestMethod]
    [DataRow(0x10u)]
    [DataRow(0x11u)]
    [DataRow(0x12u)]
    [DataRow(0x5Bu)]
    [DataRow(0x5Cu)]
    [DataRow(0xA0u)]
    [DataRow(0xA5u)]
    public void ModifierKeys_AreRecognized(uint virtualKey)
    {
        Assert.IsTrue(WindowsVirtualKeys.IsModifier(virtualKey));
        Assert.IsFalse(WindowsVirtualKeys.IsModifier(0x20));
    }

    [TestMethod]
    public void Snapshot_ListsEveryShortcutForTheAdministratorHelper()
    {
        var router = new MetaKeyRouter();
        router.Add(Space, Win, 1);
        router.Add(A, Win | ShortcutModifiers.Shift, 2);
        router.Remove(1);

        var snapshot = router.Snapshot();

        Assert.HasCount(1, snapshot);
        Assert.AreEqual(new AdminShortcut((byte)A, Win | ShortcutModifiers.Shift, 2), snapshot[0]);
    }

    [TestMethod]
    public void IsConsumed_IsTrueFromFiringUntilRelease()
    {
        var router = new MetaKeyRouter();
        router.Add(Space, Win, 1);

        Assert.IsFalse(router.IsConsumed(Space));
        router.OnKey(Space, true, Win, false, out _);
        Assert.IsTrue(router.IsConsumed(Space));
        router.OnKey(Space, false, Win, false, out _);
        Assert.IsFalse(router.IsConsumed(Space));
    }
}
