using Keynova.Platform.Abstractions;
using Keynova.Platform.Linux;
using Keynova.Platform.Windows;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Platform;

[TestClass]
public sealed class SystemSettingsServiceTests
{
    private static IReadOnlyList<SystemSettingsPage> Load(ISystemSettingsService service)
    {
        var pending = service.LoadPagesAsync(CancellationToken.None);
        return pending.IsCompleted ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
    }

    [TestMethod]
    public void WindowsPages_AreBuiltInMsSettingsUris()
    {
        var service = new WindowsSystemSettings(new FakeShell());

        var pending = service.LoadPagesAsync(CancellationToken.None);
        Assert.IsTrue(pending.IsCompletedSuccessfully, "a built-in table needs no thread hop");
        var pages = pending.Result;

        Assert.IsTrue(pages.Count >= 60, "the main pages of every section");
        Assert.IsTrue(pages.All(p => p.Id.StartsWith("ms-settings:", StringComparison.Ordinal)));
        Assert.AreEqual(pages.Count, pages.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count(), "IDs are unique");
        Assert.IsTrue(pages.All(p => p.Title.Length > 0 && p.Location.StartsWith("Settings › ", StringComparison.Ordinal)));
        Assert.AreSame(pages, Load(service), "built once");
        var wifi = pages.Single(p => p.Id == "ms-settings:network-wifi");
        Assert.AreEqual("Wi-Fi", wifi.Title);
        CollectionAssert.Contains(wifi.Keywords.ToArray(), "wireless");
    }

    [TestMethod]
    public async Task OpeningAPage_OpensItsUriThroughTheShell()
    {
        var shell = new FakeShell();
        var service = new WindowsSystemSettings(shell);
        var display = Load(service).Single(p => p.Title == "Display");

        var result = await service.OpenAsync(display, CancellationToken.None);

        Assert.AreEqual(LaunchStatus.Success, result.Status);
        Assert.AreEqual("ms-settings:display", shell.OpenedUrls.Single().OriginalString);

        shell.NextResult = LaunchResult.Failed("No handler.");
        Assert.AreEqual(LaunchStatus.Failed, (await service.OpenAsync(display, CancellationToken.None)).Status, "the shell's answer is passed on");
    }

    [TestMethod]
    public async Task ASettingOnAPage_IsListedByItsWindowsName_AndOpensThatPage()
    {
        var shell = new FakeShell();
        var service = new WindowsSystemSettings(shell);
        var rows = Load(service);
        var settings = rows.Where(p => p.Id.Contains('#', StringComparison.Ordinal)).ToArray();

        Assert.IsTrue(settings.Length >= 100, "the settings people look for, not only the pages");
        Assert.IsTrue(settings.All(p => p.Id.IndexOf('#', StringComparison.Ordinal) is var at && at > "ms-settings:".Length && at < p.Id.Length - 1));
        var printScreen = rows.Single(p => p.Title == "Use the Print screen key to open screen capture");
        Assert.AreEqual("ms-settings:easeofaccess-keyboard#print-screen", printScreen.Id);
        Assert.AreEqual("Settings › Accessibility › Keyboard", printScreen.Location);
        CollectionAssert.Contains(printScreen.Keywords.ToArray(), "screenshot");

        var result = await service.OpenAsync(printScreen, CancellationToken.None);

        Assert.AreEqual(LaunchStatus.Success, result.Status);
        Assert.AreEqual("ms-settings:easeofaccess-keyboard", shell.OpenedUrls.Single().OriginalString, "Windows has no address for one setting: its page opens");
    }

    private sealed class FixedTable(IShellService shell, params (string, string, string, string)[] rows) : UriSystemSettingsService(shell)
    {
        protected override string Scheme => "ms-settings";

        protected override IReadOnlyList<(string Uri, string Title, string Location, string Keywords)> Table => rows;
    }

