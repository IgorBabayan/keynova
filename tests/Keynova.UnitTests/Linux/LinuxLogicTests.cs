using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Linux;
using Keynova.Platform.Linux.Desktop;
using Keynova.Platform.Linux.Icons;
using Keynova.Platform.Linux.X11;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Linux;

[TestClass]
public sealed class DesktopEntryTests
{
    private const string Firefox = """
        # comment
        [Desktop Entry]
        Version=1.0
        Type=Application
        Name=Firefox Web Browser
        Name[uk]=Веб-браузер Firefox
        Name[pt_BR]=Navegador Firefox
        GenericName=Web Browser
        Comment=Browse the World Wide Web
        Keywords=Internet;WWW;Browser;Web\;Explorer;
        Exec=firefox %u
        Icon=firefox
        Terminal=false
        Categories=GNOME;GTK;Network;WebBrowser;
        StartupWMClass=firefox

        [Desktop Action new-window]
        Name=Open a New Window
        Exec=firefox --new-window %u
        """;

    [TestMethod]
    public void TheMainGroup_IsRead_AndActionsIgnored()
    {
        var entry = DesktopEntry.Parse(Firefox)!;

        Assert.AreEqual("Application", entry.Type);
        Assert.AreEqual("firefox %u", entry.Exec, "the action's Exec must not replace the main one");
        Assert.AreEqual("firefox", entry.Icon);
        Assert.IsFalse(entry.Terminal);
        CollectionAssert.AreEqual(new[] { "Internet", "WWW", "Browser", "Web;Explorer" }, entry.GetList("Keywords").ToArray(), "an escaped semicolon is part of the item");
        CollectionAssert.Contains(entry.Categories.ToArray(), "WebBrowser");
    }

    [TestMethod]
    [DataRow("uk_UA.UTF-8", "Веб-браузер Firefox")]
    [DataRow("pt_BR.UTF-8", "Navegador Firefox")]
    [DataRow("pt_PT.UTF-8", "Firefox Web Browser")]
    [DataRow("C", "Firefox Web Browser")]
    [DataRow(null, "Firefox Web Browser")]
    public void Names_AreLocalized(string? locale, string expected)
    {
        Assert.AreEqual(expected, DesktopEntry.Parse(Firefox)!.GetLocalized("Name", locale));
    }

    [TestMethod]
    public void Escapes_AreDecoded()
    {
        Assert.AreEqual("a b\nc\td\\e", DesktopEntry.Unescape(@"a\sb\nc\td\\e"));
    }

    [TestMethod]
    public void NotADesktopFile_IsRejected()
    {
        Assert.IsNull(DesktopEntry.Parse("[Something Else]\nName=x"));
    }

    [TestMethod]
    public void ShowIn_FollowsTheCurrentDesktop()
    {
        var gnomeOnly = DesktopEntry.Parse("[Desktop Entry]\nOnlyShowIn=GNOME;Unity;")!;
        var notKde = DesktopEntry.Parse("[Desktop Entry]\nNotShowIn=KDE;")!;

        Assert.IsTrue(gnomeOnly.IsShownIn(["ubuntu", "GNOME"]));
        Assert.IsFalse(gnomeOnly.IsShownIn(["KDE"]));
        Assert.IsFalse(notKde.IsShownIn(["KDE"]));
        Assert.IsTrue(notKde.IsShownIn([]));
    }

    [TestMethod]
    public void Entries_BecomeApplications()
    {
        var entry = DesktopEntry.Parse(Firefox)!;

        var app = DesktopApplications.ToApp("firefox.desktop", "/usr/share/applications/firefox.desktop", entry, ["GNOME"], "en_US.UTF-8", path: "/nonexistent")!;

        Assert.AreEqual("xdg:firefox.desktop", app.Id);
        Assert.AreEqual("Firefox Web Browser", app.DisplayName);
        Assert.AreEqual("/usr/share/applications/firefox.desktop", app.LaunchTarget);
        Assert.AreEqual("Browse the World Wide Web", app.Description);
        Assert.AreEqual("firefox", app.IconPath);
        Assert.AreEqual(ApplicationSource.DesktopEntry, app.Source);
        CollectionAssert.Contains(app.Keywords.ToArray(), "Web Browser", "GenericName is searchable");
        Assert.IsNull(app.ExecutablePath, "firefox isn't on this PATH");
    }

    [TestMethod]
    [DataRow("NoDisplay=true")]
    [DataRow("Hidden=true")]
    [DataRow("Type=Link")]
    [DataRow("TryExec=/definitely/not/installed")]
    [DataRow("OnlyShowIn=KDE;")]
    public void SomeEntries_AreNotApplicationsToShow(string extra)
    {
        var type = extra.StartsWith("Type=", StringComparison.Ordinal) ? string.Empty : "Type=Application\n";
        var entry = DesktopEntry.Parse($"[Desktop Entry]\n{type}Name=X\nExec=x\n{extra}")!;

        Assert.IsNull(DesktopApplications.ToApp("x.desktop", "/x.desktop", entry, ["GNOME"], null));
    }
}

