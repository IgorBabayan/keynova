using System.Xml.Linq;
using Keynova.Domain.Input;
using Keynova.Platform.Windows;
using Keynova.Platform.Windows.Native;

namespace Keynova.UnitTests.Windows;

// The administrator helper that sees Win shortcuts while an app running as administrator is in front.
// The hook, the channel and Task Scheduler themselves are covered by manual tests on Windows.
[TestClass]
public sealed class AdminShortcutTests
{
    private const string Sid = "S-1-5-21-1004336348-1177238915-682003330-1001";
    private const ShortcutModifiers Win = ShortcutModifiers.Meta;

    [TestMethod]
    public void Shortcuts_RoundTripThroughTheChannel()
    {
        AdminShortcut[] shortcuts = [new(0x20, Win, 7), new(0x41, Win | ShortcutModifiers.Shift, int.MaxValue)];

        var frame = AdminShortcutProtocol.EncodeShortcuts(shortcuts);

        Assert.AreEqual(AdminShortcutProtocol.ShortcutsMessage, frame[0]);
        Assert.AreEqual(2, frame[1]);
        CollectionAssert.AreEqual(shortcuts, AdminShortcutProtocol.DecodeShortcuts(frame.AsSpan(2)));
    }

    [TestMethod]
    public void Helper_IgnoresShortcutsWithoutTheWinKey()
    {
        // The helper sees keys typed into administrator apps: it must never report ordinary typing.
        var frame = AdminShortcutProtocol.EncodeShortcuts(
        [
            new(0x41, ShortcutModifiers.None, 1),
            new(0x20, ShortcutModifiers.Control, 2),
            new(0x5B, Win, 3),
            new(0x20, Win, 4),
        ]);

        var decoded = AdminShortcutProtocol.DecodeShortcuts(frame.AsSpan(2));

        Assert.HasCount(1, decoded);
        Assert.AreEqual(4, decoded[0].NativeId);
    }

    [TestMethod]
    public void EmptySet_RemovesEveryShortcut()
    {
        var frame = AdminShortcutProtocol.EncodeShortcuts([]);

        CollectionAssert.AreEqual(new byte[] { AdminShortcutProtocol.ShortcutsMessage, 0 }, frame);
        Assert.IsEmpty(AdminShortcutProtocol.DecodeShortcuts(frame.AsSpan(2)));
    }

    [TestMethod]
    public void FiredShortcut_RoundTrips()
    {
        Span<byte> frame = stackalloc byte[AdminShortcutProtocol.FiredSize];
        AdminShortcutProtocol.EncodeFired(42, frame);

        Assert.IsTrue(AdminShortcutProtocol.TryDecodeFired(frame, out var id));
        Assert.AreEqual(42, id);
        Assert.IsFalse(AdminShortcutProtocol.TryDecodeFired(frame[..3], out _));
        frame[0] = AdminShortcutProtocol.ShortcutsMessage;
        Assert.IsFalse(AdminShortcutProtocol.TryDecodeFired(frame, out _));
    }

    [TestMethod]
    public void FocusRequest_RoundTrips()
    {
        Span<byte> frame = stackalloc byte[AdminShortcutProtocol.FocusSize];
        AdminShortcutProtocol.EncodeFocus(0x7654_3210, frame);

        // The helper reads every Keynova → helper frame's two-byte header first, then the rest.
        Assert.AreEqual(AdminShortcutProtocol.FocusMessage, frame[0]);
        Assert.IsTrue(AdminShortcutProtocol.TryDecodeFocus(frame[2..], out var window));
        Assert.AreEqual((nint)0x7654_3210, window);
    }

    [TestMethod]
    public void FocusRequest_RejectsNoWindowAndShortFrames()
    {
        Span<byte> frame = stackalloc byte[AdminShortcutProtocol.FocusSize];
        AdminShortcutProtocol.EncodeFocus(0, frame);

        Assert.IsFalse(AdminShortcutProtocol.TryDecodeFocus(frame[2..], out _));
        Assert.IsFalse(AdminShortcutProtocol.TryDecodeFocus(frame[2..5], out _));
    }

    [TestMethod]
    public void Helper_FocusesOnlyKeynovasOwnWindows()
    {
        Assert.IsTrue(AdminShortcutProtocol.MayFocus(1200, 1200));
        Assert.IsFalse(AdminShortcutProtocol.MayFocus(4321, 1200), "another app's window");
        Assert.IsFalse(AdminShortcutProtocol.MayFocus(0, 0), "no Keynova connected yet");
    }

