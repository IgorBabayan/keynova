using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Linux;
using Keynova.Platform.Linux.Desktop;
using Keynova.Platform.Linux.Icons;
using Keynova.Platform.Linux.X11;
using SkiaSharp;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class LinuxDiscoveryTests
{
    [TestInitialize]
    public void LinuxOnly()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("Linux desktop integration.");
        }
    }

    private static void Desktop(TempDirectory temp, string relative, string body) =>
        temp.WriteFile(relative, Encoding.UTF8.GetBytes("[Desktop Entry]\nType=Application\n" + body));

    [TestMethod]
    public void UserEntries_OverrideOrHideSystemOnes()
    {
        using var temp = new TempDirectory();
        Desktop(temp, "user/applications/editor.desktop", "Name=My Editor\nExec=editor --mine\n");
        Desktop(temp, "user/applications/spam.desktop", "Name=Spam\nExec=spam\nHidden=true\n");
        Desktop(temp, "system/applications/editor.desktop", "Name=Editor\nExec=editor\n");
        Desktop(temp, "system/applications/spam.desktop", "Name=Spam\nExec=spam\n");
        Desktop(temp, "system/applications/kde/org.kde.tool.desktop", "Name=KDE Tool\nExec=tool\n");
        Desktop(temp, "system/applications/settings.desktop", "Name=Settings Helper\nExec=helper\nNoDisplay=true\n");

        var apps = DesktopApplications.Scan([temp.Combine("user", "applications"), temp.Combine("system", "applications")], ["GNOME"], null, CancellationToken.None);

        CollectionAssert.AreEquivalent(new[] { "My Editor", "KDE Tool" }, apps.Select(a => a.DisplayName).ToArray());
        Assert.AreEqual("xdg:kde-org.kde.tool.desktop", apps.Single(a => a.DisplayName == "KDE Tool").Id, "subfolders become part of the ID");
    }

    [TestMethod]
    public void UserFolders_AddExecutablesAndDesktopFiles()
    {
        using var temp = new TempDirectory();
        var tool = temp.WriteFile("tools/MyTool.AppImage", [0]);
        File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        temp.WriteFile("tools/readme.txt", [0]);
        Desktop(temp, "tools/game.desktop", "Name=Game\nExec=game\n");

        var apps = DesktopApplications.ScanFolders([temp.Combine("tools")], [], null, CancellationToken.None);

        CollectionAssert.AreEquivalent(new[] { "MyTool", "Game" }, apps.Select(a => a.DisplayName).ToArray());
        Assert.IsTrue(apps.All(a => a.Source == ApplicationSource.Manual));
    }

    [TestMethod]
    public async Task NewDesktopFiles_AreNoticed()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("applications"));
        using var discovery = new LinuxApplicationDiscoveryService(directories: [temp.Combine("applications")], session: new LinuxSession(false, false, []));
        using var changed = new SemaphoreSlim(0);
        discovery.ApplicationsChanged += (_, _) => changed.Release();
        Assert.IsEmpty(await discovery.DiscoverAsync([], CancellationToken.None));

        Desktop(temp, "applications/new.desktop", "Name=Newly Installed\nExec=new\n");

        Assert.IsTrue(await changed.WaitAsync(TimeSpan.FromSeconds(10)), "an install is picked up without polling");
        Assert.AreEqual("Newly Installed", (await discovery.DiscoverAsync([], CancellationToken.None)).Single().DisplayName);
    }

    [TestMethod]
    public void RealApplications_AreFound()
    {
        var apps = DesktopApplications.Scan(DesktopApplications.ApplicationDirectories(), LinuxSession.Current.Desktops, DesktopEntry.UserLocale(), CancellationToken.None);
        if (apps.Count == 0)
        {
            Assert.Inconclusive("No .desktop applications are installed here.");
        }

        Assert.IsTrue(apps.All(a => a.Id.StartsWith(DesktopApplications.IdPrefix, StringComparison.Ordinal) && File.Exists(a.LaunchTarget)));
        Assert.AreEqual(apps.Count, apps.Select(a => a.Id).Distinct().Count(), "one entry per desktop file ID");
    }
}