[TestClass]
public sealed class ExecLineTests
{
    [TestMethod]
    [DataRow("firefox %u", new[] { "firefox" })]
    [DataRow("code --unity-launch %F", new[] { "code", "--unity-launch" })]
    [DataRow("\"/opt/My App/app\" --flag", new[] { "/opt/My App/app", "--flag" })]
    [DataRow("sh -c \"echo \\\"hi\\\" \\$HOME\"", new[] { "sh", "-c", "echo \"hi\" $HOME" })]
    [DataRow("app --progress=100%%", new[] { "app", "--progress=100%" })]
    [DataRow("app  --a   --b", new[] { "app", "--a", "--b" })]
    [DataRow("app \"\"", new[] { "app", "" })]
    public void ExecLines_SplitIntoArguments(string exec, string[] expected)
    {
        CollectionAssert.AreEqual(expected, ExecLine.Parse(exec)!.ToArray());
    }

    [TestMethod]
    public void FieldCodes_AreExpanded()
    {
        var arguments = ExecLine.Parse("app %i --title=%c --file %k", name: "My App", icon: "my-icon", desktopFile: "/apps/my.desktop")!;

        CollectionAssert.AreEqual(new[] { "app", "--icon", "my-icon", "--title=My App", "--file", "/apps/my.desktop" }, arguments.ToArray());
        CollectionAssert.AreEqual(new[] { "app" }, ExecLine.Parse("app %i")!.ToArray(), "%i without an icon is dropped");
    }

    [TestMethod]
    [DataRow("app \"unterminated")]
    [DataRow("")]
    [DataRow("   ")]
    public void BadLines_AreRejected(string exec)
    {
        Assert.IsNull(ExecLine.Parse(exec));
    }

    [TestMethod]
    public void ShellSyntax_IsNeverInterpreted()
    {
        CollectionAssert.AreEqual(new[] { "app", ";", "rm", "-rf", "~" }, ExecLine.Parse("app ; rm -rf ~")!.ToArray(), "passed as plain arguments, no shell runs");
    }
}

[TestClass]
public sealed class LinuxSessionTests
{
    private static Func<string, string?> Env(params (string Key, string Value)[] values) =>
        key => values.FirstOrDefault(v => v.Key == key).Value;