    [TestMethod]
    public void Launcher_AsksForHelpOnlyWhenAnotherWindowStaysInFront()
    {
        Assert.IsTrue(WindowsWindowActivationService.NeedsFocusHelp(0x10, 0x20), "an administrator app kept the foreground");
        Assert.IsTrue(WindowsWindowActivationService.NeedsFocusHelp(0x10, 0), "nothing in front");
        Assert.IsFalse(WindowsWindowActivationService.NeedsFocusHelp(0x10, 0x10), "Windows already focused it");
        Assert.IsFalse(WindowsWindowActivationService.NeedsFocusHelp(0, 0x20), "no window yet");
    }

    [TestMethod]
    public void PipeName_DependsOnUserAndExecutableButNotPathCase()
    {
        var name = AdminShortcutProtocol.PipeName(Sid, @"C:\Program Files\Keynova\keynova.exe");

        Assert.AreEqual(name, AdminShortcutProtocol.PipeName(Sid, @"c:\program files\keynova\KEYNOVA.EXE"));
        Assert.AreNotEqual(name, AdminShortcutProtocol.PipeName("S-1-5-21-1-2-3-1002", @"C:\Program Files\Keynova\keynova.exe"));
        Assert.AreNotEqual(name, AdminShortcutProtocol.PipeName(Sid, @"D:\Portable\keynova.exe"));
        StringAssert.StartsWith(name, "keynova-admin-");
    }

    [TestMethod]
    public void HelperChannel_DoesNotRequireTheSameElevation()
    {
        // CurrentUserOnly compares pipe owners, which differ between the elevated helper (Administrators) and
        // Keynova running without administrator rights (the user), so the helper could never connect.
        Assert.IsFalse(AdminShortcutProtocol.HelperPipeOptions.HasFlag(System.IO.Pipes.PipeOptions.CurrentUserOnly));
        Assert.IsTrue(AdminShortcutProtocol.HelperPipeOptions.HasFlag(System.IO.Pipes.PipeOptions.Asynchronous));
    }

    [TestMethod]
    public void HelperChannel_TrustsOnlyThisKeynovaOfThisUser()
    {
        const string Self = @"C:\Program Files\Keynova\keynova.exe";

        Assert.IsTrue(AdminShortcutProtocol.IsTrustedServer(Self, Sid, Self, Sid));
        Assert.IsTrue(AdminShortcutProtocol.IsTrustedServer(@"c:\program files\keynova\KEYNOVA.EXE", Sid.ToLowerInvariant(), Self, Sid), "case doesn't matter");

        Assert.IsFalse(AdminShortcutProtocol.IsTrustedServer(@"C:\Temp\keynova.exe", Sid, Self, Sid), "another executable");
        Assert.IsFalse(AdminShortcutProtocol.IsTrustedServer(Self, "S-1-5-21-1-2-3-1002", Self, Sid), "another user");
        Assert.IsFalse(AdminShortcutProtocol.IsTrustedServer(null, Sid, Self, Sid), "process path unavailable");
        Assert.IsFalse(AdminShortcutProtocol.IsTrustedServer(Self, null, Self, Sid), "account unavailable");
    }

    [TestMethod]
    public void CommandLine_RecognizesOnlyTheHelperModes()
    {
        Assert.AreEqual(new AdminShortcutCommand(AdminShortcutMode.Helper), AdminShortcutHost.Parse(["--admin-shortcuts"]));
        Assert.AreEqual(new AdminShortcutCommand(AdminShortcutMode.Install, Sid), AdminShortcutHost.Parse(["--admin-shortcuts-setup", "install", Sid]));
        Assert.AreEqual(new AdminShortcutCommand(AdminShortcutMode.Uninstall, Sid), AdminShortcutHost.Parse(["--admin-shortcuts-setup", "uninstall", Sid]));

        Assert.IsNull(AdminShortcutHost.Parse([]));
        Assert.IsNull(AdminShortcutHost.Parse(["--toggle"]));
        Assert.IsNull(AdminShortcutHost.Parse(["--admin-shortcuts", "extra"]));
        Assert.IsNull(AdminShortcutHost.Parse(["--admin-shortcuts-setup", "install"]));
        Assert.IsNull(AdminShortcutHost.Parse(["--admin-shortcuts-setup", "remove", Sid]));
        Assert.IsNull(AdminShortcutHost.Parse(["--admin-shortcuts-setup", "install", "S-1-5\" & calc"]), "only a plain SID reaches the elevated setup");
    }