[TestClass]
public sealed class LinuxIconTests
{
    [TestInitialize]
    public void LinuxOnly()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("Linux icon themes.");
        }
    }

    private static string Png(TempDirectory temp, string relative, int size, SKColor color)
    {
        using var bitmap = new SKBitmap(size, size);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return temp.WriteFile(relative, data.ToArray());
    }

    [TestMethod]
    public void Lookup_FollowsTheThemeChainAndSizes()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("icons/Child/index.theme", Encoding.UTF8.GetBytes("[Icon Theme]\nName=Child\nInherits=Parent\nDirectories=48x48/apps\n\n[48x48/apps]\nSize=48\nType=Fixed\n"));
        temp.WriteFile("icons/Parent/index.theme", Encoding.UTF8.GetBytes("[Icon Theme]\nName=Parent\nDirectories=16x16/apps,64x64/apps,scalable/apps\n\n[16x16/apps]\nSize=16\nType=Fixed\n\n[64x64/apps]\nSize=64\nType=Fixed\n\n[scalable/apps]\nSize=48\nMinSize=8\nMaxSize=512\nType=Scalable\n"));
        temp.WriteFile("icons/hicolor/index.theme", Encoding.UTF8.GetBytes("[Icon Theme]\nName=Hicolor\nDirectories=32x32/apps\n\n[32x32/apps]\nSize=32\nType=Fixed\n"));
        Png(temp, "icons/Child/48x48/apps/editor.png", 48, SKColors.Red);
        Png(temp, "icons/Parent/16x16/apps/terminal.png", 16, SKColors.Green);
        Png(temp, "icons/Parent/64x64/apps/terminal.png", 64, SKColors.Green);
        temp.WriteFile("icons/Parent/scalable/apps/vector.svg", Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10'><rect width='10' height='10' fill='blue'/></svg>"));
        Png(temp, "icons/hicolor/32x32/apps/legacy.png", 32, SKColors.Gray);
        Png(temp, "pixmaps/old.png", 32, SKColors.Gray);
        var theme = new IconTheme("Child", [temp.Combine("icons"), temp.Combine("pixmaps")]);

        CollectionAssert.AreEqual(new[] { "Child", "Parent", "hicolor" }, theme.Themes.ToArray());
        StringAssert.EndsWith(theme.Find("editor", 48), "Child/48x48/apps/editor.png");
        StringAssert.EndsWith(theme.Find("terminal", 56), "64x64/apps/terminal.png", "the closest size wins");
        StringAssert.EndsWith(theme.Find("vector", 32), "scalable/apps/vector.svg");
        StringAssert.EndsWith(theme.Find("legacy", 32), "hicolor/32x32/apps/legacy.png");
        StringAssert.EndsWith(theme.Find("old", 32), "pixmaps/old.png");
        Assert.IsNull(theme.Find("missing", 32));
        Assert.IsNull(theme.Find("/etc/passwd", 32), "only image files");
    }

    [TestMethod]
    public void PngAndSvg_AreRenderedToStraightBgra()
    {
        using var temp = new TempDirectory();
        var png = Png(temp, "a.png", 64, new SKColor(255, 0, 0, 128));
        var svg = temp.WriteFile("b.svg", Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='20' height='10'><rect width='20' height='10' fill='#0000ff'/></svg>"));

        var red = LinuxIconProvider.Decode(png, 32)!;
        Assert.AreEqual((32, 32), (red.Width, red.Height));
        var center = ((16 * 32) + 16) * 4;
        Assert.AreEqual(255, red.Pixels[center + 2], 2, "straight alpha keeps full red");
        Assert.AreEqual(128, red.Pixels[center + 3], 2);

        var blue = LinuxIconProvider.Decode(svg, 32)!;
        Assert.AreEqual(255, blue.Pixels[center], 2, "blue in the middle");
        Assert.AreEqual(0, blue.Pixels[3], "a wide icon is letterboxed, centred");
    }

    [TestMethod]
    public void RealThemeIcons_Render()
    {
        var theme = new IconTheme("hicolor", IconTheme.DefaultBaseDirectories());
        var file = new[] { "libreoffice-calc", "gvim", "display-im6.q16" }.Select(name => theme.Find(name, 48)).FirstOrDefault(f => f is not null);
        if (file is null)
        {
            Assert.Inconclusive("No known application icon is installed here.");
        }

        var image = LinuxIconProvider.Decode(file, 48)!;
        Assert.IsTrue(Enumerable.Range(0, image.Pixels.Length / 4).Any(i => image.Pixels[(i * 4) + 3] > 0), file);
    }
}