    [TestMethod]
    public void Sessions_AreDetected()
    {
        var x11 = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "x11"), ("DISPLAY", ":0"), ("XDG_CURRENT_DESKTOP", "ubuntu:GNOME")));
        Assert.IsTrue(x11.IsX11);
        CollectionAssert.AreEqual(new[] { "ubuntu", "GNOME" }, x11.Desktops.ToArray());

        var wayland = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "wayland"), ("DISPLAY", ":0"), ("WAYLAND_DISPLAY", "wayland-0")));
        Assert.IsTrue(wayland.IsWayland);
        Assert.IsFalse(wayland.IsX11, "XWayland is not an X11 session");

        Assert.IsTrue(LinuxSession.Detect(Env(("WAYLAND_DISPLAY", "wayland-0"))).IsWayland);
        Assert.IsFalse(LinuxSession.Detect(Env()).IsX11);
    }

    [TestMethod]
    public void StaleWaylandEnvironment_InAnX11Desktop_IsX11()
    {
        // Cutefish runs on X11; a Wayland claim inherited from elsewhere must not switch global shortcuts off.
        var env = Env(("XDG_SESSION_TYPE", "wayland"), ("DISPLAY", ":0"), ("XDG_RUNTIME_DIR", "/run/user/1000"), ("XDG_CURRENT_DESKTOP", "Cutefish"));
        var session = LinuxSession.Detect(env, _ => false);
        Assert.IsTrue(session.IsX11);
        Assert.IsFalse(session.IsWayland);

        var leftover = LinuxSession.Detect(Env(("DISPLAY", ":0"), ("WAYLAND_DISPLAY", "wayland-1"), ("XDG_RUNTIME_DIR", "/run/user/1000")), _ => false);
        Assert.IsTrue(leftover.IsX11);
    }

    [TestMethod]
    public void WaylandSession_IsConfirmedByItsSocket()
    {
        // Joined the way the host OS joins paths, so the check also runs on Windows agents ("\" separator).
        var socket = Path.Combine("/run/user/1000", "wayland-0");
        var checkedPaths = new List<string>();
        var session = LinuxSession.Detect(
            Env(("XDG_SESSION_TYPE", "wayland"), ("DISPLAY", ":0"), ("XDG_RUNTIME_DIR", "/run/user/1000")),
            path => { checkedPaths.Add(path); return path == socket; });
        Assert.IsTrue(session.IsWayland);
        CollectionAssert.AreEqual(new[] { socket }, checkedPaths, "wayland-0 is the default display");

        Assert.IsTrue(LinuxSession.Detect(Env(("WAYLAND_DISPLAY", "/tmp/wl"), ("DISPLAY", ":0")), path => path == "/tmp/wl").IsWayland, "absolute socket paths are used as is");
        Assert.IsTrue(LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "wayland"), ("DISPLAY", ":0")), _ => false).IsWayland, "without XDG_RUNTIME_DIR the socket can't be checked");
        Assert.IsTrue(LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "wayland"), ("XDG_RUNTIME_DIR", "/run/user/1000")), _ => false).IsWayland, "no X display to fall back to");
    }

    [TestMethod]
    public void WaylandMessage_NamesTheCombinationTheLinuxWay()
    {
        var message = X11HotkeyService.WaylandMessage(Shortcut.Parse("Meta+Space"));
        StringAssert.Contains(message, "Super + Space");
        StringAssert.Contains(message, "keynova --toggle");
    }

    [TestMethod]
    public void Keys_MapToKeysyms()
    {
        Assert.AreEqual(0x20u, X11Keys.Keysym("Space"));
        Assert.AreEqual((uint)'r', X11Keys.Keysym("R"));
        Assert.AreEqual((uint)'5', X11Keys.Keysym("5"));
        Assert.AreEqual(0xffbeu, X11Keys.Keysym("F1"));
        Assert.AreEqual(0xffc9u, X11Keys.Keysym("F12"));
        Assert.AreEqual(0xff0du, X11Keys.Keysym("Enter"));
        Assert.IsNull(X11Keys.Keysym("NoSuchKey"));
        Assert.AreEqual(X11Keys.ControlMask | X11Keys.Mod1Mask | X11Keys.Mod4Mask | X11Keys.ShiftMask,
            X11Keys.Modifiers(ShortcutModifiers.Control | ShortcutModifiers.Alt | ShortcutModifiers.Meta | ShortcutModifiers.Shift));
        Assert.HasCount(4, X11Keys.IgnoredCombinations);
    }

    [TestMethod]
    public void WaylandHotkeys_ExplainTheAlternative()
    {
        using var service = new X11HotkeyService(session: new LinuxSession(true, true, []));

        var result = service.Register("x", Shortcut.Parse("Alt+Space"), () => { });

        Assert.IsFalse(service.IsSupported);
        Assert.AreEqual(HotkeyRegistrationStatus.Unsupported, result.Status);
        StringAssert.Contains(result.Error, "keynova --toggle");
    }

    [TestMethod]
    public void Capabilities_DependOnTheSession()
    {
        var wayland = new LinuxCapabilityService(new LinuxSession(true, true, [])).GetCapabilities().ToDictionary(c => c.Id);
        var x11 = new LinuxCapabilityService(new LinuxSession(false, true, [])).GetCapabilities().ToDictionary(c => c.Id);

        Assert.AreEqual(CapabilityStatus.Unavailable, wayland[CapabilityIds.GlobalHotkeys].Status);
        StringAssert.Contains(wayland[CapabilityIds.GlobalHotkeys].Detail, "keynova --toggle");
        Assert.AreEqual(CapabilityStatus.Available, x11[CapabilityIds.GlobalHotkeys].Status);
        Assert.AreEqual(CapabilityStatus.Available, x11[CapabilityIds.ClipboardHistory].Status);
        Assert.AreEqual(CapabilityStatus.Available, x11[CapabilityIds.WindowSwitcher].Status);
        Assert.AreEqual(CapabilityStatus.Available, wayland[CapabilityIds.Processes].Status, "signals work on Wayland too");
        Assert.AreEqual(CapabilityStatus.Unavailable, wayland[CapabilityIds.WindowSwitcher].Status);
        StringAssert.Contains(wayland[CapabilityIds.WindowSwitcher].Detail, "X11");
        Assert.AreEqual(CapabilityStatus.Unavailable, x11[CapabilityIds.Elevation].Status, "never offered");
        Assert.AreEqual("Linux (Wayland)", new LinuxCapabilityService(new LinuxSession(true, false, [])).PlatformName);
        Assert.AreEqual(CapabilityStatus.Unavailable, x11[CapabilityIds.AlertSound].Status, "no sound service, nothing promised");
        StringAssert.Contains(x11[CapabilityIds.AlertSound].Detail, "libcanberra");
    }
}

[TestClass]
public sealed class LinuxServiceTests
{
    private sealed class Runner : IProcessRunner
    {
        public List<(string Program, string[] Arguments)> Started { get; } = [];

        public List<(string Program, string[] Arguments)> Ran { get; } = [];

        public Func<string, string[], (int, string)> Answer { get; set; } = (_, _) => (0, string.Empty);

