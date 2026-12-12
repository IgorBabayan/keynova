using System.Globalization;
using System.Text;
using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Platform.MacOS;
using Keynova.Platform.MacOS.Bundles;
using Keynova.Platform.MacOS.Native;

namespace Keynova.UnitTests.MacOS;

[TestClass]
public sealed class PropertyListTests
{
    // Written by Python's plistlib (binary format), so the reader is checked against a real encoder.
    private const string BinaryFixture =
        "YnBsaXN0MDDdAQIDBAUGBwgJCgsMDQ4PEBESExQVFhwdHh9TQmlnXxASQ0ZCdW5kbGVFeGVjdXRhYmxlXxAQQ0ZCdW5kbGVJY29uRmlsZV8QEkNGQnVuZGxlSWRlbnRpZmllclxDRkJ1bmRsZU5hbWVfEBNDRkJ1bmRsZVBhY2thZ2VUeXBlVUNvdW50VERhdGFVSXRlbXNfEBlMU0hhc0xvY2FsaXplZERpc3BsYXlOYW1lU05lZ1VSYXRpb1RXaGVuEwAAAQAAAAAAVkJpbmFyeVdBcHBJY29uXxASY29tLmV4YW1wbGUuQmluYXJ5ZQBCAGkAbgDkAHJUQVBQTBEBLEIBAqMXGBlRYV8QFGJiYmJiYmJiYmJiYmJiYmJiYmJi0RobUWsICRP/////////+yM/4AAAAAAAADNBx4O2koAAAAAIACMAJwA8AE8AZABxAIcAjQCSAJgAtAC4AL4AwwDMANMA2wDwAPsBAAEDAQYBCgEMASMBJgEoASkBKgEzATwAAAAAAAACAQAAAAAAAAAgAAAAAAAAAAAAAAAAAAABRQ==";

