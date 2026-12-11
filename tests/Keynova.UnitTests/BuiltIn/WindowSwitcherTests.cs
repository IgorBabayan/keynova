using Keynova.Domain.Applications;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Abstractions.Fallback;
using Keynova.Platform.Linux;
using Keynova.Platform.Linux.X11;
using Keynova.Platform.Windows;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class SwitchWindowsCommandTests
{
    private static readonly OpenWindow Editor = new(11, "notes.txt - Notepad", 100, @"C:\Windows\notepad.exe", "notepad");
    private static readonly OpenWindow Browser = new(22, "Keynova — GitHub", 200, @"C:\Apps\Firefox\firefox.exe", "firefox");
    private static readonly OpenWindow Terminal = new(33, "igor@arch: ~", 300, @"C:\Apps\Terminal\wt.exe", "wt", IsMinimized: true);

    private sealed class FakeSwitcher(params OpenWindow[] windows) : IWindowSwitcherService
    {
        public bool IsSupported { get; set; } = true;

        public int Listings { get; private set; }

        /// <summary>When set, listing waits for it, like a slow window system.</summary>
        public ManualResetEventSlim? Gate { get; set; }

        public List<OpenWindow> Activated { get; } = [];

        public List<OpenWindow> Closed { get; } = [];

        public bool Refuse { get; set; }

        public IReadOnlyList<OpenWindow> GetWindows()
        {
            Gate?.Wait(TimeSpan.FromSeconds(10));
            Listings++;
            return windows;
        }

        public bool Activate(OpenWindow window)
        {
            Activated.Add(window);
            return !Refuse;
        }

        public bool Close(OpenWindow window)
        {
            Closed.Add(window);
            return !Refuse;
        }
    }

    private static async Task<ListItem[]> Rows(SwitchWindowsCommand command, string query = "") =>
        (await command.SearchAsync(query, CancellationToken.None)).SelectMany(s => s.Items).ToArray();

    [TestMethod]
    public async Task EmptySearch_ListsEveryWindow_MostRecentlyUsedFirst()
    {
        var command = new SwitchWindowsCommand(new FakeSwitcher(Editor, Browser, Terminal));

        var rows = await Rows(command);

        CollectionAssert.AreEqual(new[] { Editor.Title, Browser.Title, Terminal.Title }, rows.Select(r => r.Title).ToArray());
        Assert.AreEqual("notepad", rows[0].Subtitle);
        Assert.AreEqual("window", rows[0].IconKey);
        Assert.IsNull(rows[0].Accessory);
        Assert.AreEqual("Minimized", rows[2].Accessory, "a minimized window says so");
    }

    [TestMethod]
    public async Task Typing_FiltersByTitleOrApplicationName()
    {
        var command = new SwitchWindowsCommand(new FakeSwitcher(Editor, Browser, Terminal));

        Assert.AreEqual(Browser.Title, (await Rows(command, "github")).Single().Title, "title");
        Assert.AreEqual(Terminal.Title, (await Rows(command, "wt")).Single().Title, "application name");
        Assert.AreEqual(0, (await Rows(command, "zzzz")).Length);
        Assert.AreEqual("No open windows match.", command.EmptyMessage);
    }

    [TestMethod]
    public void StrongerMatchesComeFirst_AndTiesKeepTheRecentOrder()
    {
        (OpenWindow, string?)[] windows =
        [
            (new OpenWindow(1, "Report draft", 1, null, null), null),
            (new OpenWindow(2, "Old report", 2, null, null), null),
            (new OpenWindow(3, "Report final", 3, null, null), null),
        ];

        var titles = SwitchWindowsCommand.Filter(windows, "report").Select(w => w.Window.Title).ToArray();

        CollectionAssert.AreEqual(new[] { "Report draft", "Report final", "Old report" }, titles, "prefix beats word match; equal prefixes keep the most recent first");
    }

    [TestMethod]
    public void AMatchingTitle_OutranksTheSameMatchOnTheApplicationName()
    {
        (OpenWindow, string?)[] windows =
        [
            (new OpenWindow(1, "Inbox", 1, null, null), "Code"),
            (new OpenWindow(2, "Code", 2, null, null), "Editor"),
        ];

        Assert.AreEqual((nint)2, SwitchWindowsCommand.Filter(windows, "code")[0].Window.Handle);
    }

    [TestMethod]
    public void VeryLongQueries_AreCutToWhatTheMatcherAccepts()
    {
        (OpenWindow, string?)[] windows = [(new OpenWindow(1, new string('a', 300), 1, null, null), null)];

        Assert.AreEqual(1, SwitchWindowsCommand.Filter(windows, new string('a', 400)).Count);
    }

    [TestMethod]
    public async Task CatalogNames_AreUsedWhenTheProgramIsIndexed()
    {
        var code = new OpenWindow(44, "main.cs - keynova", 400, @"C:\Apps\Code\Code.exe", "Code");
        AppEntry[] apps = [new() { Id = "code", DisplayName = "Visual Studio Code", LaunchTarget = "code.lnk", ExecutablePath = code.ExecutablePath }];
        var command = new SwitchWindowsCommand(new FakeSwitcher(code, Editor), () => apps);

        var rows = await Rows(command);

        Assert.AreEqual("Visual Studio Code", rows[0].Subtitle);
        Assert.AreEqual("notepad", rows[1].Subtitle, "not indexed: the platform's name");
        Assert.AreEqual(code.Title, (await Rows(command, "visual studio")).Single().Title, "the catalog name is searchable too");
    }

    [TestMethod]
    public void WindowsWithoutAnyName_ShowAGenericSubtitle()
    {
        var names = SwitchWindowsCommand.ApplicationNames([]);

        Assert.IsNull(SwitchWindowsCommand.NameFor(new OpenWindow(1, "x", 1, null, null), names));
    }

    [TestMethod]
    public async Task UnnamedWindows_ReadAsWindow()
    {
        var command = new SwitchWindowsCommand(new FakeSwitcher(new OpenWindow(5, "Calculator", 5, null, null)));

        Assert.AreEqual("Window", (await Rows(command)).Single().Subtitle);
    }

    [TestMethod]
    public async Task TheWindows_AreReadOncePerOpening_WithoutBlockingTheCaller()
    {
        using var gate = new ManualResetEventSlim();
        var switcher = new FakeSwitcher(Editor, Browser) { Gate = gate };
        var command = new SwitchWindowsCommand(switcher);

        var first = command.SearchAsync(string.Empty, CancellationToken.None);
        Assert.IsFalse(first.IsCompleted, "SearchAsync returns while the window system is still answering");
        gate.Set();
        Assert.AreEqual(2, (await first).Single().Items.Count);

        await Rows(command, "note");
        await Rows(command, "fire");
        Assert.AreEqual(1, switcher.Listings, "typing filters the snapshot");

        command.OnClosed();
        await Rows(command);
        Assert.AreEqual(2, switcher.Listings, "a fresh list each time it opens");
    }

    [TestMethod]
    public async Task Enter_SwitchesToTheWindow_AfterTheLauncherHides()
    {
        var switcher = new FakeSwitcher(Editor, Browser);
        var command = new SwitchWindowsCommand(switcher);

        var action = (await Rows(command, "firefox")).Single().Actions[0];
        var result = await action.Execute(CancellationToken.None);

        Assert.AreEqual("switch", action.Id);
        Assert.IsTrue(action.AlwaysHidesLauncher, "the window can't come forward while the launcher is in front");
        Assert.AreEqual(CommandStatus.Success, result.Status);
        Assert.AreSame(Browser, switcher.Activated.Single());
    }

    [TestMethod]
    public async Task AWindowThatIsGone_ReportsIt()
    {
        var switcher = new FakeSwitcher(Editor) { Refuse = true };
        var command = new SwitchWindowsCommand(switcher);
        var actions = (await Rows(command)).Single().Actions;

        var switched = await actions.Single(a => a.Id == "switch").Execute(CancellationToken.None);
        var closed = await actions.Single(a => a.Id == "close").Execute(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Failed, switched.Status);
        StringAssert.Contains(switched.Message, "may have been closed");
        Assert.AreEqual(CommandStatus.Failed, closed.Status);
        Assert.AreEqual(1, (await Rows(command)).Length, "a refused close keeps the row");
    }

    [TestMethod]
    public async Task CloseWindow_AsksTheWindowToClose_AndDropsItsRow()
    {
        var switcher = new FakeSwitcher(Editor, Browser);
        var command = new SwitchWindowsCommand(switcher);

        var close = (await Rows(command)).First().Actions.Single(a => a.Id == "close");
        var result = await close.Execute(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Success, result.Status);
        Assert.IsFalse(close.HidesLauncher, "the list stays open to close more");
        Assert.AreSame(Editor, switcher.Closed.Single());
        CollectionAssert.AreEqual(new[] { Browser.Title }, (await Rows(command)).Select(r => r.Title).ToArray());

        command.OnClosed();
        Assert.AreEqual(2, (await Rows(command)).Length, "the next opening shows what is really open");
    }

    [TestMethod]
    public async Task Unsupported_IsHiddenWithAReason()
    {
        var command = new SwitchWindowsCommand(new FallbackWindowSwitcherService());

        Assert.IsFalse(command.IsAvailable);
        StringAssert.Contains(command.UnavailableReason, "X11");
        Assert.AreEqual(0, (await Rows(command)).Length);
        Assert.AreEqual(SwitchWindowsCommand.CommandId, command.Id);
        Assert.IsNull(new SwitchWindowsCommand(new FakeSwitcher()).UnavailableReason);
    }

    [TestMethod]
    public void TheFallback_ListsNothingAndDoesNothing()
    {
        var fallback = new FallbackWindowSwitcherService();

        Assert.IsFalse(fallback.IsSupported);
        Assert.AreEqual(0, fallback.GetWindows().Count);
        Assert.IsFalse(fallback.Activate(Editor));
        Assert.IsFalse(fallback.Close(Editor));
    }
}