        public void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory) => Started.Add((program, arguments.ToArray()));

        public (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            Ran.Add((program, arguments.ToArray()));
            return Answer(program, arguments.ToArray());
        }
    }

    /// <summary>A PATH folder with fake executables of the given names.</summary>
    private sealed class FakePath : IDisposable
    {
        public FakePath(params string[] programs)
        {
            Directory = Path.Combine(Path.GetTempPath(), "keynova-path-" + Guid.NewGuid().ToString("n"));
            System.IO.Directory.CreateDirectory(Directory);
            foreach (var program in programs)
            {
                var file = Path.Combine(Directory, program);
                File.WriteAllText(file, "#!/bin/sh\n");
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }
        }

        public string Directory { get; }

        public string Program(string name) => Path.Combine(Directory, name);

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }

    [TestMethod]
    public void Autostart_WritesALoginEntryThatRoundTrips()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("XDG autostart is Linux-only.");
        }

        var home = Path.Combine(Path.GetTempPath(), "keynova-home-" + Guid.NewGuid().ToString("n"));
        try
        {
            IReadOnlyList<string> command = ["/opt/Key nova/keynova", "--hide"];
            var service = new LinuxAutoStartService(command, key => key == "HOME" ? home : null);
            Assert.IsFalse(service.IsEnabled());

            service.SetEnabled(true);
            Assert.IsTrue(service.IsEnabled());
            var content = File.ReadAllText(Path.Combine(home, ".config", "autostart", "keynova.desktop"));
            StringAssert.Contains(content, "Exec=\"/opt/Key nova/keynova\" --hide");
            StringAssert.Contains(content, "X-GNOME-Autostart-enabled=true");

            Assert.IsFalse(new LinuxAutoStartService(["/other/keynova", "--hide"], key => key == "HOME" ? home : null).IsEnabled(), "another copy's entry is not ours");

            service.SetEnabled(false);
            Assert.IsFalse(service.IsEnabled());
            Assert.IsFalse(File.Exists(service.FilePath));
        }
        finally
        {
            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [TestMethod]
    [DataRow("plain")]
    [DataRow("with space")]
    [DataRow("quote\"inside")]
    [DataRow("back\\slash")]
    [DataRow("dollar$HOME")]
    [DataRow("tick`x`")]
    public void ExecQuoting_SurvivesParsing(string argument)
    {
        var value = LinuxAutoStartService.ToExec(["/usr/bin/keynova", argument]);

        CollectionAssert.AreEqual(new[] { "/usr/bin/keynova", argument }, ExecLine.Parse(DesktopEntry.Unescape(value))!.ToArray());
    }

    [TestMethod]
    public void AutostartCommand_UsesTheDotnetHostWhenNeeded()
    {
        CollectionAssert.AreEqual(new[] { "/usr/bin/dotnet", "/opt/keynova/keynova.dll", "--hide" }, LinuxAutoStartService.BuildCommand("/usr/bin/dotnet", "/opt/keynova/keynova.dll", _ => null).ToArray());
        CollectionAssert.AreEqual(new[] { "/opt/keynova/keynova", "--hide" }, LinuxAutoStartService.BuildCommand("/opt/keynova/keynova", "/opt/keynova/keynova.dll", _ => null).ToArray());
    }

    [TestMethod]
    public void ApplicationMenu_AddsAnEntryAndIconThatRoundTrip()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("XDG application menus are Linux-only.");
        }

        var home = Path.Combine(Path.GetTempPath(), "keynova-home-" + Guid.NewGuid().ToString("n"));
        try
        {
            IReadOnlyList<string> program = ["/home/u/Apps/Key nova.AppImage"];
            var service = new LinuxApplicationMenuService(program, key => key == "HOME" ? home : null);
            Assert.IsFalse(service.IsEnabled());

            service.SetEnabled(true);

            Assert.IsTrue(service.IsEnabled());
            Assert.AreEqual(Path.Combine(home, ".local", "share", "applications", "keynova.desktop"), service.FilePath);
            var entry = DesktopEntry.Load(service.FilePath)!;
            CollectionAssert.AreEqual(program.ToArray(), ExecLine.Parse(entry.Exec!)!.ToArray());
            Assert.AreEqual("keynova", entry.Icon);
            Assert.IsFalse(entry.Terminal);
            CollectionAssert.AreEqual(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, File.ReadAllBytes(Path.Combine(home, ".local", "share", "icons", "hicolor", "512x512", "apps", "keynova.png"))[..4]);
            Assert.IsFalse(Directory.EnumerateFiles(home, "*.tmp", SearchOption.AllDirectories).Any(), "no temporary files are left behind");

            Assert.IsFalse(new LinuxApplicationMenuService(["/other/keynova"], key => key == "HOME" ? home : null).IsEnabled(), "another copy's entry is not ours");

            service.SetEnabled(false);

            Assert.IsFalse(service.IsEnabled());
            Assert.IsFalse(File.Exists(service.FilePath));
            Assert.IsFalse(File.Exists(service.IconPath));
            service.SetEnabled(false);
        }
        finally
        {
            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [TestMethod]
    public void ApplicationMenu_UsesXdgDataHomeOnlyWhenAbsolute()
    {
        var absolute = new LinuxApplicationMenuService(["/opt/keynova/keynova"], key => key switch { "XDG_DATA_HOME" => "/data", "HOME" => "/home/u", _ => null });
        var relative = new LinuxApplicationMenuService(["/opt/keynova/keynova"], key => key switch { "XDG_DATA_HOME" => "data", "HOME" => "/home/u", _ => null });

        Assert.AreEqual(Path.Combine("/data", "applications", "keynova.desktop"), absolute.FilePath);
        Assert.AreEqual(Path.Combine("/data", "icons", "hicolor", "512x512", "apps", "keynova.png"), absolute.IconPath);
        Assert.AreEqual(Path.Combine("/home/u", ".local", "share", "applications", "keynova.desktop"), relative.FilePath);
    }

    [TestMethod]
    public void ApplicationMenu_HiddenOrForeignEntriesAreNotOurs()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("XDG application menus are Linux-only.");
        }

        var home = Path.Combine(Path.GetTempPath(), "keynova-home-" + Guid.NewGuid().ToString("n"));
        try
        {
            var service = new LinuxApplicationMenuService(["/opt/keynova/keynova"], key => key == "HOME" ? home : null);
            Directory.CreateDirectory(Path.GetDirectoryName(service.FilePath)!);
            File.WriteAllText(service.FilePath, LinuxApplicationMenuService.Content(["/opt/keynova/keynova"]) + "Hidden=true\n");

            Assert.IsFalse(service.IsEnabled(), "a hidden entry is a removed one");

            service.SetEnabled(true);

            Assert.IsTrue(service.IsEnabled(), "turning it on replaces the hidden entry");
        }
        finally
        {
            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [TestMethod]
    public void ApplicationMenu_FailsClearlyWithoutAnIcon()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("XDG application menus are Linux-only.");
        }

        var home = Path.Combine(Path.GetTempPath(), "keynova-home-" + Guid.NewGuid().ToString("n"));
        try
        {
            var service = new LinuxApplicationMenuService(["/opt/keynova/keynova"], key => key == "HOME" ? home : null, icon: () => null);

            Assert.ThrowsExactly<FileNotFoundException>(() => service.SetEnabled(true));
            Assert.IsFalse(File.Exists(service.FilePath), "no entry without its icon");
        }
        finally
        {
            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [TestMethod]
    public void LaunchProgram_HasNoOptions()
    {
        CollectionAssert.AreEqual(new[] { "/usr/bin/dotnet", "/opt/keynova/keynova.dll" }, LinuxAutoStartService.BuildProgram("/usr/bin/dotnet", "/opt/keynova/keynova.dll", _ => null).ToArray());
        CollectionAssert.AreEqual(new[] { "/opt/keynova/keynova" }, LinuxAutoStartService.BuildProgram("/opt/keynova/keynova", "/opt/keynova/keynova.dll", _ => null).ToArray());

        var appImage = new Dictionary<string, string?> { ["APPIMAGE"] = "/home/u/Apps/keynova-x86_64.AppImage", ["APPDIR"] = "/tmp/.mount_keynovA1b2" };
        CollectionAssert.AreEqual(
            new[] { "/home/u/Apps/keynova-x86_64.AppImage" },
            LinuxAutoStartService.BuildProgram("/tmp/.mount_keynovA1b2/usr/lib/keynova/keynova", null, name => appImage.GetValueOrDefault(name)).ToArray());
    }

    [TestMethod]
    public void AutostartCommand_PointsAtTheAppImageFile()
    {
        var appImage = new Dictionary<string, string?> { ["APPIMAGE"] = "/home/u/Apps/keynova-x86_64.AppImage", ["APPDIR"] = "/tmp/.mount_keynovA1b2" };

        CollectionAssert.AreEqual(
            new[] { "/home/u/Apps/keynova-x86_64.AppImage", "--hide" },
            LinuxAutoStartService.BuildCommand("/tmp/.mount_keynovA1b2/usr/lib/keynova/keynova", null, name => appImage.GetValueOrDefault(name)).ToArray());

        // Started by some other AppImage: its variables are inherited, but this program isn't inside it.
        CollectionAssert.AreEqual(
            new[] { "/opt/keynova/keynova", "--hide" },
            LinuxAutoStartService.BuildCommand("/opt/keynova/keynova", null, name => appImage.GetValueOrDefault(name)).ToArray());
    }

    [TestMethod]
    public async Task Power_GoesThroughSystemd()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var path = new FakePath("loginctl", "systemctl");
        var runner = new Runner();
        Func<string, string?> env = key => key switch { "PATH" => path.Directory, "XDG_SESSION_ID" => "c2", _ => null };
        var power = new LinuxPowerService(runner, env, _ => true);

        Assert.IsTrue(Enum.GetValues<PowerAction>().All(power.IsSupported));
        await power.ExecuteAsync(PowerAction.Lock, CancellationToken.None);
        await power.ExecuteAsync(PowerAction.SignOut, CancellationToken.None);
        await power.ExecuteAsync(PowerAction.ShutDown, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "lock-session", "c2" }, runner.Ran[0].Arguments);
        CollectionAssert.AreEqual(new[] { "terminate-session", "c2" }, runner.Ran[1].Arguments);
        CollectionAssert.AreEqual(new[] { "poweroff" }, runner.Ran[2].Arguments);
        Assert.AreEqual(path.Program("systemctl"), runner.Ran[2].Program);

        runner.Answer = (_, _) => (1, "Access denied");
        var refused = await power.ExecuteAsync(PowerAction.Restart, CancellationToken.None);
        Assert.AreEqual("Access denied", refused.Error);

        var noSystemd = new LinuxPowerService(runner, env, _ => false);
        Assert.IsFalse(noSystemd.IsSupported(PowerAction.Sleep));
        Assert.IsFalse(new LinuxPowerService(runner, key => key == "PATH" ? path.Directory : null, _ => true).IsSupported(PowerAction.SignOut), "no session to end");
    }

    [TestMethod]
    public void AlertSound_UsesTheSoundThemeThroughLibcanberra_OffTheCallersThread()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var path = new FakePath("canberra-gtk-play", "pw-play");
        var runner = new Runner();
        var queued = new List<Action>();
        var sound = new LinuxAlertSoundService(runner, key => key == "PATH" ? path.Directory : null, _ => true, queued.Add);

        Assert.IsTrue(sound.IsSupported);
        sound.Play();
        Assert.IsEmpty(runner.Started, "forking waits for the thread pool");

        queued.Single()();
        Assert.HasCount(1, runner.Started);
        Assert.AreEqual(path.Program("canberra-gtk-play"), runner.Started[0].Program);
        CollectionAssert.Contains(runner.Started[0].Arguments, "--id=alarm-clock-elapsed");

        var capability = new LinuxCapabilityService(new LinuxSession(false, true, []), sound: sound).GetCapabilities().Single(c => c.Id == CapabilityIds.AlertSound);
        Assert.AreEqual(CapabilityStatus.Available, capability.Status);
        StringAssert.Contains(capability.Detail, "libcanberra");
    }

    [TestMethod]
    public void AlertSound_WithoutLibcanberra_PlaysTheFreedesktopThemesFile()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var path = new FakePath("paplay", "pw-play");
        var runner = new Runner();
        var checkedFiles = new List<string>();
        Func<string, string?> env = key => key switch { "PATH" => path.Directory, "HOME" => "/home/igor", "XDG_DATA_DIRS" => "/opt/share:/usr/share", _ => null };
        var sound = new LinuxAlertSoundService(runner, env, file =>
        {
            checkedFiles.Add(file);
            return file.StartsWith("/usr/share/", StringComparison.Ordinal);
        }, work => work());

        sound.Play();
        sound.Play();

        const string File = "/usr/share/sounds/freedesktop/stereo/alarm-clock-elapsed.oga";
        Assert.HasCount(2, runner.Started);
        Assert.AreEqual(path.Program("pw-play"), runner.Started[0].Program, "PipeWire first");
        CollectionAssert.AreEqual(new[] { File }, runner.Started[0].Arguments);
        CollectionAssert.AreEqual(
            new[] { "/home/igor/.local/share/sounds/freedesktop/stereo/alarm-clock-elapsed.oga", "/opt/share/sounds/freedesktop/stereo/alarm-clock-elapsed.oga", File },
            checkedFiles, "the user's data folder first, and looked up only once");

        using var pulseOnly = new FakePath("paplay");
        var pulse = new LinuxAlertSoundService(runner, key => key == "PATH" ? pulseOnly.Directory : null, f => f == File, work => work());
        Assert.AreEqual(pulseOnly.Program("paplay"), pulse.Command!.Value.Program);
        StringAssert.Contains(new LinuxCapabilityService(new LinuxSession(false, true, []), sound: pulse).GetCapabilities()
            .Single(c => c.Id == CapabilityIds.AlertSound).Detail, "paplay");
    }

    [TestMethod]
    public void AlertSound_StaysSilent_WhenNothingCanPlayIt()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var noPlayer = new FakePath("unrelated");
        var runner = new Runner();
        var noTool = new LinuxAlertSoundService(runner, key => key == "PATH" ? noPlayer.Directory : null, _ => true, work => work());
        Assert.IsFalse(noTool.IsSupported);
        noTool.Play();

        using var players = new FakePath("pw-play");
        var noTheme = new LinuxAlertSoundService(runner, key => key == "PATH" ? players.Directory : null, _ => false, work => work());
        Assert.IsFalse(noTheme.IsSupported, "a player without the sound theme has nothing to play");
        noTheme.Play();
        Assert.IsEmpty(runner.Started);

        var failing = new LinuxAlertSoundService(new FailingRunner(), key => key == "PATH" ? players.Directory : null, _ => true, work => work());
        failing.Play();
    }

    private sealed class FailingRunner : IProcessRunner
    {
        public void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory) =>
            throw new System.ComponentModel.Win32Exception(2, "No such file or directory");

        public (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout) => (1, string.Empty);
    }

    [TestMethod]
    public void ReducedMotion_IsReadFromGnomeOrKde()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var gnome = new FakePath("gsettings");
        var runner = new Runner { Answer = (_, _) => (0, "false\n") };
        Assert.IsTrue(new LinuxSystemPreferences(runner, environment: key => key == "PATH" ? gnome.Directory : null).PrefersReducedMotion);
        CollectionAssert.AreEqual(new[] { "get", "org.gnome.desktop.interface", "enable-animations" }, runner.Ran[0].Arguments);

        using var kde = new FakePath("kreadconfig6");
        var kdeRunner = new Runner { Answer = (_, _) => (0, "0") };
        Assert.IsTrue(new LinuxSystemPreferences(kdeRunner, environment: key => key == "PATH" ? kde.Directory : null).PrefersReducedMotion);

        var noTools = new LinuxSystemPreferences(new Runner(), environment: key => key == "PATH" ? "/nonexistent" : null);
        Assert.IsFalse(noTools.PrefersReducedMotion);
    }

    [TestMethod]
    public void HighContrast_IsReadFromGnome()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var gnome = new FakePath("gsettings");
        var runner = new Runner { Answer = (_, _) => (0, "true\n") };
        var preferences = new LinuxSystemPreferences(runner, environment: key => key == "PATH" ? gnome.Directory : null);

        Assert.IsTrue(preferences.PrefersHighContrast);
        Assert.IsTrue(preferences.PrefersHighContrast);
        Assert.HasCount(1, runner.Ran, "cached");
        CollectionAssert.AreEqual(new[] { "get", "org.gnome.desktop.a11y.interface", "high-contrast" }, runner.Ran[0].Arguments);
        Assert.IsFalse(preferences.PrefersReducedMotion, "the two settings are separate");
        Assert.IsFalse(new LinuxSystemPreferences(new Runner(), environment: key => key == "PATH" ? "/nonexistent" : null).PrefersHighContrast);
    }

    [TestMethod]
    public void StalePreferences_AreAnsweredAtOnce_AndRefreshedInTheBackground()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var gnome = new FakePath("gsettings");
        var runner = new Runner { Answer = (_, _) => (0, "false\n") };
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-11T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var background = new List<Action>();
        var preferences = new LinuxSystemPreferences(runner, time, key => key == "PATH" ? gnome.Directory : null, background.Add);

        Assert.IsTrue(preferences.PrefersReducedMotion, "the first read has nothing cached, so it reads");
        Assert.HasCount(1, runner.Ran);

        // The user turns animations back on; the cache is now stale.
        runner.Answer = (_, _) => (0, "true\n");
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.IsTrue(preferences.PrefersReducedMotion, "a stale value is answered without starting a process here");
        Assert.IsTrue(preferences.PrefersReducedMotion);
        Assert.HasCount(1, runner.Ran, "nothing ran on the caller's thread");
        Assert.HasCount(1, background, "one refresh, however often it is asked meanwhile");

        background[0]();
        Assert.HasCount(2, runner.Ran);
        Assert.IsFalse(preferences.PrefersReducedMotion, "the refreshed value");
        Assert.HasCount(1, background, "fresh again");
    }

    [TestMethod]
    public void CallersDuringTheFirstRead_ShareIt()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var gnome = new FakePath("gsettings");
        using var release = new ManualResetEventSlim();
        var runs = 0;
        var runner = new BlockingRunner(() =>
        {
            Interlocked.Increment(ref runs);
            release.Wait(TimeSpan.FromSeconds(10));
            return (0, "true\n");
        });
        var preferences = new LinuxSystemPreferences(runner, environment: key => key == "PATH" ? gnome.Directory : null);

        // The start-up warm-up and the launcher opening at the same moment.
        var warmUp = Task.Run(() => preferences.PrefersHighContrast);
        SpinWait.SpinUntil(() => Volatile.Read(ref runs) == 1, TimeSpan.FromSeconds(10));
        var opening = Task.Run(() => preferences.PrefersHighContrast);
        Assert.IsFalse(opening.Wait(TimeSpan.FromMilliseconds(100)), "waits for the read already running");
        release.Set();

        Assert.IsTrue(warmUp.Result);
        Assert.IsTrue(opening.Result);
        Assert.AreEqual(1, runs, "one process, not two");
    }

    private sealed class BlockingRunner(Func<(int, string)> run) : IProcessRunner
    {
        public void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory)
        {
        }

        public (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout) => run();
    }

    [TestMethod]
    public async Task Launching_RunsTheExecLine_OrATerminal()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var path = new FakePath("myapp", "htop", "konsole");
        var dir = Path.Combine(path.Directory, "apps");
        Directory.CreateDirectory(dir);
        var gui = Path.Combine(dir, "myapp.desktop");
        File.WriteAllText(gui, "[Desktop Entry]\nType=Application\nName=My App\nExec=myapp --new %U\nPath=/tmp\n");
        var tui = Path.Combine(dir, "htop.desktop");
        File.WriteAllText(tui, "[Desktop Entry]\nType=Application\nName=htop\nExec=htop\nTerminal=true\n");
        var runner = new Runner();
        var launcher = new LinuxApplicationLauncher(runner, environment: key => key == "PATH" ? path.Directory : null);

        Assert.AreEqual(LaunchStatus.Success, (await launcher.LaunchAsync(new AppEntry { Id = "a", DisplayName = "My App", LaunchTarget = gui }, false, CancellationToken.None)).Status);
        Assert.AreEqual(path.Program("myapp"), runner.Started[0].Program);
        CollectionAssert.AreEqual(new[] { "--new" }, runner.Started[0].Arguments);

        await launcher.LaunchAsync(new AppEntry { Id = "b", DisplayName = "htop", LaunchTarget = tui }, false, CancellationToken.None);
        Assert.AreEqual(path.Program("konsole"), runner.Started[1].Program);
        CollectionAssert.AreEqual(new[] { "-e", "htop" }, runner.Started[1].Arguments);

        Assert.IsFalse(launcher.CanElevate(new AppEntry { Id = "a", DisplayName = "x", LaunchTarget = gui }));
        Assert.AreEqual(LaunchStatus.Failed, (await launcher.LaunchAsync(new AppEntry { Id = "a", DisplayName = "x", LaunchTarget = gui }, true, CancellationToken.None)).Status);
    }

    [TestMethod]
    public async Task MissingPrograms_AreReportedClearly()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var path = new FakePath();
        var file = Path.Combine(path.Directory, "gone.desktop");
        File.WriteAllText(file, "[Desktop Entry]\nType=Application\nName=Gone\nExec=not-installed-anywhere\n");
        var terminalOnly = Path.Combine(path.Directory, "tui.desktop");
        File.WriteAllText(terminalOnly, "[Desktop Entry]\nType=Application\nName=Tui\nExec=tui\nTerminal=true\n");
        var launcher = new LinuxApplicationLauncher(new Runner(), environment: key => key == "PATH" ? path.Directory : null);

        StringAssert.Contains((await launcher.LaunchAsync(new AppEntry { Id = "a", DisplayName = "Gone", LaunchTarget = file }, false, CancellationToken.None)).Error, "not installed");
        StringAssert.Contains((await launcher.LaunchAsync(new AppEntry { Id = "b", DisplayName = "Tui", LaunchTarget = terminalOnly }, false, CancellationToken.None)).Error, "no terminal");
    }

    [TestMethod]
    public void TheIconTheme_IsReadFromGnome()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux-only.");
        }

        using var path = new FakePath("gsettings");
        var runner = new Runner { Answer = (_, _) => (0, "'Yaru-dark'\n") };

        Assert.AreEqual("Yaru-dark", LinuxIconProvider.CurrentThemeName(runner, key => key == "PATH" ? path.Directory : null));
        Assert.AreEqual("hicolor", LinuxIconProvider.CurrentThemeName(new Runner(), key => key switch { "PATH" => "/nonexistent", "HOME" => "/nonexistent", _ => null }));
    }
}

[TestClass]
public sealed class X11UserTimeTests
{
    [TestMethod]
    public void KeepsTheLatestKnownTime()
    {
        var time = new X11UserTime();
        Assert.AreEqual(0u, time.Last, "CurrentTime until the user does something");

        time.Record(100);
        time.Record(0);

        Assert.AreEqual(100u, time.Last, "an unknown time never replaces a known one");
    }

    [TestMethod]
    public void FocusingTheLauncher_IsANoOpWithoutX()
    {
        using var activation = new X11WindowActivationService(new LinuxSession(true, false, []), new X11UserTime());

        Assert.IsFalse(activation.IsSupported);
        activation.FocusLauncher(42);
        activation.FocusLauncher(0);
    }
}