    [TestMethod]
    public void HelperCommand_StartsThisKeynova()
    {
        Assert.AreEqual((@"C:\Keynova\keynova.exe", "--admin-shortcuts"), AdminShortcutHost.HelperCommand(@"C:\Keynova\keynova.exe", @"C:\Keynova\keynova.dll"));
        Assert.AreEqual((@"C:\dotnet\dotnet.exe", "\"C:\\src\\keynova.dll\" --admin-shortcuts"), AdminShortcutHost.HelperCommand(@"C:\dotnet\dotnet.exe", @"C:\src\keynova.dll"));
    }

    [TestMethod]
    public void Task_RunsTheHelperWithAdministratorRightsForThisUserOnly()
    {
        var xml = AdminShortcutSetup.BuildTaskXml(Sid, (@"C:\Tools & Apps\keynova.exe", "--admin-shortcuts"));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        var task = XDocument.Parse(xml).Root!;

        Assert.IsEmpty(task.Descendants(ns + "Triggers"), "Keynova starts it: a helper without Keynova would block updates");
        Assert.AreEqual(AdminShortcutSetup.SecurityDescriptor(Sid), task.Descendants(ns + "SecurityDescriptor").Single().Value);
        var principal = task.Descendants(ns + "Principal").Single();
        Assert.AreEqual(Sid, principal.Element(ns + "UserId")!.Value);
        Assert.AreEqual("HighestAvailable", principal.Element(ns + "RunLevel")!.Value);
        Assert.AreEqual("InteractiveToken", principal.Element(ns + "LogonType")!.Value);
        Assert.AreEqual("PT0S", task.Descendants(ns + "ExecutionTimeLimit").Single().Value, "runs for the whole session");
        Assert.AreEqual("false", task.Descendants(ns + "DisallowStartIfOnBatteries").Single().Value);
        Assert.AreEqual("IgnoreNew", task.Descendants(ns + "MultipleInstancesPolicy").Single().Value);
        Assert.AreEqual(@"C:\Tools & Apps\keynova.exe", task.Descendants(ns + "Command").Single().Value);
        Assert.AreEqual("--admin-shortcuts", task.Descendants(ns + "Arguments").Single().Value);
    }

    [TestMethod]
    public void Task_CanBeRunButNotChangedByTheUser()
    {
        // Keynova runs it without administrator rights; changing what it runs needs them.
        Assert.AreEqual($"D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{Sid})", AdminShortcutSetup.SecurityDescriptor(Sid));
    }

    [TestMethod]
    public void Helper_WaitsForTheKeynovaThatStartedIt()
    {
        var lifetime = new AdminHelperLifetime(1_000);
        var wait = (long)AdminHelperLifetime.StartupWait.TotalMilliseconds;

        Assert.IsFalse(lifetime.ShouldExit(1_000 + wait));
        Assert.IsTrue(lifetime.ShouldExit(1_000 + wait + 1), "no Keynova came: don't hold its files");
    }

    [TestMethod]
    public void Helper_QuitsShortlyAfterKeynova()
    {
        var lifetime = new AdminHelperLifetime(0);
        lifetime.Connected();
        lifetime.Disconnected(500_000);
        var wait = (long)AdminHelperLifetime.ReconnectWait.TotalMilliseconds;

        Assert.IsFalse(lifetime.ShouldExit(500_000 + wait), "a restarting Keynova reconnects");
        Assert.IsTrue(lifetime.ShouldExit(500_000 + wait + 1), "a setup is waiting for Keynova's files");
        Assert.IsLessThan(AdminHelperLifetime.StartupWait, AdminHelperLifetime.ReconnectWait);
    }

    [TestMethod]
    public void Helper_ReconnectsWithinTheSetupsWait()
    {
        // The setup quits Keynova, then waits for every keynova.exe, the helper included.
        var setupWait = TimeSpan.FromMilliseconds(250 * Keynova.Packaging.WindowsPackaging.QuitWaitSteps);
        Assert.IsGreaterThan(AdminHelperLifetime.ReconnectWait + TimeSpan.FromSeconds(3), setupWait);
    }

    [TestMethod]
    public void TaskName_IsPerUser()
    {
        Assert.AreEqual($@"Keynova\Admin shortcuts {Sid}", AdminShortcutSetup.TaskName(Sid));
    }
}