    [TestMethod]
    public async Task SettingRows_KeepTheSchemeCheck_AndStayApartFromTheirPage()
    {
        var shell = new FakeShell();
        var service = new FixedTable(
            shell,
            ("ms-settings:sound", "Sound", "Settings", "audio"),
            ("ms-settings:sound#mono", "Mono audio", "Settings › Sound", string.Empty),
            ("ms-settings:sound#mono", "Duplicate", "Settings › Sound", string.Empty),
            ("https://example.com/#mono", "Elsewhere", "Settings", string.Empty),
            ("#ms-settings:sound", "No page", "Settings", string.Empty));

        var rows = Load(service);

        CollectionAssert.AreEqual(new[] { "Sound", "Mono audio" }, rows.Select(p => p.Title).ToArray());
        Assert.AreEqual(0, rows[1].Keywords.Count);
        await service.OpenAsync(rows[1], CancellationToken.None);
        Assert.AreEqual("ms-settings:sound", shell.OpenedUrls.Single().OriginalString);
        Assert.AreEqual(LaunchStatus.Failed, (await service.OpenAsync(new SystemSettingsPage("ms-settings:sound#other", "Other", "Settings", []), CancellationToken.None)).Status);
    }

    [TestMethod]
    public async Task PagesKeynovaDidNotList_AreNotOpened()
    {
        var shell = new FakeShell();
        var service = new WindowsSystemSettings(shell);

        var result = await service.OpenAsync(new SystemSettingsPage("ms-settings:evil", "Evil", "Settings", []), CancellationToken.None);

        Assert.AreEqual(LaunchStatus.Failed, result.Status);
        Assert.AreEqual(0, shell.OpenedUrls.Count);
    }

    [TestMethod]
    public async Task WithoutAnImplementation_NothingIsOffered()
    {
        var service = new NoSystemSettings();

        Assert.IsFalse(service.IsSupported);
        Assert.IsNotNull(service.UnavailableReason);
        Assert.AreEqual(0, Load(service).Count);
        Assert.AreEqual(LaunchStatus.Failed, (await service.OpenAsync(new SystemSettingsPage("x", "X", "Y", []), CancellationToken.None)).Status);
    }
}

[TestClass]
public sealed class LinuxSystemSettingsTests
{
    private sealed class Runner : IProcessRunner
    {
        public List<(string Program, string[] Arguments)> Started { get; } = [];

        public void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory) => Started.Add((program, arguments.ToArray()));

