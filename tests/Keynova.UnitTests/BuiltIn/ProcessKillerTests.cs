using Keynova.Domain.Applications;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Abstractions.Fallback;
using Keynova.Platform.Linux;
using Keynova.Platform.Windows;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class KillProcessCommandTests
{
    private const long MB = 1024 * 1024;
    private static readonly string ChromePath = OperatingSystem.IsWindows() ? @"C:\Apps\Chrome\chrome.exe" : "/opt/google/chrome/chrome";

    private static readonly RunningProcess[] Running =
    [
        new(10, "chrome", ChromePath, 300 * MB),
        new(11, "chrome", ChromePath, 200 * MB),
        new(12, "chrome", ChromePath, 100 * MB),
        new(20, "Code", null, 800 * MB),
        new(30, "notepad", null, 20 * MB),
    ];

    private readonly FakeClipboard _clipboard = new();

    private sealed class FakeProcesses(params RunningProcess[] running) : IProcessService
    {
        public bool IsSupported { get; set; } = true;

        public int Listings { get; private set; }

        public ManualResetEventSlim? Gate { get; set; }

        public LaunchResult Answer { get; set; } = LaunchResult.Success;

        public List<(int[] Ids, string Name, bool Force)> Quits { get; } = [];

        public IReadOnlyList<RunningProcess> GetProcesses()
        {
            Gate?.Wait(TimeSpan.FromSeconds(10));
            Listings++;
            return running;
        }

        public LaunchResult Quit(IReadOnlyList<RunningProcess> processes, string name, bool force)
        {
            Quits.Add((processes.Select(p => p.Id).ToArray(), name, force));
            return Answer;
        }
    }

    private KillProcessCommand Command(FakeProcesses processes, params AppEntry[] apps) => new(processes, _clipboard, () => apps);

    private static async Task<ListItem[]> Rows(KillProcessCommand command, string query = "") =>
        (await command.SearchAsync(query, CancellationToken.None)).SelectMany(s => s.Items).ToArray();

    [TestMethod]
    public async Task Apps_AreGroupedAndSortedByMemory()
    {
        var chrome = new AppEntry { Id = "chrome", DisplayName = "Google Chrome", LaunchTarget = "chrome.lnk", ExecutablePath = ChromePath };
        var command = Command(new FakeProcesses(Running), chrome);

        var rows = await Rows(command);

        CollectionAssert.AreEqual(new[] { "Code", "Google Chrome", "notepad" }, rows.Select(r => r.Title).ToArray(), "biggest first; helpers count with their app");
        Assert.AreEqual("600 MB", rows[1].Accessory);
        Assert.AreEqual($"3 processes · {ChromePath}", rows[1].Subtitle);
        Assert.AreEqual("PID 30", rows[2].Subtitle);
        Assert.AreEqual("app", rows[0].IconKey);
    }

    [TestMethod]
    public async Task Typing_FindsAppsByEitherName()
    {
        var chrome = new AppEntry { Id = "chrome", DisplayName = "Google Chrome", LaunchTarget = "chrome.lnk", ExecutablePath = ChromePath };
        var command = Command(new FakeProcesses(Running), chrome);

        Assert.AreEqual("Google Chrome", (await Rows(command, "google")).Single().Title, "the app's name");
        Assert.AreEqual("Google Chrome", (await Rows(command, "chr")).Single().Title, "the program's name");
        Assert.AreEqual(0, (await Rows(command, "zzzz")).Length);
        Assert.AreEqual("No running apps match.", command.EmptyMessage);
    }

    [TestMethod]
    public async Task Quit_AsksTheWholeApp_AndItsRowGoes()
    {
        var processes = new FakeProcesses(Running);
        var command = Command(processes);
        var chrome = (await Rows(command, "chrome")).Single();
        var quit = chrome.Actions[0];

        Assert.AreEqual(("quit", "Quit chrome"), (quit.Id, quit.Title));
        Assert.IsFalse(quit.HidesLauncher, "the list stays open to end more");
        var result = await quit.Execute(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Success, result.Status);
        StringAssert.Contains(result.Message, "Asked chrome to quit");
        CollectionAssert.AreEqual(new[] { 10, 11, 12 }, processes.Quits.Single().Ids);
        Assert.IsFalse(processes.Quits.Single().Force);
        CollectionAssert.AreEqual(new[] { "Code", "notepad" }, (await Rows(command)).Select(r => r.Title).ToArray());

        command.OnClosed();
        Assert.AreEqual(3, (await Rows(command)).Length, "the next opening shows what really runs");
    }

    [TestMethod]
    public async Task ForceQuit_IsTheSecondChoice_AndSaysWhatHappened()
    {
        var processes = new FakeProcesses(Running);
        var command = Command(processes);
        var force = (await Rows(command, "notepad")).Single().Actions[1];

        Assert.AreEqual("force-quit", force.Id);
        var result = await force.Execute(CancellationToken.None);

        Assert.IsTrue(processes.Quits.Single().Force);
        StringAssert.Contains(result.Message, "was ended");
    }

    [TestMethod]
    public async Task AFailure_IsShown_AndTheRowStays()
    {
        var processes = new FakeProcesses(Running) { Answer = LaunchResult.Failed("notepad has no window to close. Use Force Quit to end it.") };
        var command = Command(processes);

        var result = await (await Rows(command, "notepad")).Single().Actions[0].Execute(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Failed, result.Status);
        StringAssert.Contains(result.Message, "Force Quit");
        Assert.AreEqual(1, (await Rows(command, "notepad")).Length);
    }

    [TestMethod]
    public async Task PathsAndIds_CanBeCopied()
    {
        var command = Command(new FakeProcesses(Running));
        var chrome = (await Rows(command, "chrome")).Single();
        var notepad = (await Rows(command, "notepad")).Single();

        await chrome.Actions.Single(a => a.Id == "copy-path").Execute(CancellationToken.None);
        Assert.AreEqual(ChromePath, _clipboard.Text);
        await chrome.Actions.Single(a => a.Id == "copy-pid").Execute(CancellationToken.None);
        Assert.AreEqual("10 11 12", _clipboard.Text);
        Assert.IsFalse(notepad.Actions.Any(a => a.Id == "copy-path"), "no path known");
        Assert.AreEqual("Copy Process ID", notepad.Actions.Single(a => a.Id == "copy-pid").Title);
    }

    [TestMethod]
    public async Task TheProcesses_AreReadOncePerOpening_WithoutBlocking()
    {
        using var gate = new ManualResetEventSlim();
        var processes = new FakeProcesses(Running) { Gate = gate };
        var command = Command(processes);

        var first = command.SearchAsync(string.Empty, CancellationToken.None);
        Assert.IsFalse(first.IsCompleted, "reading every process happens off the UI thread");
        gate.Set();
        await first;
        await Rows(command, "c");
        await Rows(command, "co");

        Assert.AreEqual(1, processes.Listings);
    }

    [TestMethod]
    public void Unsupported_IsHiddenWithAReason()
    {
        var command = new KillProcessCommand(new FallbackProcessService(), _clipboard);

        Assert.IsFalse(command.IsAvailable);
        StringAssert.Contains(command.UnavailableReason, "Windows or Linux");
        Assert.IsNull(Command(new FakeProcesses()).UnavailableReason);
        Assert.AreEqual(LaunchStatus.Failed, new FallbackProcessService().Quit([], "x", force: true).Status);
    }

    [TestMethod]
    public void Groups_KeepProgramsWithTheSameNameButDifferentFilesApart()
    {
        RunningProcess[] running = [new(1, "python", "/usr/bin/python3", 10), new(2, "python", "/opt/venv/bin/python3", 20), new(3, "python", "/usr/bin/python3", 30)];

        var groups = KillProcessCommand.Group(running, []);

        Assert.AreEqual(2, groups.Count);
        Assert.AreEqual(40, groups[0].MemoryBytes);
        Assert.AreEqual("1 process", ProcessControl.Count(1));
        Assert.AreEqual("2 processes", ProcessControl.Count(2));
    }
}