[TestClass]
public sealed class WindowsWindowSwitcherLogicTests
{
    [TestMethod]
    [DataRow(@"C:\Windows\notepad.exe", "notepad")]
    [DataRow(@"C:\Program Files\Mozilla Firefox\firefox.EXE", "firefox")]
    [DataRow(@"C:\Windows\System32\ApplicationFrameHost.exe", null)]
    [DataRow("", null)]
    [DataRow(null, null)]
    public void ApplicationNames_AreShortProgramNames(string? path, string? expected)
    {
        Assert.AreEqual(expected, WindowsWindowSwitcherService.ApplicationNameFor(path));
    }

    [TestMethod]
    public void OnlyTaskbarWindows_AreSwitchable()
    {
        static TopLevelWindow Window(bool visible = true, bool owned = false, bool tool = false, bool cloaked = false, bool title = true) =>
            new(1, null, visible, owned, tool, cloaked, title);

        Assert.IsTrue(WindowMatcher.IsSwitchable(Window()));
        Assert.IsFalse(WindowMatcher.IsSwitchable(Window(visible: false)));
        Assert.IsFalse(WindowMatcher.IsSwitchable(Window(owned: true)), "owned popups and dialogs");
        Assert.IsFalse(WindowMatcher.IsSwitchable(Window(tool: true)), "tool windows");
        Assert.IsFalse(WindowMatcher.IsSwitchable(Window(cloaked: true)), "suspended Store apps and windows on other desktops");
        Assert.IsFalse(WindowMatcher.IsSwitchable(Window(title: false)));
    }
}

