using Keynova.Domain.Applications;
using Keynova.Platform.Windows.Discovery;
using Keynova.Tests.Shared;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class StartMenuIndexingTests
{
    private static IReadOnlyList<AppEntry> Scan(TempDirectory userRoot, TempDirectory? commonRoot = null, params string[] extra) =>
        StartMenuScanner.Scan(commonRoot is null ? [userRoot.Path] : [userRoot.Path, commonRoot.Path], extra, CancellationToken.None);

    [TestMethod]
    public void Shortcuts_BecomeApplicationEntries()
    {
        using var root = new TempDirectory();
        var file = root.WriteFile("Programs/JetBrains/JetBrains Rider.lnk", ShellLinkBuilder.Build(
            target: @"C:\Program Files\JetBrains\Rider\bin\rider64.exe",
            workingDirectory: @"C:\Program Files\JetBrains\Rider\bin",
            description: "Cross-platform .NET IDE"));

        var app = Scan(root).Single();

        Assert.AreEqual("JetBrains Rider", app.DisplayName);
        Assert.AreEqual("win:programs/jetbrains/jetbrains rider.lnk", app.Id);
        Assert.AreEqual(file, app.LaunchTarget, "shortcuts are launched as-is so Windows applies their settings");
        Assert.AreEqual(@"C:\Program Files\JetBrains\Rider\bin\rider64.exe", app.ExecutablePath);
        Assert.AreEqual(@"C:\Program Files\JetBrains\Rider\bin", app.WorkingDirectory);
        Assert.AreEqual("Cross-platform .NET IDE", app.Description);
        Assert.IsNull(app.Arguments, "arguments stay inside the shortcut and are not passed twice");
        CollectionAssert.AreEqual(new[] { "JetBrains" }, app.Keywords.ToArray());
        Assert.AreEqual(ApplicationSource.StartMenu, app.Source);
    }

    [TestMethod]
    public void ResourceReferenceComments_AreResolvedOncePerScan()
    {
        const string Reference = @"@%SystemRoot%\system32\shell32.dll,-22534";
        using var root = new TempDirectory();
        root.WriteFile("Programs/System Tools/Command Prompt.lnk", ShellLinkBuilder.Build(target: @"C:\Windows\System32\cmd.exe", description: Reference));
        root.WriteFile("Programs/Command Prompt (Admin).lnk", ShellLinkBuilder.Build(target: @"C:\Windows\System32\cmd.exe", arguments: "/k", description: Reference));
        root.WriteFile("Programs/Unresolvable.lnk", ShellLinkBuilder.Build(target: @"C:\Tools\tool.exe", description: "@missing.dll,-1"));
        var calls = new List<string>();

        var apps = StartMenuScanner.Scan([root.Path], [], CancellationToken.None, source =>
        {
            calls.Add(source);
            return source == Reference ? "Performs text-based (command-line) functions." : null;
        });

        Assert.IsTrue(apps.Where(a => a.DisplayName.StartsWith("Command Prompt", StringComparison.Ordinal)).All(a => a.Description == "Performs text-based (command-line) functions."));
        Assert.IsNull(apps.Single(a => a.DisplayName == "Unresolvable").Description, "a reference that can't be loaded is left out, not shown raw");
        Assert.AreEqual(1, calls.Count(c => c == Reference), "each reference is loaded once");
    }

    [TestMethod]
    public void ResourceReferenceComments_WithoutAResolver_AreLeftOut()
    {
        using var root = new TempDirectory();
        root.WriteFile("Programs/Command Prompt.lnk", ShellLinkBuilder.Build(target: @"C:\Windows\System32\cmd.exe", description: @"@%SystemRoot%\system32\shell32.dll,-22534"));

        Assert.IsNull(Scan(root).Single().Description);
    }

    [TestMethod]
    public void LoadIndirectString_OnWindows_ReturnsNullForMissingResources()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Resource references are a Windows feature.");
            return;
        }

        Assert.IsNull(Keynova.Platform.Windows.Native.ShellNative.LoadIndirectString(@"@%SystemRoot%\system32\keynova-missing.dll,-1"));
    }

    [TestMethod]
    public void UninstallersDocumentsAndWebLinks_AreSkipped()
    {
        using var root = new TempDirectory();
        root.WriteFile("Programs/Mozilla Firefox.lnk", ShellLinkBuilder.Build(target: @"C:\Program Files\Mozilla Firefox\firefox.exe"));
        root.WriteFile("Programs/Uninstall Firefox.lnk", ShellLinkBuilder.Build(target: @"C:\Program Files\Mozilla Firefox\uninstall\helper.exe"));
        root.WriteFile("Programs/Notepad++/Read Me.lnk", ShellLinkBuilder.Build(target: @"C:\Program Files\Notepad++\readme.txt"));
        root.WriteFile("Programs/Notepad++/Website.lnk", ShellLinkBuilder.Build(target: "https://notepad-plus-plus.org/"));
        root.WriteFile("Programs/Notepad++/Notepad++.lnk", ShellLinkBuilder.Build(target: @"C:\Program Files\Notepad++\notepad++.exe"));
        root.WriteFile("Programs/desktop.ini", "[.ShellClassInfo]"u8.ToArray());
        root.WriteFile("Programs/broken.lnk", "garbage"u8.ToArray());

        var names = Scan(root).Select(a => a.DisplayName).ToArray();

        CollectionAssert.AreEqual(new[] { "Mozilla Firefox", "Notepad++" }, names);
    }

    [TestMethod]
    public void AdvertisedShortcuts_AreKeptAndLaunchedThroughTheShell()
    {
        using var root = new TempDirectory();
        root.WriteFile("Programs/Excel.lnk", ShellLinkBuilder.Build(advertised: true));

        var app = Scan(root).Single();

        Assert.AreEqual("Excel", app.DisplayName);
        Assert.IsNull(app.ExecutablePath);
        StringAssert.EndsWith(app.LaunchTarget, "Excel.lnk");
    }

    [TestMethod]
    public void UserEntries_WinOverAllUsersDuplicates()
    {
        using var user = new TempDirectory();
        using var common = new TempDirectory();
        var userFile = user.WriteFile("Programs/Terminal.lnk", ShellLinkBuilder.Build(target: @"C:\Apps\wt.exe"));
        common.WriteFile("Programs/Terminal.lnk", ShellLinkBuilder.Build(target: @"C:\Apps\wt.exe"));
        common.WriteFile("Programs/Tools/Terminal.lnk", ShellLinkBuilder.Build(target: @"C:\Apps\wt.exe"));

        var apps = Scan(user, common);

        Assert.AreEqual(userFile, apps.Single().LaunchTarget);
    }

    [TestMethod]
    public void SameNameDifferentTargets_AreBothKept()
    {
        using var root = new TempDirectory();
        root.WriteFile("Programs/Python/Python.lnk", ShellLinkBuilder.Build(target: @"C:\Python312\python.exe"));
        root.WriteFile("Programs/Python 3.13/Python.lnk", ShellLinkBuilder.Build(target: @"C:\Python313\python.exe"));

        Assert.HasCount(2, Scan(root));
    }

    [TestMethod]
    public void AdditionalDirectories_ContributeExecutables()
    {
        using var root = new TempDirectory();
        using var tools = new TempDirectory();
        tools.WriteFile("portable/MyTool.exe", [0x4D, 0x5A]);
        tools.WriteFile("portable/notes.txt", "x"u8.ToArray());
        tools.WriteFile("portable/unins000.exe", [0x4D, 0x5A]);

        var app = Scan(root, null, tools.Path).Single();

        Assert.AreEqual("MyTool", app.DisplayName);
        Assert.AreEqual(app.LaunchTarget, app.ExecutablePath);
        Assert.AreEqual(ApplicationSource.Manual, app.Source);
    }

    [TestMethod]
    public void MissingRoots_AreIgnored()
    {
        var apps = StartMenuScanner.Scan([Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())], [""], CancellationToken.None);

        Assert.IsEmpty(apps);
    }

    [TestMethod]
    public void Results_AreSortedAndStableAcrossScans()
    {
        using var root = new TempDirectory();
        foreach (var name in new[] { "zeta", "Alpha", "beta" })
        {
            root.WriteFile($"Programs/{name}.lnk", ShellLinkBuilder.Build(target: $@"C:\Apps\{name}.exe"));
        }

        var first = Scan(root);
        var second = Scan(root);

        CollectionAssert.AreEqual(new[] { "Alpha", "beta", "zeta" }, first.Select(a => a.DisplayName).ToArray());
        CollectionAssert.AreEqual(first.Select(a => a.Id).ToArray(), second.Select(a => a.Id).ToArray());
    }

    [TestMethod]
    public void Scanning_HonoursCancellation()
    {
        using var root = new TempDirectory();
        root.WriteFile("Programs/App.lnk", ShellLinkBuilder.Build(target: @"C:\Apps\app.exe"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsExactly<OperationCanceledException>(() => StartMenuScanner.Scan([root.Path], [], cts.Token));
    }

    [TestMethod]
    public void HundredsOfShortcuts_AreIndexedQuickly()
    {
        using var root = new TempDirectory();
        for (var i = 0; i < 400; i++)
        {
            root.WriteFile($"Programs/Vendor{i % 40}/App {i}.lnk", ShellLinkBuilder.Build(target: $@"C:\Apps\app{i}.exe", description: $"Application {i}"));
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var apps = Scan(root);
        watch.Stop();

        Assert.HasCount(400, apps);
        Assert.IsLessThan(1000, watch.ElapsedMilliseconds, $"Indexing took {watch.ElapsedMilliseconds} ms");
    }
}