[TestClass]
public sealed class ProcessPlatformTests
{
    [TestMethod]
    public void TheLinuxStatusFile_IsRead()
    {
        var status = LinuxProcessService.ParseStatus("""
            Name:	firefox
            Umask:	0022
            State:	S (sleeping)
            Tgid:	4242
            Uid:	1000	1000	1000	1000
            Gid:	1000	1000	1000	1000
            VmRSS:	  524288 kB
            Threads:	80
            """);

        Assert.AreEqual(new LinuxProcessService.ProcStatus("firefox", 1000, 524288, 'S'), status);
        Assert.AreEqual(new LinuxProcessService.ProcStatus("kthreadd", 0, null, 'S'), LinuxProcessService.ParseStatus("Name:\tkthreadd\nState:\tS (sleeping)\nUid:\t0\t0\t0\t0\n"), "kernel threads have no VmRSS");
    }

    [TestMethod]
    public void OnLinux_OnlyTheUsersOwnAppsAreListed()
    {
        // A made-up /proc: no signals are sent here, only files read.
        var proc = Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"));
        void Add(string pid, string status)
        {
            Directory.CreateDirectory(Path.Combine(proc, pid));
            File.WriteAllText(Path.Combine(proc, pid, "status"), status);
        }

        Add("self", "Name:\tkeynova\nState:\tS\nUid:\t1000\t1000\t1000\t1000\nVmRSS:\t100 kB\n");
        Add("101", "Name:\tfirefox\nState:\tS\nUid:\t1000\t1000\t1000\t1000\nVmRSS:\t2048 kB\n");
        Add("102", "Name:\tkworker/0:1\nState:\tI\nUid:\t0\t0\t0\t0\n");
        Add("103", "Name:\tsshd\nState:\tS\nUid:\t0\t0\t0\t0\nVmRSS:\t900 kB\n");
        Add("104", "Name:\tdefunct\nState:\tZ (zombie)\nUid:\t1000\t1000\t1000\t1000\nVmRSS:\t0 kB\n");
        Add("105", "Name:\tgnome-shell\nState:\tS\nUid:\t1000\t1000\t1000\t1000\nVmRSS:\t9000 kB\n");
        Directory.CreateDirectory(Path.Combine(proc, "sys"));
        Directory.CreateDirectory(Path.Combine(proc, "106"));

        try
        {
            var listed = new LinuxProcessService(proc).GetProcesses();

            Assert.AreEqual(new RunningProcess(101, "firefox", null, 2048 * 1024), listed.Single(),
                "not kernel threads, other users, zombies, the desktop shell or vanished processes");
        }
        finally
        {
            Directory.Delete(proc, recursive: true);
        }
    }