        public (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout) => (0, string.Empty);
    }

    private sealed class Folders : IDisposable
    {
        public Folders()
        {
            Root = Path.Combine(Path.GetTempPath(), "keynova-settings-" + Guid.NewGuid().ToString("n"));
            User = Directory.CreateDirectory(Path.Combine(Root, "user")).FullName;
            System = Directory.CreateDirectory(Path.Combine(Root, "system")).FullName;
            Bin = Directory.CreateDirectory(Path.Combine(Root, "bin")).FullName;
            foreach (var program in new[] { "gnome-control-center", "systemsettings" })
            {
                var file = Path.Combine(Bin, program);
                File.WriteAllText(file, "#!/bin/sh\n");
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }
        }

        public string Root { get; }

        public string User { get; }

        public string System { get; }

        public string Bin { get; }

        public void Write(string folder, string name, string content) => File.WriteAllText(Path.Combine(folder, name), "[Desktop Entry]\nType=Application\n" + content);

        public LinuxSystemSettings Service(Runner runner, params string[] desktops) =>
            new(runner, new LinuxSession(false, true, desktops), [User, System], Bin, "de_DE.UTF-8");

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static Folders Create()
    {
        var folders = new Folders();
        folders.Write(folders.System, "gnome-wifi-panel.desktop",
            "Name=Wi-Fi\nName[de]=WLAN\nKeywords=Network;Wireless;\nExec=gnome-control-center wifi\nNoDisplay=true\nOnlyShowIn=GNOME;Unity;\n");
        folders.Write(folders.System, "gnome-display-panel.desktop",
            "Name=Displays\nExec=gnome-control-center display\nNoDisplay=true\nOnlyShowIn=GNOME;\n");
        folders.Write(folders.System, "gnome-hidden-panel.desktop",
            "Name=Hidden\nExec=gnome-control-center hidden\nNoDisplay=true\nOnlyShowIn=GNOME;\n");
        folders.Write(folders.System, "gnome-missing-panel.desktop",
            "Name=Missing\nExec=not-installed-control-center missing\nOnlyShowIn=GNOME;\n");
        folders.Write(folders.System, "kcm_kscreen.desktop",
            "Name=Display Configuration\nX-KDE-Keywords=Monitor,Resolution,Screen\nExec=systemsettings kcm_kscreen\nNoDisplay=true\nOnlyShowIn=KDE;\n");
        folders.Write(folders.System, "org.gnome.Nautilus.desktop", "Name=Files\nExec=nautilus\n");

        // The user's copy hides the system panel.
        folders.Write(folders.User, "gnome-hidden-panel.desktop", "Name=Hidden\nHidden=true\n");
        return folders;
    }

    [TestMethod]
    public void GnomePanels_AreReadFromTheirDesktopFiles()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Settings panels are found the Linux way.");
        }

        using var folders = Create();
        var service = folders.Service(new Runner(), "ubuntu", "GNOME");

        var pages = service.Scan(CancellationToken.None).Where(p => !p.Id.Contains('#', StringComparison.Ordinal)).ToArray();

        CollectionAssert.AreEqual(new[] { "Displays", "WLAN" }, pages.Select(p => p.Title).ToArray(),
            "translated names; other desktops' panels, hidden ones, apps and panels whose program is missing are left out");
        var wifi = pages.Single(p => p.Title == "WLAN");
        Assert.AreEqual("gnome-wifi-panel.desktop", wifi.Id);
        Assert.AreEqual("Settings", wifi.Location);
        CollectionAssert.AreEqual(new[] { "Network", "Wireless" }, wifi.Keywords.ToArray());
    }

    [TestMethod]
    public async Task KdeModules_KeepTheirCommaSeparatedKeywords_AndOpenInSystemSettings()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Settings panels are found the Linux way.");
        }

        using var folders = Create();
        var runner = new Runner();
        var service = folders.Service(runner, "KDE");

        var pages = await service.LoadPagesAsync(CancellationToken.None);
        var display = pages.Single(p => !p.Id.Contains('#', StringComparison.Ordinal));
        var result = await service.OpenAsync(display, CancellationToken.None);

        Assert.AreEqual("Display Configuration", display.Title);
        Assert.AreEqual("System Settings", display.Location);
        CollectionAssert.AreEqual(new[] { "Monitor", "Resolution", "Screen" }, display.Keywords.ToArray());
        Assert.AreEqual(LaunchStatus.Success, result.Status);
        Assert.AreEqual(Path.Combine(folders.Bin, "systemsettings"), runner.Started.Single().Program, "the program found on PATH, never a shell");
        CollectionAssert.AreEqual(new[] { "kcm_kscreen" }, runner.Started.Single().Arguments);
    }

    [TestMethod]
    public async Task SettingsOnAGnomePanel_FollowThePanels_AndOpenTheirPanel()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Settings panels are found the Linux way.");
        }

        using var folders = Create();
        folders.Write(folders.System, "gnome-keyboard-panel.desktop",
            "Name=Keyboard\nName[de]=Tastatur\nExec=gnome-control-center keyboard\nNoDisplay=true\nOnlyShowIn=GNOME;\n");
        var runner = new Runner();
        var service = folders.Service(runner, "GNOME");

        var pages = await service.LoadPagesAsync(CancellationToken.None);

        var firstSetting = pages.Select((p, i) => (p, i)).First(x => x.p.Id.Contains('#', StringComparison.Ordinal)).i;
        Assert.AreEqual(3, firstSetting, "the three panels come first");
        Assert.IsTrue(pages.Skip(firstSetting).All(p => p.Id.Contains('#', StringComparison.Ordinal)));
        Assert.AreEqual(pages.Count, pages.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count(), "IDs are unique");
        Assert.IsFalse(pages.Any(p => p.Id.StartsWith("gnome-hidden-panel.desktop", StringComparison.Ordinal) || p.Id.StartsWith("gnome-missing-panel.desktop", StringComparison.Ordinal)),
            "no settings for a panel that isn't offered");
        var screenshot = pages.Single(p => p.Title == "Take a screenshot interactively");
        Assert.AreEqual("gnome-keyboard-panel.desktop#screenshot-ui", screenshot.Id);
        Assert.AreEqual("Settings › Tastatur", screenshot.Location, "under the panel's translated name");
        CollectionAssert.Contains(screenshot.Keywords.ToArray(), "print");
        Assert.AreEqual("Settings › Displays", pages.Single(p => p.Id == "gnome-display-panel.desktop#night-light").Location);

        var found = (await new Keynova.Extensions.BuiltIn.SystemSettingsLibrary(folders.Service(runner, "GNOME")).GetAsync()).Index.Search("print", 3);
        Assert.AreEqual("Take a screenshot", found[0].Item.Title, "typing \"print\" finds what the Print key does; the shortest name first");
        CollectionAssert.Contains(found.Select(h => h.Item.Title).ToArray(), "Take a screenshot interactively");

        var result = await service.OpenAsync(screenshot, CancellationToken.None);

        Assert.AreEqual(LaunchStatus.Success, result.Status);
        Assert.AreEqual(Path.Combine(folders.Bin, "gnome-control-center"), runner.Started.Single().Program);
        CollectionAssert.AreEqual(new[] { "keyboard" }, runner.Started.Single().Arguments, "the panel opens: there is no address for one setting");
        Assert.AreEqual(LaunchStatus.Failed, (await service.OpenAsync(new SystemSettingsPage("gnome-keyboard-panel.desktop#made-up", "X", "Settings", []), CancellationToken.None)).Status);
    }

    [TestMethod]
    public async Task SettingsOnAKdeModule_AndABudgiePanel_UseTheirOwnTables()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Settings panels are found the Linux way.");
        }

        using var folders = Create();
        folders.Write(folders.System, "kcm_keys.desktop", "Name=Shortcuts\nExec=systemsettings kcm_keys\nNoDisplay=true\nOnlyShowIn=KDE;\n");
        folders.Write(folders.System, "kcm_.desktop", "Name=Nameless\nExec=systemsettings kcm_\nOnlyShowIn=KDE;\n");
        folders.Write(folders.System, "budgie-power-panel.desktop", "Name=Power\nExec=gnome-control-center power\nOnlyShowIn=Budgie;\n");
        var runner = new Runner();

        var kde = await folders.Service(runner, "KDE").LoadPagesAsync(CancellationToken.None);
        var budgie = await folders.Service(runner, "Budgie").LoadPagesAsync(CancellationToken.None);

        var spectacle = kde.Single(p => p.Title == "Launch Spectacle");
        Assert.AreEqual("kcm_keys.desktop#spectacle", spectacle.Id);
        Assert.AreEqual("System Settings › Shortcuts", spectacle.Location);
        CollectionAssert.Contains(spectacle.Keywords.ToArray(), "print");
        Assert.AreEqual("System Settings › Display Configuration", kde.Single(p => p.Id == "kcm_kscreen.desktop#adaptive-sync").Location);
        Assert.IsFalse(kde.Any(p => p.Id.StartsWith("kcm_.desktop#", StringComparison.Ordinal)));
        Assert.IsFalse(kde.Any(p => p.Title == "Night Light"), "GNOME's settings stay with GNOME's panels");
        Assert.AreEqual("Budgie Control Center › Power", budgie.Single(p => p.Id == "budgie-power-panel.desktop#mode").Location);
    }

    [TestMethod]
    public void TheSettingsTables_HaveUniqueNamesPerPanel_AndSingleWordKeywords()
    {
        foreach (var (panel, rows) in LinuxPanelSettings.Gnome.Concat(LinuxPanelSettings.Kde))
        {
            Assert.AreEqual(rows.Length, rows.Select(r => r.Name).Distinct(StringComparer.Ordinal).Count(), panel);
            Assert.IsTrue(rows.All(r => r.Name.Length > 0 && !r.Name.Contains('#', StringComparison.Ordinal) && r.Title.Trim() == r.Title && r.Title.Length > 0), panel);
        }

        Assert.IsTrue(LinuxPanelSettings.Gnome.Values.Sum(r => r.Length) >= 80);
        Assert.IsTrue(LinuxPanelSettings.Kde.Values.Sum(r => r.Length) >= 80);
    }

    [TestMethod]
    public async Task WithoutADesktopSession_NothingIsRead()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Settings panels are found the Linux way.");
        }

        using var folders = Create();
        var runner = new Runner();
        var service = folders.Service(runner);

        var pending = service.LoadPagesAsync(CancellationToken.None);

        Assert.IsFalse(service.IsSupported);
        Assert.IsNotNull(service.UnavailableReason);
        Assert.IsTrue(pending.IsCompletedSuccessfully);
        Assert.AreEqual(0, pending.Result.Count);
        Assert.AreEqual(LaunchStatus.Failed, (await service.OpenAsync(new SystemSettingsPage("gnome-wifi-panel.desktop", "Wi-Fi", "Settings", []), CancellationToken.None)).Status,
            "only pages that were listed can be opened");
        Assert.AreEqual(0, runner.Started.Count);
    }
}