[TestClass]
public sealed class X11WindowSwitcherLogicTests
{
    private static readonly X11WindowSwitcherService.SwitchAtoms Atoms = new(Normal: 10, Dialog: 11, SkipTaskbar: 20, Hidden: 21);

    private static byte[] AtomList(params uint[] atoms) => atoms.SelectMany(BitConverter.GetBytes).ToArray();

    [TestMethod]
    public void NormalWindowsAndDialogs_AreSwitchable()
    {
        Assert.IsTrue(X11WindowSwitcherService.IsSwitchable(null, null, Atoms), "no type means normal");
        Assert.IsTrue(X11WindowSwitcherService.IsSwitchable(AtomList(10), AtomList(21), Atoms), "hidden (minimized) windows stay listed");
        Assert.IsTrue(X11WindowSwitcherService.IsSwitchable(AtomList(11, 10), null, Atoms));
    }

    [TestMethod]
    public void DocksMenusAndTaskbarSkippers_AreNot()
    {
        Assert.IsFalse(X11WindowSwitcherService.IsSwitchable(AtomList(99), null, Atoms), "dock, desktop, menu…");
        Assert.IsFalse(X11WindowSwitcherService.IsSwitchable(AtomList(99, 10), null, Atoms), "the first type the window manager knows wins");
        Assert.IsFalse(X11WindowSwitcherService.IsSwitchable(AtomList(10), AtomList(21, 20), Atoms), "_NET_WM_STATE_SKIP_TASKBAR");
    }

    [TestMethod]
    public void Titles_AreDecoded_WithoutTrailingNuls()
    {
        Assert.AreEqual("Файл — Kate", X11WindowSwitcherService.DecodeText([.. System.Text.Encoding.UTF8.GetBytes("Файл — Kate"), 0], latin1: false));
        Assert.AreEqual("café", X11WindowSwitcherService.DecodeText([0x63, 0x61, 0x66, 0xE9], latin1: true), "WM_NAME as STRING is Latin-1");
        Assert.IsNull(X11WindowSwitcherService.DecodeText([0, 0], latin1: false));
        Assert.IsNull(X11WindowSwitcherService.DecodeText(System.Text.Encoding.UTF8.GetBytes("   "), latin1: false));
    }

    [TestMethod]
    public void TheWindowClass_NamesTheApplication()
    {
        static byte[] Bytes(string text) => System.Text.Encoding.Latin1.GetBytes(text);

        Assert.AreEqual("Code", X11WindowSwitcherService.WindowClass(Bytes("code\0Code\0")));
        Assert.AreEqual("firefox", X11WindowSwitcherService.WindowClass(Bytes("Navigator\0firefox")), "no final NUL");
        Assert.AreEqual("kitty", X11WindowSwitcherService.WindowClass(Bytes("kitty\0\0")), "an empty class falls back to the instance");
        Assert.AreEqual("xterm", X11WindowSwitcherService.WindowClass(Bytes("xterm")));
    }

    [TestMethod]
    public void OnWayland_NothingIsListedAndNoConnectionIsOpened()
    {
        using var service = new X11WindowSwitcherService(new LinuxSession(IsWayland: true, HasX11Display: true, []));
        var window = new OpenWindow(1, "x", 1, null, null);

        Assert.IsFalse(service.IsSupported);
        Assert.AreEqual(0, service.GetWindows().Count);
        Assert.IsFalse(service.Activate(window));
        Assert.IsFalse(service.Close(window));
    }

    [TestMethod]
    public void AfterDispose_ItIsInert()
    {
        var service = new X11WindowSwitcherService(new LinuxSession(IsWayland: false, HasX11Display: false, []));
        service.Dispose();
        service.Dispose();

        Assert.AreEqual(0, service.GetWindows().Count);
    }
}