    [TestMethod]
    public void TheSessionsOwnProcesses_AreNeverListed()
    {
        foreach (var name in new[] { "csrss", "winlogon", "dwm", "svchost", "lsass" })
        {
            Assert.IsTrue(WindowsProcessService.Protected.Contains(name), name);
        }

        Assert.IsTrue(WindowsProcessService.Protected.Contains("DWM"), "names ignore case on Windows");
        Assert.IsFalse(WindowsProcessService.Protected.Contains("explorer"), "restarting Explorer is a reason to use this");
        Assert.IsTrue(LinuxProcessService.Protected.Contains("gnome-shell"));
        Assert.IsFalse(LinuxProcessService.Protected.Contains("plasmashell"), "Plasma's shell restarts on its own");
    }

    [TestMethod]
    public void Windows_ListsOnlyRunningProcessesOfThisSession()
    {
        Assert.IsTrue(WindowsProcessService.IsListed(100, 1, "notepad", 4096, own: 50, session: 1));
        Assert.IsFalse(WindowsProcessService.IsListed(50, 1, "keynova", 4096, own: 50, session: 1), "never Keynova itself");
        Assert.IsFalse(WindowsProcessService.IsListed(100, 0, "notepad", 4096, own: 50, session: 1), "another session");
        Assert.IsFalse(WindowsProcessService.IsListed(100, 1, "dwm", 4096, own: 50, session: 1), "protected");
        Assert.IsFalse(WindowsProcessService.IsListed(100, 1, "notepad", 0, own: 50, session: 1), "ended, kept only by an open handle");
    }
}