    [TestMethod]
    public void BinaryPlists_AreRead()
    {
        var plist = (IReadOnlyDictionary<string, object?>)PropertyList.Parse(Convert.FromBase64String(BinaryFixture))!;

        Assert.AreEqual("com.example.Binary", plist.GetString("CFBundleIdentifier"));
        Assert.AreEqual("Binär", plist.GetString("CFBundleName"), "non-ASCII strings are UTF-16");
        Assert.IsTrue(plist.GetBool("LSHasLocalizedDisplayName"));
        Assert.AreEqual(300L, plist["Count"]);
        Assert.AreEqual(1L << 40, plist["Big"]);
        Assert.AreEqual(-5L, plist["Neg"]);
        Assert.AreEqual(0.5, plist["Ratio"]);
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, (byte[])plist["Data"]!);
        Assert.AreEqual(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), plist["When"]);
        var items = (IReadOnlyList<object?>)plist["Items"]!;
        Assert.AreEqual(new string('b', 20), items[1], "lengths over 14 use an extra integer");
        Assert.IsFalse(((IReadOnlyDictionary<string, object?>)items[2]!).GetBool("k"));
    }

    [TestMethod]
    public void XmlPlists_AreRead_WithoutResolvingTheDoctype()
    {
        var xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>CFBundleName</key><string>Text &amp; More</string>
                <key>LSBackgroundOnly</key><true/>
                <key>Empty</key><string/>
                <key>Count</key><integer>-12</integer>
                <key>Ratio</key><real>1.5</real>
                <key>Data</key><data>AQI=</data>
                <key>List</key><array><string>x</string><dict/></array>
            </dict>
            </plist>
            """;

        var plist = (IReadOnlyDictionary<string, object?>)PropertyList.Parse(Encoding.UTF8.GetBytes(xml))!;

        Assert.AreEqual("Text & More", plist.GetString("CFBundleName"));
        Assert.IsTrue(plist.GetBool("LSBackgroundOnly"));
        Assert.IsNull(plist.GetString("Empty"));
        Assert.AreEqual(-12L, plist["Count"]);
        Assert.AreEqual(1.5, plist["Ratio"]);
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, (byte[])plist["Data"]!);
        Assert.HasCount(2, (IReadOnlyList<object?>)plist["List"]!);
    }

    [TestMethod]
    [DataRow("bplist00")]
    [DataRow("bplist00garbage-and-more-garbage-to-be-long-enough-for-a-trailer")]
    [DataRow("<plist><dict><key>a</key></dict></plist>")]
    [DataRow("<html/>")]
    [DataRow("")]
    public void Garbage_IsRejectedQuietly(string data)
    {
        Assert.IsNull(PropertyList.Parse(Encoding.UTF8.GetBytes(data)));
    }

    [TestMethod]
    public void WrittenPlists_ReadBack()
    {
        var xml = PropertyList.ToXml(new Dictionary<string, object?>
        {
            ["Label"] = "a<b>&c",
            ["ProgramArguments"] = new object?[] { "/Applications/Key nova.app/Contents/MacOS/keynova", "--hide" },
            ["RunAtLoad"] = true,
            ["Number"] = 3L,
        });

        var plist = (IReadOnlyDictionary<string, object?>)PropertyList.Parse(Encoding.UTF8.GetBytes(xml))!;
        Assert.AreEqual("a<b>&c", plist.GetString("Label"));
        CollectionAssert.AreEqual(new object[] { "/Applications/Key nova.app/Contents/MacOS/keynova", "--hide" }, ((IReadOnlyList<object?>)plist["ProgramArguments"]!).ToArray());
        Assert.IsTrue(plist.GetBool("RunAtLoad"));
        Assert.AreEqual(3L, plist["Number"]);
    }

    [TestMethod]
    public void StringsFiles_AreRead_InUtf16AndUtf8()
    {
        const string text = """
            /* Localized versions of Info.plist keys */
            CFBundleName = "Калькулятор";
            // a line comment
            "CFBundleDisplayName" = "Калькулятор \"Pro\"\n";
            "NSHumanReadableCopyright" = "\U00A9 2026";
            """;

        foreach (var bytes in new[] { [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)], Encoding.UTF8.GetBytes(text) })
        {
            var strings = StringsFile.Parse(bytes);
            Assert.AreEqual("Калькулятор", strings["CFBundleName"]);
            Assert.AreEqual("Калькулятор \"Pro\"\n", strings["CFBundleDisplayName"]);
            Assert.AreEqual("© 2026", strings["NSHumanReadableCopyright"]);
        }
    }

    [TestMethod]
    public void LanguageFolders_FollowTheUserLanguage()
    {
        CollectionAssert.AreEqual(new[] { "uk_UA.lproj", "uk-UA.lproj", "uk.lproj" }, AppBundles.LanguageFolders(new CultureInfo("uk-UA")).ToArray());
        CollectionAssert.AreEqual(new[] { "en_GB.lproj", "en-GB.lproj", "en.lproj", "English.lproj" }, AppBundles.LanguageFolders(new CultureInfo("en-GB")).ToArray());
    }

    [TestMethod]
    public void BundleIdentifiers_ComeFromIds()
    {
        Assert.AreEqual("com.apple.calculator", AppBundles.BundleIdentifier(new AppEntry { Id = "mac:com.apple.calculator", DisplayName = "x", LaunchTarget = "/x.app" }));
        Assert.IsNull(AppBundles.BundleIdentifier(new AppEntry { Id = "mac:path:/x.app", DisplayName = "x", LaunchTarget = "/x.app" }));
        Assert.IsNull(AppBundles.BundleIdentifier(new AppEntry { Id = "xdg:x.desktop", DisplayName = "x", LaunchTarget = "/x" }));
    }
}

[TestClass]
public sealed class MacServiceLogicTests
{
    private sealed class Runner : IProcessRunner
    {
        public List<(string Program, string[] Arguments)> Calls { get; } = [];

        public (int, string) Answer { get; set; } = (0, string.Empty);

        public void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory) => Calls.Add((program, arguments.ToArray()));

        public (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            Calls.Add((program, arguments.ToArray()));
            return Answer;
        }
    }

    [TestMethod]
    public void EveryShortcutKey_ExceptF21ToF24_HasAMacKeyCode()
    {
        var missing = Shortcut.SupportedKeys.Concat(Enumerable.Range('A', 26).Select(c => ((char)c).ToString())).Concat(Enumerable.Range(0, 10).Select(d => d.ToString(CultureInfo.InvariantCulture)))
            .Where(k => MacKeys.KeyCode(k) is null)
            .ToArray();

        CollectionAssert.AreEquivalent(new[] { "F21", "F22", "F23", "F24" }, missing);
        Assert.AreEqual((ushort)0x31, MacKeys.KeyCode("Space"));
        Assert.AreEqual((ushort)0x0F, MacKeys.KeyCode("R"));
        Assert.AreEqual((ushort)0x7A, MacKeys.KeyCode("F1"));
        Assert.AreEqual(MacKeys.CommandKey | MacKeys.OptionKey, MacKeys.Modifiers(ShortcutModifiers.Meta | ShortcutModifiers.Alt));
        Assert.AreEqual(MacKeys.ControlKey | MacKeys.ShiftKey, MacKeys.Modifiers(ShortcutModifiers.Control | ShortcutModifiers.Shift));
    }

    [TestMethod]
    public void Bundles_OpenThroughLaunchServices_ToolsRunDirectly()
    {
        var app = new AppEntry { Id = "mac:a", DisplayName = "A", LaunchTarget = "/Applications/A.app" };

        Assert.AreEqual(("/usr/bin/open", "/Applications/A.app"), (MacApplicationLauncher.BuildCommand(app)!.Value.Program, string.Join('|', MacApplicationLauncher.BuildCommand(app)!.Value.Arguments)));
        var withArguments = MacApplicationLauncher.BuildCommand(app with { Arguments = "--profile \"Work Profile\" -x" })!.Value;
        CollectionAssert.AreEqual(new[] { "/Applications/A.app", "--args", "--profile", "Work Profile", "-x" }, withArguments.Arguments.ToArray());
        var tool = MacApplicationLauncher.BuildCommand(new AppEntry { Id = "mac:file:/t", DisplayName = "t", LaunchTarget = "/Users/me/bin/tool; rm -rf ~" })!.Value;
        Assert.AreEqual("/Users/me/bin/tool; rm -rf ~", tool.Program, "a path, never a shell command");
        Assert.IsEmpty(tool.Arguments);
    }

    [TestMethod]
    public async Task Launching_ReportsWhatOpenSays()
    {
        var bundle = Directory.CreateTempSubdirectory("keynova-mac-");
        try
        {
            var path = Directory.CreateDirectory(Path.Combine(bundle.FullName, "Notes.app")).FullName;
            var runner = new Runner();
            var launcher = new MacApplicationLauncher(runner);
            var app = new AppEntry { Id = "mac:n", DisplayName = "Notes", LaunchTarget = path };

            Assert.AreEqual(LaunchStatus.Success, (await launcher.LaunchAsync(app, false, CancellationToken.None)).Status);
            Assert.AreEqual(("/usr/bin/open", path), (runner.Calls[0].Program, runner.Calls[0].Arguments.Single()));

            runner.Answer = (1, "The application cannot be opened because it is damaged.");
            StringAssert.Contains((await launcher.LaunchAsync(app, false, CancellationToken.None)).Error, "damaged");
            StringAssert.Contains((await launcher.LaunchAsync(app, true, CancellationToken.None)).Error, "administrator");
            StringAssert.Contains((await launcher.LaunchAsync(app with { LaunchTarget = path + "x.app" }, false, CancellationToken.None)).Error, "no longer installed");
            Assert.IsFalse(launcher.CanElevate(app));
            Assert.IsTrue(launcher.CanRevealLocation(app));
        }
        finally
        {
            bundle.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void LoginItems_AreLaunchAgents_ThatRoundTrip()
    {
        var home = Directory.CreateTempSubdirectory("keynova-home-");
        try
        {
            IReadOnlyList<string> command = ["/Applications/Keynova.app/Contents/MacOS/keynova", "--hide"];
            var service = new MacAutoStartService(command, home.FullName);
            Assert.IsFalse(service.IsEnabled());

            service.SetEnabled(true);

            Assert.IsTrue(service.IsEnabled());
            Assert.AreEqual(Path.Combine(home.FullName, "Library", "LaunchAgents", "io.github.igorbabayan.keynova.plist"), service.FilePath);
            var agent = (IReadOnlyDictionary<string, object?>)PropertyList.Load(service.FilePath)!;
            Assert.AreEqual(MacAutoStartService.Label, agent.GetString("Label"));
            Assert.AreEqual("Aqua", agent.GetString("LimitLoadToSessionType"), "only in a logged-in desktop session");
            Assert.IsFalse(new MacAutoStartService(["/elsewhere/keynova", "--hide"], home.FullName).IsEnabled(), "another copy's agent isn't ours");

            service.SetEnabled(false);
            Assert.IsFalse(service.IsEnabled());
            Assert.IsFalse(File.Exists(service.FilePath));
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void TheLoginCommand_UsesTheDotnetHostWhenNeeded()
    {
        CollectionAssert.AreEqual(new[] { "/usr/local/share/dotnet/dotnet", "/k/keynova.dll", "--hide" }, MacAutoStartService.BuildCommand("/usr/local/share/dotnet/dotnet", "/k/keynova.dll").ToArray());
        CollectionAssert.AreEqual(new[] { "/Applications/Keynova.app/Contents/MacOS/keynova", "--hide" }, MacAutoStartService.BuildCommand("/Applications/Keynova.app/Contents/MacOS/keynova", "/x.dll").ToArray());
    }

    [TestMethod]
    public async Task PowerActions_UseTheSystemTools()
    {
        var runner = new Runner();
        var power = new MacPowerService(runner, exists: _ => true);

        await power.ExecuteAsync(PowerAction.Sleep, CancellationToken.None);
        await power.ExecuteAsync(PowerAction.ShutDown, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "sleepnow" }, runner.Calls[0].Arguments);
        Assert.AreEqual("/usr/bin/pmset", runner.Calls[0].Program);
        Assert.AreEqual("/usr/bin/osascript", runner.Calls[1].Program);
        StringAssert.Contains(runner.Calls[1].Arguments[1], "aevtrsdn");
        StringAssert.Contains(MacPowerService.BuildCommand(PowerAction.SignOut)!.Value.Arguments[1], "aevtrlgo");
        StringAssert.Contains(MacPowerService.BuildCommand(PowerAction.Restart)!.Value.Arguments[1], "aevtrrst");
        Assert.IsNull(MacPowerService.BuildCommand(PowerAction.Lock), "locking is a direct call, not a command");

        runner.Answer = (1, "execution error: Not authorized to send Apple events to loginwindow. (-1743)");
        StringAssert.Contains((await power.ExecuteAsync(PowerAction.Restart, CancellationToken.None)).Error, "Automation");
        StringAssert.Contains(MacPowerService.Explain("User canceled. (-128)"), "cancelled");

        var bare = new MacPowerService(runner, exists: _ => false);
        Assert.IsTrue(Enum.GetValues<PowerAction>().All(a => !bare.IsSupported(a)));
        Assert.AreEqual(LaunchStatus.Failed, (await bare.ExecuteAsync(PowerAction.Sleep, CancellationToken.None)).Status);
    }

    [TestMethod]
    public void Capabilities_ExplainWhatNeedsPermission()
    {
        var untrusted = new MacCapabilityService(() => false, new MacPowerService(new Runner(), exists: _ => true)).GetCapabilities().ToDictionary(c => c.Id);
        var trusted = new MacCapabilityService(() => true).GetCapabilities().ToDictionary(c => c.Id);

        Assert.AreEqual(CapabilityStatus.Limited, untrusted[CapabilityIds.Paste].Status);
        StringAssert.Contains(untrusted[CapabilityIds.Paste].Detail, "Accessibility");
        Assert.AreEqual(CapabilityStatus.Available, trusted[CapabilityIds.Paste].Status);
        Assert.AreEqual(CapabilityStatus.Available, trusted[CapabilityIds.GlobalHotkeys].Status);
        Assert.AreEqual(CapabilityStatus.Unavailable, trusted[CapabilityIds.Elevation].Status, "never offered");
        Assert.AreEqual(CapabilityStatus.Limited, untrusted[CapabilityIds.Power].Status);
        Assert.AreEqual(CapabilityStatus.Unavailable, trusted[CapabilityIds.Power].Status, "no power service, nothing promised");
        Assert.AreEqual(CapabilityStatus.NotImplemented, trusted[CapabilityIds.WindowSwitcher].Status, "reported, not faked");
        Assert.AreEqual(CapabilityStatus.NotImplemented, trusted[CapabilityIds.Processes].Status);
        Assert.AreEqual("macOS", new MacCapabilityService().PlatformName);
        Assert.AreEqual(CapabilityStatus.Available, trusted[CapabilityIds.AlertSound].Status);
        StringAssert.Contains(trusted[CapabilityIds.AlertSound].Detail, "System Settings");
    }

    [TestMethod]
    public void AlertSound_PlaysTheUsersAlertSound_AndNeverThrows()
    {
        var beeps = 0;
        var sound = new MacAlertSoundService(beep: () => beeps++);

        Assert.IsTrue(sound.IsSupported);
        sound.Play();
        sound.Play();
        Assert.AreEqual(2, beeps);

        new MacAlertSoundService(beep: () => throw new EntryPointNotFoundException("NSBeep")).Play();
    }
}