/// <summary>Real X11 behaviour against the X server in $DISPLAY (CI runs these under Xvfb).</summary>
[TestClass]
public sealed partial class X11IntegrationTests
{
    [TestInitialize]
    public void NeedsX()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Assert.Inconclusive("Needs an X server ($DISPLAY); CI provides one with xvfb-run.");
        }
    }

    private static readonly LinuxSession X11 = new(false, true, []);

    /// <summary>
    /// Xvfb resets (dropping its keymap and refusing connections for a moment) whenever its last client leaves;
    /// holding one connection for the class keeps the server steady between tests.
    /// </summary>
    private static XcbConnection? _keepAlive;

    [ClassInitialize]
    public static void KeepServerUp(TestContext context)
    {
        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            _keepAlive = XcbConnection.Open();
        }
    }

    [ClassCleanup]
    public static void ReleaseServer() => _keepAlive?.Dispose();

    [TestMethod]
    public void GlobalShortcuts_FireAndConflict()
    {
        using var hotkeys = new X11HotkeyService(session: X11);
        using var fired = new SemaphoreSlim(0);
        var shortcut = Shortcut.Parse("Ctrl+Alt+J");

        var registration = hotkeys.Register("test", shortcut, () => fired.Release());
        Assert.AreEqual(HotkeyRegistrationStatus.Registered, registration.Status, registration.Error);

        // Not Ctrl+Alt+F-keys: XKB keeps those for switching virtual terminals.
        Assert.IsTrue(PressUntil(() => fired.Wait(TimeSpan.FromSeconds(1)), 0xffe3, 0xffe9, 0x6a), "the shortcut reached Keynova"); // Control_L, Alt_L, j

        using var other = new X11HotkeyService(session: X11);
        var taken = other.Register("other", shortcut, () => { });
        Assert.AreEqual(HotkeyRegistrationStatus.Conflict, taken.Status, "a second client can't grab the same keys");
        StringAssert.Contains(taken.Error, "already used");

        Assert.IsTrue(hotkeys.Unregister("test"));
        Assert.AreEqual(HotkeyRegistrationStatus.Registered, other.Register("other", shortcut, () => { }).Status, "released for others");
    }

    [TestMethod]
    public void AnUnreachableXServer_IsAFailureNotWayland()
    {
        using var hotkeys = new X11HotkeyService(session: X11, display: ":4242");

        var result = hotkeys.Register("x", Shortcut.Parse("Alt+Space"), () => { });

        Assert.AreEqual(HotkeyRegistrationStatus.Failed, result.Status);
        StringAssert.Contains(result.Error, "X server");
    }

    [TestMethod]
    public void HoldingAShortcut_FiresOnce()
    {
        using var hotkeys = new X11HotkeyService(session: X11);
        var count = 0;
        var registration = hotkeys.Register("test", Shortcut.Parse("Ctrl+Alt+H"), () => Interlocked.Increment(ref count));
        Assert.AreEqual(HotkeyRegistrationStatus.Registered, registration.Status, registration.Error);

        void HoldAndRepeat()
        {
            var display = XOpenDisplay(null);
            try
            {
                var control = XKeysymToKeycode(display, 0xffe3);
                var alt = XKeysymToKeycode(display, 0xffe9);
                var h = XKeysymToKeycode(display, 0x68);
                WarmUp(display);
                XTestFakeKeyEvent(display, control, true, 0);
                XTestFakeKeyEvent(display, alt, true, 0);
                for (var i = 0; i < 4; i++)
                {
                    // What auto-repeat looks like: quick press/release pairs.
                    XTestFakeKeyEvent(display, h, true, 0);
                    XTestFakeKeyEvent(display, h, false, 0);
                }

                XTestFakeKeyEvent(display, alt, false, 0);
                XTestFakeKeyEvent(display, control, false, 0);
                XFlush(display);
            }
            finally
            {
                XCloseDisplay(display);
            }
        }

        var received = false;
        for (var attempt = 0; attempt < 3 && !received; attempt++)
        {
            HoldAndRepeat();
            received = SpinWait.SpinUntil(() => Volatile.Read(ref count) > 0, TimeSpan.FromSeconds(1));
        }

        Assert.IsTrue(received, "the shortcut reached Keynova");
        Thread.Sleep(300);
        Assert.AreEqual(1, Volatile.Read(ref count), "repeats while held don't fire again");
    }

    [TestMethod]
    public void CopiedText_IsRecorded_AndSecretsAreNot()
    {
        using var monitor = new X11ClipboardMonitor(session: X11);
        var copies = new List<string>();
        using var copied = new SemaphoreSlim(0);
        monitor.TextCopied += (_, e) =>
        {
            lock (copies)
            {
                copies.Add(e.Text);
            }

            copied.Release();
        };
        Assert.IsTrue(monitor.Start());

        using (var owner = new ClipboardOwner("hello from another app", secret: false))
        {
            Assert.IsTrue(copied.Wait(TimeSpan.FromSeconds(5)), "the copy was noticed");
        }

        using (new ClipboardOwner("hunter2", secret: true))
        {
            Assert.IsFalse(copied.Wait(TimeSpan.FromSeconds(1)), "password manager copies are skipped");
        }

        monitor.Stop();
        Assert.IsFalse(monitor.IsRunning);
        lock (copies)
        {
            CollectionAssert.AreEqual(new[] { "hello from another app" }, copies);
        }
    }

    [TestMethod]
    public async Task WithoutAWindowToPasteInto_PasteSaysSo()
    {
        using var paste = new X11PasteService(X11);
        var original = X11PasteService.WaitForTarget;
        X11PasteService.WaitForTarget = TimeSpan.FromMilliseconds(200);
        try
        {
            var result = await paste.PasteAsync(CancellationToken.None);

            Assert.IsTrue(paste.IsSupported);
            Assert.AreEqual(LaunchStatus.Failed, result.Status, "Xvfb has no window manager, so nothing is in front");
            StringAssert.Contains(result.Error, "clipboard");
        }
        finally
        {
            X11PasteService.WaitForTarget = original;
        }
    }

    [TestMethod]
    public void ThePointer_IsKnown()
    {
        using var placement = new X11WindowPlacementService(X11);

        Assert.IsNotNull(placement.GetCursorPosition());
        Assert.IsNull(placement.GetActiveWindowCenter(), "no window manager, no active window");
        using var activation = new X11WindowActivationService(X11);
        Assert.IsTrue(activation.IsSupported);
        Assert.IsFalse(activation.TryActivate(new AppEntry { Id = "x", DisplayName = "x", LaunchTarget = "/x", ExecutablePath = "/usr/bin/true" }));
    }

    [TestMethod]
    public void GlobalShortcuts_RecordTheKeyPressTime()
    {
        var userTime = new X11UserTime();
        using var hotkeys = new X11HotkeyService(session: X11, userTime: userTime);
        uint seen = 0;
        using var fired = new SemaphoreSlim(0);
        var registration = hotkeys.Register("test", Shortcut.Parse("Ctrl+Alt+U"), () =>
        {
            seen = userTime.Last;
            fired.Release();
        });
        Assert.AreEqual(HotkeyRegistrationStatus.Registered, registration.Status, registration.Error);

        Assert.IsTrue(PressUntil(() => fired.Wait(TimeSpan.FromSeconds(1)), 0xffe3, 0xffe9, 0x75)); // Control_L, Alt_L, u

        Assert.AreNotEqual(0u, seen, "the time is known before the launcher is shown, so it can claim focus as that key press");
    }

    [TestMethod]
    public void FocusingTheLauncher_WaitsForTheMapThenActsAsTheUser()
    {
        using var x = XcbConnection.Open()!;
        var window = CreateWindow(x);
        var userTime = new X11UserTime();
        userTime.Record(4242);
        using var activation = new X11WindowActivationService(X11, userTime);

        activation.FocusLauncher((nint)window);
        Thread.Sleep(X11WindowActivationService.MapTimeout + TimeSpan.FromMilliseconds(150));
        Assert.IsNull(x.GetCardinal(window, "_NET_WM_USER_TIME"), "an unmapped window isn't managed yet; the request would be dropped");

        activation.FocusLauncher((nint)window);
        xcb_map_window(x.Handle, window);
        x.Flush();

        Assert.IsTrue(SpinWait.SpinUntil(() => x.GetCardinal(window, "_NET_WM_USER_TIME") == 4242u, TimeSpan.FromSeconds(3)),
            "once mapped, the window carries the shortcut's time so focus-stealing prevention lets it through");
        xcb_destroy_window(x.Handle, window);
        x.Flush();
    }

    [TestMethod]
    public void DisposingWhileAFocusRequestIsInFlight_IsSafe()
    {
        // The request runs on another thread against the service's X connection; disposing closed that connection
        // under it (use after free: the test host died with heap corruption).
        using var x = XcbConnection.Open()!;
        var mapped = CreateWindow(x);
        xcb_map_window(x.Handle, mapped);
        var unmapped = CreateWindow(x);
        x.Flush();
        var userTime = new X11UserTime();
        userTime.Record(7);

        for (var i = 0; i < 300; i++)
        {
            var activation = new X11WindowActivationService(X11, userTime);
            activation.FocusLauncher((nint)mapped);
            activation.FocusLauncher((nint)unmapped);
            if (i % 3 == 0)
            {
                Thread.SpinWait(i * 50);
            }

            var disposing = Stopwatch.StartNew();
            activation.Dispose();
            Assert.IsLessThan(TimeSpan.FromSeconds(1), disposing.Elapsed, "a request still waiting for the map is abandoned");
            activation.FocusLauncher((nint)mapped);
        }

        xcb_destroy_window(x.Handle, mapped);
        xcb_destroy_window(x.Handle, unmapped);
        x.Flush();
    }

    [TestMethod]
    public unsafe void TheWindowSwitcher_ListsWhatTheWindowManagerPublishes()
    {
        // Xvfb has no window manager, so this test plays one: it publishes the client lists and window properties.
        using var x = XcbConnection.Open()!;
        var editor = CreateWindow(x);
        var dock = CreateWindow(x);
        var browser = CreateWindow(x);
        var hidden = CreateWindow(x);
        var own = CreateWindow(x);
        var unmanaged = CreateWindow(x);

        void SetAtoms(uint window, string property, uint type, params uint[] values)
        {
            fixed (uint* data = values)
            {
                XcbNative.xcb_change_property(x.Handle, 0, window, x.Atom(property), type, 32, (uint)values.Length, data);
            }
        }

        void SetText(uint window, uint property, uint type, byte[] text)
        {
            fixed (byte* data = text)
            {
                XcbNative.xcb_change_property(x.Handle, 0, window, property, type, 8, (uint)text.Length, data);
            }
        }

        var utf8 = x.Atom("UTF8_STRING");
        const uint otherPid = 1;
        foreach (var (window, title) in new[] { (editor, "notes — Kate"), (dock, "Panel"), (browser, "Keynova — Firefox"), (hidden, "Skipped"), (own, "Keynova") })
        {
            SetText(window, x.Atom("_NET_WM_NAME"), utf8, Encoding.UTF8.GetBytes(title));
            SetAtoms(window, "_NET_WM_PID", XcbConnection.AtomCardinal, window == own ? (uint)Environment.ProcessId : otherPid);
        }

        SetText(editor, 67 /* WM_CLASS */, 31 /* STRING */, Encoding.Latin1.GetBytes("kate\0kate\0"));
        SetText(browser, 67, 31, Encoding.Latin1.GetBytes("Navigator\0firefox\0"));
        SetAtoms(dock, "_NET_WM_WINDOW_TYPE", XcbConnection.AtomAtom, x.Atom("_NET_WM_WINDOW_TYPE_DOCK"));
        SetAtoms(hidden, "_NET_WM_STATE", XcbConnection.AtomAtom, x.Atom("_NET_WM_STATE_SKIP_TASKBAR"));
        SetAtoms(editor, "_NET_WM_STATE", XcbConnection.AtomAtom, x.Atom("_NET_WM_STATE_HIDDEN"));

        // Bottom to top: the browser was used last.
        uint[] clients = [editor, dock, own, hidden, browser];
        SetAtoms(x.Root, "_NET_CLIENT_LIST_STACKING", XcbConnection.AtomWindow, clients);
        SetAtoms(x.Root, "_NET_CLIENT_LIST", XcbConnection.AtomWindow, clients);
        x.Flush();

        try
        {
            using var switcher = new X11WindowSwitcherService(X11);
            var windows = switcher.GetWindows();

            Assert.IsTrue(switcher.IsSupported);
            CollectionAssert.AreEqual(new[] { "Keynova — Firefox", "notes — Kate" }, windows.Select(w => w.Title).ToArray(),
                "most recent first; no dock, no taskbar-skipping window and none of Keynova's own");
            Assert.AreEqual("firefox", windows[0].ApplicationName, "the WM_CLASS class");
            Assert.AreEqual((int)otherPid, windows[0].ProcessId);
            Assert.IsFalse(windows[0].IsMinimized);
            Assert.IsTrue(windows[1].IsMinimized, "_NET_WM_STATE_HIDDEN");

            Assert.IsTrue(switcher.Activate(windows[0]), "asks the window manager through _NET_ACTIVE_WINDOW");
            Assert.IsTrue(switcher.Close(windows[1]), "asks the window manager through _NET_CLOSE_WINDOW");
            var gone = new OpenWindow((nint)unmanaged, "gone", 1, null, null);
            Assert.IsFalse(switcher.Activate(gone), "a window the window manager no longer lists");
            Assert.IsFalse(switcher.Close(gone));
        }
        finally
        {
            xcb_delete_property(x.Handle, x.Root, x.Atom("_NET_CLIENT_LIST_STACKING"));
            xcb_delete_property(x.Handle, x.Root, x.Atom("_NET_CLIENT_LIST"));
            foreach (var window in new[] { editor, dock, browser, hidden, own, unmanaged })
            {
                xcb_destroy_window(x.Handle, window);
            }

            x.Flush();
        }
    }

    [LibraryImport("libxcb.so.1")]
    private static partial uint xcb_delete_property(nint c, uint window, uint property);

    private static unsafe uint CreateWindow(XcbConnection x)
    {
        var window = XcbNative.xcb_generate_id(x.Handle);
        XcbNative.xcb_create_window(x.Handle, 0, window, x.Root, 0, 0, 10, 10, 0, 1, 0, 0, null);
        x.Flush();
        return window;
    }

    [LibraryImport("libxcb.so.1")]
    private static partial uint xcb_map_window(nint c, uint window);

    [LibraryImport("libxcb.so.1")]
    private static partial uint xcb_destroy_window(nint c, uint window);

    /// <summary>Presses keys, pressing again if another X client's keymap change swallowed the burst.</summary>
    private static bool PressUntil(Func<bool> received, params uint[] keysyms)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            Press(keysyms);
            if (received())
            {
                return true;
            }
        }

        return false;
    }

    private static void Press(params uint[] keysyms)
    {
        var display = XOpenDisplay(null);
        try
        {
            WarmUp(display);
            var codes = keysyms.Select(k => XKeysymToKeycode(display, k)).ToArray();
            foreach (var code in codes)
            {
                XTestFakeKeyEvent(display, code, true, 0);
            }

            foreach (var code in codes.Reverse())
            {
                XTestFakeKeyEvent(display, code, false, 0);
            }

            XFlush(display);
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    /// <summary>
    /// Xvfb's XTest keyboard starts with its own keymap, and the burst that switches to it is dropped;
    /// a lone Shift tap first makes the switch (real desktops share one keymap, so they don't need this).
    /// </summary>
    private static void WarmUp(nint display)
    {
        var shift = XKeysymToKeycode(display, 0xffe1);
        XTestFakeKeyEvent(display, shift, true, 0);
        XTestFakeKeyEvent(display, shift, false, 0);
        XSync(display, false);
        Thread.Sleep(100);
    }

    /// <summary>Another application owning CLIPBOARD and answering requests for its text, like a real app does.</summary>
    private sealed unsafe class ClipboardOwner : IDisposable
    {
        private readonly XcbConnection _x;
        private readonly uint _window;
        private readonly Thread _thread;
        private volatile bool _stop;

        public ClipboardOwner(string text, bool secret)
        {
            _x = XcbConnection.Open() ?? throw new AssertInconclusiveException("No X connection.");
            _window = XcbNative.xcb_generate_id(_x.Handle);
            XcbNative.xcb_create_window(_x.Handle, 0, _window, _x.Root, 0, 0, 1, 1, 0, 2, 0, 0, null);
            XcbNative.xcb_set_selection_owner(_x.Handle, _window, _x.Atom("CLIPBOARD"), 0);
            _x.Flush();
            var payload = Encoding.UTF8.GetBytes(text);
            var targets = new List<uint> { _x.Atom("TARGETS"), _x.Atom("UTF8_STRING") };
            if (secret)
            {
                targets.Add(_x.Atom("x-kde-passwordManagerHint"));
            }

            _thread = new Thread(() =>
            {
                while (!_stop)
                {
                    _x.Pump(50, evt => Answer((byte*)evt, payload, targets));
                }
            }) { IsBackground = true };
            _thread.Start();
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join();
            XcbNative.xcb_destroy_window(_x.Handle, _window);
            _x.Flush();
            _x.Dispose();
        }

        private void Answer(byte* evt, byte[] payload, List<uint> targets)
        {
            if ((evt[0] & 0x7f) != 30)
            {
                return;
            }

            // SelectionRequest: time, owner, requestor, selection, target, property.
            var requestor = *(uint*)(evt + 12);
            var selection = *(uint*)(evt + 16);
            var target = *(uint*)(evt + 20);
            var property = *(uint*)(evt + 24);
            if (target == _x.Atom("TARGETS"))
            {
                var atoms = targets.ToArray();
                fixed (uint* data = atoms)
                {
                    XcbNative.xcb_change_property(_x.Handle, 0, requestor, property, XcbConnection.AtomAtom, 32, (uint)atoms.Length, data);
                }
            }
            else if (target == _x.Atom("UTF8_STRING"))
            {
                fixed (byte* data = payload)
                {
                    XcbNative.xcb_change_property(_x.Handle, 0, requestor, property, target, 8, (uint)payload.Length, data);
                }
            }
            else
            {
                property = 0;
            }

            var notify = stackalloc byte[32];
            new Span<byte>(notify, 32).Clear();
            notify[0] = 31;
            *(uint*)(notify + 8) = requestor;
            *(uint*)(notify + 12) = selection;
            *(uint*)(notify + 16) = target;
            *(uint*)(notify + 20) = property;
            XcbNative.xcb_send_event(_x.Handle, 0, requestor, 0, notify);
            _x.Flush();
        }
    }

    [LibraryImport("libX11.so.6", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XOpenDisplay(string? name);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial byte XKeysymToKeycode(nint display, nuint keysym);

    [LibraryImport("libX11.so.6")]
    private static partial int XFlush(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial int XSync(nint display, [MarshalAs(UnmanagedType.Bool)] bool discard);

    [LibraryImport("libXtst.so.6")]
    private static partial int XTestFakeKeyEvent(nint display, uint keycode, [MarshalAs(UnmanagedType.Bool)] bool isPress, nuint delay);
}
