using System.IO.Compression;
using System.Xml.Linq;
using Keynova.Packaging;

namespace Keynova.UnitTests.Packaging;

[TestClass]
public sealed class PackagingTests
{
    private string _temp = null!;

    public static string RepositoryRoot
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Keynova.sln")))
                {
                    return directory.FullName;
                }
            }

            throw new InvalidOperationException("Repository root not found.");
        }
    }

    [TestInitialize]
    public void CreateTemp() => _temp = Directory.CreateTempSubdirectory("keynova-pack-").FullName;

    [TestCleanup]
    public void DeleteTemp() => Directory.Delete(_temp, recursive: true);

    [TestMethod]
    [DataRow("win-x64", "keynova-1.2.3-win-x64-setup.exe", "keynova-1.2.3-win-x64.zip")]
    [DataRow("win-arm64", "keynova-1.2.3-win-arm64-setup.exe", "keynova-1.2.3-win-arm64.zip")]
    [DataRow("linux-x64", "keynova-1.2.3-x86_64.AppImage", "keynova_1.2.3_amd64.deb", "keynova-1.2.3-1.x86_64.rpm")]
    [DataRow("linux-arm64", "keynova-1.2.3-aarch64.AppImage", "keynova_1.2.3_arm64.deb", "keynova-1.2.3-1.aarch64.rpm")]
    [DataRow("osx-arm64", "keynova-1.2.3-macos-arm64.dmg")]
    [DataRow("osx-x64", "keynova-1.2.3-macos-x64.dmg")]
    public void Artifacts_AreNamedPerPlatformConvention(string rid, params string[] expected)
    {
        var release = new Release("1.2.3", rid);

        Assert.AreEqual("v1.2.3", release.Tag);
        CollectionAssert.AreEquivalent(expected, release.Artifacts.Values.ToArray());
    }

    [TestMethod]
    [DataRow("1.2")]
    [DataRow("1.2.3-beta")]
    [DataRow("v1.2.3")]
    [DataRow("1.2.3\n")]
    public void Versions_MustBePlainNumbers(string version) =>
        Assert.ThrowsExactly<ArgumentException>(() => new Release(version, "linux-x64"));

    [TestMethod]
    public void UnknownRuntimes_AreRefused() =>
        Assert.ThrowsExactly<ArgumentException>(() => new Release("1.0.0", "linux-musl-x64"));

    [TestMethod]
    public void Cli_PrintsTheNamesForTheWorkflow()
    {
        var output = new StringWriter();

        var code = Cli.Run(["names", "--version", "0.4.0", "--rid", "linux-x64"], output, TextWriter.Null);

        Assert.AreEqual(0, code);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        CollectionAssert.Contains(lines, "tag=v0.4.0");
        CollectionAssert.Contains(lines, "deb=keynova_0.4.0_amd64.deb");
    }

    [TestMethod]
    [DataRow("0.3.0", "", "0.3.0")]
    [DataRow("0.3.0", "v0.1.0 v0.2.0", "0.3.0")]
    [DataRow("0.2.0", "v0.1.0 v0.2.0", "0.2.1")]
    [DataRow("0.2.0", "v0.2.0 v0.2.1 v0.1.0", "0.2.2")]
    [DataRow("0.1.0", "v0.2.3 v0.10.0 v0.9.9", "0.10.1")]
    [DataRow("1.0.0", "v0.9.0", "1.0.0")]
    [DataRow("0.2.0", "v0.2.0 nightly v9.0.0-beta latest", "0.2.1")]
    public void NextVersion_NeverRepeatsARelease(string configured, string released, string expected) =>
        Assert.AreEqual(expected, ReleaseVersion.Next(configured, released.Split(' ', StringSplitOptions.RemoveEmptyEntries)));

    [TestMethod]
    [DataRow("0.3")]
    [DataRow("v0.3.0")]
    [DataRow("0.3.0-beta")]
    public void NextVersion_RefusesAConfiguredVersionThatIsNotPlainNumbers(string configured) =>
        Assert.ThrowsExactly<ArgumentException>(() => ReleaseVersion.Next(configured, []));

    [TestMethod]
    public void Cli_PrintsTheNextVersionForTheWorkflow()
    {
        var output = new StringWriter();

        // The workflow passes the tags one per line, as the GitHub API lists them.
        var code = Cli.Run(["next-version", "--version", "0.2.0", "--released", "v0.2.0\nv0.1.0\n"], output, TextWriter.Null);

        Assert.AreEqual(0, code);
        Assert.AreEqual("version=0.2.1", output.ToString().Trim());
    }

    [TestMethod]
    public void Cli_FirstReleaseNeedsNoReleasedTags()
    {
        var output = new StringWriter();

        Assert.AreEqual(0, Cli.Run(["next-version", "--version", "0.1.0", "--released", ""], output, TextWriter.Null));
        Assert.AreEqual("version=0.1.0", output.ToString().Trim());

        output = new StringWriter();
        Assert.AreEqual(0, Cli.Run(["next-version", "--version", "0.1.0"], output, TextWriter.Null));
        Assert.AreEqual("version=0.1.0", output.ToString().Trim());
    }

    [TestMethod]
    [DataRow("names", "--version", "0.4.0")]
    [DataRow("names", "--version")]
    [DataRow("next-version", "--released", "v0.1.0")]
    [DataRow("next-version", "--version", "0.2")]
    [DataRow("pack", "--version", "0.4.0", "--rid", "linux-x64")]
    [DataRow("linux", "--version", "0.4.0", "--rid", "linux-x64")]
    public void Cli_ReportsMistakesWithoutAStackTrace(params string[] args)
    {
        var error = new StringWriter();

        Assert.AreEqual(1, Cli.Run(args, TextWriter.Null, error));
        Assert.IsFalse(string.IsNullOrWhiteSpace(error.ToString()));
        Assert.IsFalse(error.ToString().Contains("   at ", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Linux_LaysOutTheAppImageDebAndRpm()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux and macOS packages are built on Linux and macOS (they hold Unix links and modes).");
        }

        var publish = FakePublish("keynova");

        var layout = LinuxPackaging.Prepare(new Release("1.2.3", "linux-x64"), publish, Path.Combine(_temp, "out"), RepositoryRoot, "Igor <igor@example.org>");

        // AppImage
        foreach (var file in new[] { "AppRun", "keynova.desktop", "keynova.png", ".DirIcon", "usr/lib/keynova/keynova", "usr/lib/keynova/runtimes/lib.so", "usr/lib/keynova/LICENSE", "usr/lib/keynova/THIRD-PARTY-NOTICES.txt" })
        {
            Assert.IsTrue(File.Exists(Path.Combine(layout.AppDir, file)), file);
        }

        StringAssert.Contains(File.ReadAllText(Path.Combine(layout.AppDir, "AppRun")), "exec \"$HERE/usr/lib/keynova/keynova\" \"$@\"");

        // .deb: app in /opt, a relative command link, the menu entry and icon, and the control file.
        var link = new FileInfo(Path.Combine(layout.DebianRoot, "usr", "bin", "keynova"));
        Assert.AreEqual("../../opt/keynova/keynova", link.LinkTarget);
        Assert.IsTrue(File.Exists(Path.Combine(layout.DebianRoot, "opt", "keynova", "keynova")));
        Assert.IsTrue(File.Exists(Path.Combine(layout.DebianRoot, "usr", "share", "icons", "hicolor", "512x512", "apps", "keynova.png")));
        Assert.IsTrue(File.Exists(Path.Combine(layout.DebianRoot, "usr", "share", "doc", "keynova", "copyright")));
        var control = File.ReadAllText(Path.Combine(layout.DebianRoot, "DEBIAN", "control"));
        StringAssert.Contains(control, "Architecture: amd64\n");
        StringAssert.Contains(control, "Maintainer: Igor <igor@example.org>\n");
        StringAssert.Contains(control, "Installed-Size: ");
        Assert.IsFalse(control.Contains('\r'), "dpkg needs Unix line endings");

        // .rpm: the spec copies the prepared tree.
        var spec = File.ReadAllText(layout.RpmSpec);
        StringAssert.Contains(spec, $"cp -a \"{Path.GetFullPath(layout.RpmRoot)}/.\" %{{buildroot}}/");
        StringAssert.Contains(spec, "BuildArch:      x86_64");
        StringAssert.Contains(spec, "AutoReqProv:    no");
        Assert.IsTrue(File.Exists(Path.Combine(layout.RpmRoot, "usr", "share", "applications", "keynova.desktop")));

        Assert.AreNotEqual(UnixFileMode.None, File.GetUnixFileMode(Path.Combine(layout.AppDir, "AppRun")) & UnixFileMode.OtherExecute);
        Assert.AreNotEqual(UnixFileMode.None, File.GetUnixFileMode(Path.Combine(layout.DebianRoot, "opt", "keynova", "keynova")) & UnixFileMode.OtherExecute);
        Assert.AreEqual(UnixFileMode.None, File.GetUnixFileMode(Path.Combine(layout.DebianRoot, "opt", "keynova", "Keynova.dll")) & UnixFileMode.UserExecute);
    }

    [TestMethod]
    public void Linux_StartsFromAnEmptyFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux and macOS packages are built on Linux and macOS (they hold Unix links and modes).");
        }

        var output = Path.Combine(_temp, "out");
        Directory.CreateDirectory(Path.Combine(output, "deb", "opt", "keynova"));
        File.WriteAllText(Path.Combine(output, "deb", "opt", "keynova", "stale.dll"), "old");

        LinuxPackaging.Prepare(new Release("1.2.3", "linux-arm64"), FakePublish("keynova"), output, RepositoryRoot, "Igor <igor@example.org>");

        Assert.IsFalse(File.Exists(Path.Combine(output, "deb", "opt", "keynova", "stale.dll")));
        StringAssert.Contains(File.ReadAllText(Path.Combine(output, "deb", "DEBIAN", "control")), "Architecture: arm64\n");
    }

    [TestMethod]
    public void DesktopEntry_StartsKeynovaFromThePath()
    {
        var entry = LinuxPackaging.DesktopEntry();

        StringAssert.StartsWith(entry, "[Desktop Entry]\n");
        StringAssert.Contains(entry, "\nExec=keynova\n");
        StringAssert.Contains(entry, "\nIcon=keynova\n");
        StringAssert.Contains(entry, "\nType=Application\n");
    }

    [TestMethod]
    public void DesktopEntry_MatchesTheOneKeynovaAddsToTheMenu()
    {
        var packaged = Keynova.Platform.Linux.Desktop.DesktopEntry.Parse(LinuxPackaging.DesktopEntry())!;
        var added = Keynova.Platform.Linux.Desktop.DesktopEntry.Parse(Keynova.Platform.Linux.LinuxApplicationMenuService.Content(["/opt/keynova/keynova"]))!;

        foreach (var key in new[] { "Type", "Name", "GenericName", "Comment", "Icon", "Terminal", "Categories", "Keywords", "StartupNotify" })
        {
            Assert.AreEqual(packaged.Get(key), added.Get(key), key);
        }

        Assert.AreEqual(Keynova.Platform.Linux.LinuxApplicationMenuService.FileName, "keynova.desktop", "same desktop file ID as the packages, so one replaces the other");
    }

    [TestMethod]
    public void GeneratedFiles_UseUnixLineEndingsOnEveryCheckout()
    {
        var linux = new Release("1.0.0", "linux-x64");
        string[] generated =
        [
            LinuxPackaging.AppRun(),
            LinuxPackaging.DesktopEntry(),
            LinuxPackaging.DebianControl(linux, "Igor <i@example.org>", 1),
            LinuxPackaging.RpmSpec(linux, "/tmp/root"),
            MacPackaging.InfoPlist(new Release("1.0.0", "osx-arm64")),
            MacPackaging.Entitlements(),
            WindowsPackaging.SetupScript(new Release("1.0.0", "win-x64"), @"C:\b\app", @"C:\b", @"C:\r\keynova.ico"),
        ];

        foreach (var text in generated)
        {
            Assert.IsFalse(text.Contains('\r'), text);
        }

        Assert.AreEqual("a\nb\nc\n", LinuxPackaging.Lf("a\r\nb\rc\n"));
    }

    [TestMethod]
    public void DebianControl_RefusesAMaintainerThatWouldAddFields() =>
        Assert.ThrowsExactly<ArgumentException>(() => LinuxPackaging.DebianControl(new Release("1.0.0", "linux-x64"), "Igor <i@example.org>\nDepends: evil", 1));

    [TestMethod]
    [DataRow("/tmp/a\"b")]
    [DataRow("/tmp/$(id)")]
    [DataRow("/tmp/`id`")]
    [DataRow("/tmp/%{x}")]
    public void RpmSpec_RefusesPathsThatNeedShellQuoting(string root) =>
        Assert.ThrowsExactly<ArgumentException>(() => LinuxPackaging.RpmSpec(new Release("1.0.0", "linux-x64"), root));

    [TestMethod]
    public void MacOS_BuildsTheAppBundle()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Linux and macOS packages are built on Linux and macOS (they hold Unix links and modes).");
        }

        var layout = MacPackaging.Prepare(new Release("2.0.1", "osx-arm64"), FakePublish("keynova"), Path.Combine(_temp, "out"), RepositoryRoot);

        Assert.AreEqual("Keynova.app", Path.GetFileName(layout.AppBundle));
        Assert.IsTrue(File.Exists(Path.Combine(layout.AppBundle, "Contents", "MacOS", "keynova")));
        Assert.IsTrue(File.Exists(Path.Combine(layout.AppBundle, "Contents", "Resources", "keynova.icns")));
        Assert.IsTrue(File.Exists(Path.Combine(layout.AppBundle, "Contents", "Resources", "LICENSE")));

        // codesign takes a folder with a dot in its name in Contents/MacOS for a nested bundle and refuses the app.
        var program = Path.Combine(layout.AppBundle, "Contents", "MacOS");
        foreach (var folder in Directory.EnumerateDirectories(program, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain('.', Path.GetFileName(folder), $"{Path.GetRelativePath(program, folder)} would break signing");
        }

        Assert.IsFalse(Directory.Exists(Path.Combine(program, "extensions")));
        var bundled = Path.Combine(layout.AppBundle, "Contents", "Resources", "extensions");
        Assert.IsTrue(File.Exists(Path.Combine(bundled, "keynova.themes", "extension.json")), "the extensions are data");
        Assert.AreEqual(bundled, Keynova.Extensions.Hosting.ExtensionDirectories.BundledDirectory(program), "and Keynova finds them there");
        Assert.AreEqual("/Applications", new FileInfo(Path.Combine(layout.DiskImageRoot, "Applications")).LinkTarget);

        var plist = Plist(File.ReadAllText(Path.Combine(layout.AppBundle, "Contents", "Info.plist")));
        Assert.AreEqual("keynova", plist["CFBundleExecutable"]);
        Assert.AreEqual("2.0.1", plist["CFBundleShortVersionString"]);
        Assert.AreEqual("keynova", plist["CFBundleIconFile"]);
        Assert.AreEqual(MacPackaging.MinimumSystemVersion, plist["LSMinimumSystemVersion"]);
        Assert.AreEqual("true", plist["LSUIElement"], "a launcher stays out of the Dock");
        Assert.IsTrue(plist.ContainsKey("NSAppleEventsUsageDescription"), "the power commands use Apple Events");

        // The login item and the bundle must agree, or macOS treats them as two apps.
        Assert.AreEqual(Keynova.Platform.MacOS.MacAutoStartService.Label, plist["CFBundleIdentifier"]);

        var entitlements = Plist(File.ReadAllText(layout.Entitlements));
        Assert.AreEqual("true", entitlements["com.apple.security.cs.allow-jit"]);
        Assert.AreEqual("true", entitlements["com.apple.security.automation.apple-events"]);
        Assert.IsFalse(entitlements.ContainsKey("com.apple.security.cs.disable-library-validation"));
    }

    [TestMethod]
    public void Plist_EscapesText()
    {
        var plist = MacPackaging.InfoPlist(new Release("1.0.0", "osx-x64"));

        // Parses as XML (so the copyright sign and every value made it through intact).
        Assert.AreEqual("Copyright © Keynova contributors", Plist(plist)["NSHumanReadableCopyright"]);
    }

    [TestMethod]
    public void Icns_HoldsThePngAtTwoSizes()
    {
        var png = File.ReadAllBytes(Path.Combine(RepositoryRoot, "assets", "keynova.png"));

        var icns = MacPackaging.Icns(png);

        Assert.AreEqual("icns", System.Text.Encoding.ASCII.GetString(icns, 0, 4));
        Assert.AreEqual(icns.Length, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(icns.AsSpan(4)));
        Assert.AreEqual("ic09", System.Text.Encoding.ASCII.GetString(icns, 8, 4));
        Assert.AreEqual(8 + png.Length, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(icns.AsSpan(12)));
        CollectionAssert.AreEqual(png, icns.AsSpan(16, png.Length).ToArray());
        Assert.AreEqual("ic14", System.Text.Encoding.ASCII.GetString(icns, 16 + png.Length, 4));
    }

    [TestMethod]
    public void Icns_RefusesOtherSizes() =>
        Assert.ThrowsExactly<ArgumentException>(() => MacPackaging.Icns(new byte[40]));

    [TestMethod]
    public void Windows_BuildsTheZipAndAPerUserInstaller()
    {
        var output = Path.Combine(_temp, "out");

        var layout = WindowsPackaging.Prepare(new Release("1.2.3", "win-x64"), FakePublish("keynova.exe"), output, RepositoryRoot);

        Assert.AreEqual("keynova-1.2.3-win-x64.zip", Path.GetFileName(layout.Zip));
        using (var zip = ZipFile.OpenRead(layout.Zip))
        {
            var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
            CollectionAssert.Contains(names, "keynova.exe");
            CollectionAssert.Contains(names, "runtimes/lib.so");
            CollectionAssert.Contains(names, "LICENSE");
            CollectionAssert.Contains(names, "THIRD-PARTY-NOTICES.txt");
        }

        var script = File.ReadAllText(layout.SetupScript);
        StringAssert.Contains(script, "AppId={{" + WindowsPackaging.AppId + "}\n");
        StringAssert.Contains(script, "PrivilegesRequired=lowest\n", "installing never asks for administrator rights");
        StringAssert.Contains(script, "ArchitecturesAllowed=x64compatible\n");
        StringAssert.Contains(script, "OutputBaseFilename=keynova-1.2.3-win-x64-setup\n");
        StringAssert.Contains(script, $"Source: \"{Path.Combine(Path.GetFullPath(Path.Combine(output, "app")), "*")}\";");
        StringAssert.Contains(script, $"ValueName: \"{Keynova.Platform.Windows.WindowsAutoStartService.EntryName}\"; ValueType: none; Flags: uninsdeletevalue");
    }

    [TestMethod]
    public void Windows_ASilentUpdateStartsTheNewVersion_OnlyWhenKeynovaAsks()
    {
        var script = WindowsPackaging.SetupScript(new Release("1.0.0", "win-x64"), @"C:\b\app", @"C:\b", @"C:\r\keynova.ico");

        StringAssert.Contains(script, "Flags: nowait postinstall skipifsilent\n", "an interactive setup still offers to start Keynova");
        StringAssert.Contains(script, "Filename: \"{app}\\keynova.exe\"; Flags: nowait skipifnotsilent; Check: LaunchAfterUpdate\n");
        StringAssert.Contains(script, "[Code]\nfunction LaunchAfterUpdate: Boolean;\nbegin\n  Result := ExpandConstant('{param:launch|0}') = '1';\nend;\n");
    }

    [TestMethod]
    public void Windows_SetupQuitsKeynovaAndItsHelperBeforeReplacingFiles()
    {
        var script = WindowsPackaging.SetupScript(new Release("1.0.0", "win-x64"), @"C:\b\app", @"C:\b", @"C:\r\keynova.ico");

        // Windows doesn't let a setup without administrator rights close the helper; it quits with Keynova.
        StringAssert.Contains(script, "function PrepareToInstall(var NeedsRestart: Boolean): String;\nvar\n  Quit: Boolean;\nbegin\n  Quit := QuitKeynova;\n");
        StringAssert.Contains(script, "function InitializeUninstall: Boolean;\nbegin\n  QuitKeynova;\n  Result := True;\nend;\n");
        StringAssert.Contains(script, "Exec(Executable, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);\n");
        StringAssert.Contains(script, "WHERE Name = ''keynova.exe''");
        StringAssert.Contains(script, $"for Attempt := 1 to {WindowsPackaging.QuitWaitSteps} do\n");
    }

    [TestMethod]
    public void Windows_SetupMovesAsideFilesAHelperFromBeforeStillHolds()
    {
        var script = WindowsPackaging.SetupScript(new Release("1.0.0", "win-x64"), @"C:\b\app", @"C:\b", @"C:\r\keynova.ico");

        // An older helper never quits; a file in use can be renamed but not replaced.
        StringAssert.Contains(script, "Quit := QuitKeynova;\n  if DirExists(ExpandConstant('{app}')) then\n    ClearProgramFiles(ExpandConstant('{app}'), not Quit);\n");
        StringAssert.Contains(script, "RenameFile(Path, Path + '.' + Stamp + '.keynova-old');\n");
        StringAssert.Contains(script, "else if CompareText(ExtractFileExt(Path), '.keynova-old') = 0 then\n          DeleteFile(Path)\n", "a later setup removes them once free");
        StringAssert.Contains(script, "(Pos('unins', Lowercase(Name)) <> 1)", "the uninstaller and its data stay");
        StringAssert.Contains(script, "[UninstallDelete]\n; Program files an earlier setup had to move aside while they were in use.\nType: files; Name: \"{app}\\*.keynova-old\"\n");
    }

    [TestMethod]
    public void Windows_Arm64InstallerOnlyRunsOnArm64()
    {
        var script = WindowsPackaging.SetupScript(new Release("1.0.0", "win-arm64"), @"C:\b\app", @"C:\b", @"C:\r\keynova.ico");

        StringAssert.Contains(script, "ArchitecturesAllowed=arm64\n");
        StringAssert.Contains(script, "ArchitecturesInstallIn64BitMode=arm64\n");
    }

    [TestMethod]
    public void SetupScriptValues_CanNotBreakOutOfTheirLine()
    {
        Assert.AreEqual("\"C:\\a \"\"b\"\"\"", WindowsPackaging.Quote("C:\\a \"b\""));
        Assert.ThrowsExactly<ArgumentException>(() => WindowsPackaging.Quote("a\r\n[Run]"));
        Assert.ThrowsExactly<ArgumentException>(() => WindowsPackaging.Directive("C:\\out\n[Run]"));
    }

    private string FakePublish(string executable)
    {
        var publish = Path.Combine(_temp, "publish");
        Directory.CreateDirectory(Path.Combine(publish, "runtimes"));
        File.WriteAllText(Path.Combine(publish, executable), "app");
        File.WriteAllText(Path.Combine(publish, "Keynova.dll"), "assembly");
        File.WriteAllText(Path.Combine(publish, "runtimes", "lib.so"), "native");
        Directory.CreateDirectory(Path.Combine(publish, "extensions", "keynova.themes"));
        File.WriteAllText(Path.Combine(publish, "extensions", "keynova.themes", "extension.json"), "{}");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(publish, executable), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return publish;
    }

    private static Dictionary<string, string> Plist(string xml)
    {
        var dict = XDocument.Parse(xml).Root!.Element("dict")!.Elements().ToList();
        var values = new Dictionary<string, string>();
        for (var i = 0; i < dict.Count; i += 2)
        {
            values[dict[i].Value] = dict[i + 1].Name.LocalName is "true" or "false" ? dict[i + 1].Name.LocalName : dict[i + 1].Value;
        }

        return values;
    }
}
