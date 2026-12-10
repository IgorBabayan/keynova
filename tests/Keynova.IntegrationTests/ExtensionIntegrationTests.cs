using System.Text.Json;
using System.Text.Json.Nodes;
using Keynova.Application.Commands;
using Keynova.Application.Extensions;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.Hosting;
using Keynova.Tests.Shared;

namespace Keynova.IntegrationTests;

/// <summary>Real extension programs (the test extension) run through the registry and host.</summary>
[TestClass]
[DoNotParallelize]
public sealed class ExtensionIntegrationTests
{
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly TempDirectory _temp = new();

        public Fixture(string permissions = "[\"clipboard\"]", string version = "1.0.0")
        {
            Source = WriteExtension("source", permissions, version);
            Directories = new ExtensionDirectories(_temp.Combine("bundled"), _temp.Combine("user"), _temp.Combine("data"));
            Directory.CreateDirectory(Directories.User);
            Copy(Source, Path.Combine(Directories.User, "com.test.sample"));
            Registry = new ExtensionRegistry(Directories, Settings, Clipboard, Shell);
        }

        public string Source { get; }

        public ExtensionDirectories Directories { get; }

        public InMemorySettingsService Settings { get; } = new();

        public FakeClipboard Clipboard { get; } = new();

        public FakeShell Shell { get; } = new();

        public ExtensionRegistry Registry { get; }

        public string InstalledDirectory => Path.Combine(Directories.User, "com.test.sample");

        public string WriteExtension(string name, string permissions, string version)
        {
            var directory = _temp.Combine(name);
            Directory.CreateDirectory(directory);
            foreach (var file in new[] { "Keynova.TestExtension.dll", "Keynova.TestExtension.runtimeconfig.json", "Keynova.TestExtension.deps.json" })
            {
                File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(directory, file), overwrite: true);
            }

            File.WriteAllText(Path.Combine(directory, ExtensionManifest.FileName), $$"""
                {
                  "id": "com.test.sample",
                  "name": "Sample",
                  "version": "{{version}}",
                  "author": "Tests",
                  "permissions": {{permissions}},
                  "main": { "runtime": "dotnet", "path": "Keynova.TestExtension.dll" },
                  "commands": [
                    { "id": "hello", "title": "Say Hello" },
                    { "id": "env", "title": "Environment" },
                    { "id": "sneaky", "title": "Sneaky" },
                    { "id": "copy", "title": "Copy From Extension" },
                    { "id": "fail", "title": "Fail" },
                    { "id": "pid", "title": "Process Id" },
                    { "id": "crash", "title": "Crash" },
                    { "id": "hang", "title": "Hang" },
                    { "id": "echo", "title": "Echo", "mode": "list", "placeholder": "Type to echo…" },
                    { "id": "about", "title": "About", "mode": "detail" },
                    { "id": "note", "title": "New Note", "mode": "form", "form": { "submitLabel": "Save Note", "fields": [
                      { "id": "title", "label": "Title", "required": true },
                      { "id": "priority", "label": "Priority", "type": "dropdown", "default": "low", "options": [ { "value": "low", "label": "Low" }, { "value": "high", "label": "High" } ] },
                      { "id": "pinned", "label": "Pinned", "type": "checkbox" }
                    ] } }
                  ]
                }
                """);
            return directory;
        }

        public async Task<IKeynovaCommand> ApprovedCommand(string id)
        {
            if (Registry.Extensions.Single().State != ExtensionState.Enabled)
            {
                await Registry.SetEnabledAsync("com.test.sample", true);
            }

            return Registry.GetCommands().Single(c => c.Id == "ext.com.test.sample." + id);
        }

        public async ValueTask DisposeAsync()
        {
            await Registry.DisposeAsync();
            _temp.Dispose();
        }

        private static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from))
            {
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            }
        }
    }

    [TestMethod]
    public async Task CodeExtensions_StayOff_UntilApproved_AndAgainAfterAskingForMore()
    {
        await using var fixture = new Fixture();
        var changes = 0;
        fixture.Registry.Changed += (_, _) => changes++;

        Assert.AreEqual(ExtensionState.NeedsApproval, fixture.Registry.Extensions.Single().State);
        Assert.IsEmpty(fixture.Registry.GetCommands(), "nothing runs before approval");

        await fixture.Registry.SetEnabledAsync("com.test.sample", true);
        Assert.AreEqual(ExtensionState.Enabled, fixture.Registry.Extensions.Single().State);
        Assert.HasCount(11, fixture.Registry.GetCommands());
        Assert.AreEqual(1, changes);
        Assert.AreEqual("1.0.0;Dotnet:Keynova.TestExtension.dll;clipboard", fixture.Settings.Current.Extensions.Approvals["com.test.sample"]);

        // An update that also wants to open links must be approved again.
        File.Delete(Path.Combine(fixture.InstalledDirectory, ExtensionManifest.FileName));
        var updated = fixture.WriteExtension("update", "[\"clipboard\", \"open-urls\"]", "1.1.0");
        File.Copy(Path.Combine(updated, ExtensionManifest.FileName), Path.Combine(fixture.InstalledDirectory, ExtensionManifest.FileName));
        fixture.Registry.Scan();
        Assert.AreEqual(ExtensionState.NeedsApproval, fixture.Registry.Extensions.Single().State);
        Assert.IsEmpty(fixture.Registry.GetCommands());

        await fixture.Registry.SetEnabledAsync("com.test.sample", false);
        Assert.AreEqual(ExtensionState.Disabled, fixture.Registry.Extensions.Single().State);
        Assert.IsFalse(fixture.Settings.Current.Extensions.Approvals.ContainsKey("com.test.sample"), "turning it off forgets the approval");
    }

    [TestMethod]
    public async Task Commands_RunInTheExtensionsOwnProcess()
    {
        await using var fixture = new Fixture();
        Environment.SetEnvironmentVariable("KEYNOVA_TEST_SECRET", "hunter2");
        try
        {
            var hello = await fixture.ApprovedCommand("hello");
            Assert.AreEqual("Sample", hello.Subtitle);
            Assert.AreEqual("Hello from the test extension", (await hello.ExecuteAsync(CancellationToken.None)).Message);

            var environment = await (await fixture.ApprovedCommand("env")).ExecuteAsync(CancellationToken.None);
            Assert.AreEqual("secret=none data-ok cwd=com.test.sample", environment.Message, "Keynova's environment isn't passed on; the extension gets its own data folder");
            Assert.IsTrue(Directory.Exists(Path.Combine(fixture.Directories.Data, "com.test.sample")));

            var failed = await (await fixture.ApprovedCommand("fail")).ExecuteAsync(CancellationToken.None);
            Assert.AreEqual(CommandStatus.Failed, failed.Status);
            Assert.AreEqual("It went wrong on purpose.", failed.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("KEYNOVA_TEST_SECRET", null);
        }
    }

    [TestMethod]
    public async Task Permissions_AreEnforced()
    {
        await using var fixture = new Fixture();

        var sneaky = await (await fixture.ApprovedCommand("sneaky")).ExecuteAsync(CancellationToken.None);
        Assert.AreEqual("url/open answered Object", sneaky.Message, "the extension got an error back");
        Assert.IsEmpty(fixture.Shell.OpenedUrls, "no link was opened without the permission");

        Assert.AreEqual("copied", (await (await fixture.ApprovedCommand("copy")).ExecuteAsync(CancellationToken.None)).Message);
        Assert.AreEqual("from the extension", fixture.Clipboard.Text, "clipboard was allowed");

        var about = (IDetailCommand)await fixture.ApprovedCommand("about");
        var page = await about.LoadAsync(CancellationToken.None);
        var opened = await page.Actions.Single().Execute(CancellationToken.None);
        Assert.AreEqual(CommandStatus.Failed, opened.Status);
        StringAssert.Contains(opened.Message, "permission");
        Assert.IsEmpty(fixture.Shell.OpenedUrls);
    }

    [TestMethod]
    public async Task Lists_DetailPages_AndForms_Work()
    {
        await using var fixture = new Fixture("[\"clipboard\", \"open-urls\"]");

        var echo = (IListCommand)await fixture.ApprovedCommand("echo");
        Assert.AreEqual("Type to echo…", echo.Placeholder);
        var sections = await echo.SearchAsync("abc", CancellationToken.None);
        var item = sections.Single().Items.Single();
        Assert.AreEqual("Echo", sections.Single().Title);
        Assert.AreEqual(("ext.com.test.sample.echo:echo", "abc", "echoed", "3"), (item.Id, item.Title, item.Subtitle, item.Accessory));
        Assert.AreEqual("shout: ECHO", (await item.Actions[0].Execute(CancellationToken.None)).Message);
        Assert.IsFalse(item.Actions[0].HidesLauncher);
        await item.Actions[1].Execute(CancellationToken.None);
        Assert.AreEqual("abc", fixture.Clipboard.Text);
        Assert.AreEqual("About abc", item.Detail!.Title);

        Assert.IsEmpty(await echo.SearchAsync("none", CancellationToken.None));
        Assert.AreEqual("Nothing echoes here.", echo.EmptyMessage);

        var about = (IDetailCommand)await fixture.ApprovedCommand("about");
        var page = await about.LoadAsync(CancellationToken.None);
        Assert.AreEqual(("About the test extension", "Line one\nLine two", true), (page.Title, page.Text, page.Monospace));
        Assert.AreEqual(new DetailMetadata("Version", "1.0.0"), page.Metadata.Single());
        await page.Actions.Single().Execute(CancellationToken.None);
        Assert.AreEqual(new Uri("https://example.com/test"), fixture.Shell.OpenedUrls.Single());

        var note = (IFormCommand)await fixture.ApprovedCommand("note");
        Assert.AreEqual("Save Note", note.Form.SubmitLabel);
        var missing = await note.SubmitAsync(new Dictionary<string, string> { ["priority"] = "low" }, CancellationToken.None);
        Assert.AreEqual("Title is required.", missing.Message, "checked before the extension is asked");
        var saved = await note.SubmitAsync(new Dictionary<string, string> { ["title"] = "Groceries", ["priority"] = "high", ["pinned"] = "true" }, CancellationToken.None);
        Assert.AreEqual("Saved Groceries (high, pinned=true)", saved.Message);
        var refused = await note.SubmitAsync(new Dictionary<string, string> { ["title"] = "fail", ["priority"] = "low", ["pinned"] = "false" }, CancellationToken.None);
        Assert.AreEqual("The extension refused that title.", refused.Message);
    }

    [TestMethod]
    public async Task CrashesAndHangs_DontTakeKeynovaDown()
    {
        await using var fixture = new Fixture();
        var original = ExternalCommands.RunTimeout;
        ExternalCommands.RunTimeout = TimeSpan.FromSeconds(2);
        try
        {
            var crashed = await (await fixture.ApprovedCommand("crash")).ExecuteAsync(CancellationToken.None);
            Assert.AreEqual(CommandStatus.Failed, crashed.Status);
            StringAssert.Contains(crashed.Message, "stopped");

            Assert.AreEqual("Hello from the test extension", (await (await fixture.ApprovedCommand("hello")).ExecuteAsync(CancellationToken.None)).Message, "started again");

            var hung = await (await fixture.ApprovedCommand("hang")).ExecuteAsync(CancellationToken.None);
            StringAssert.Contains(hung.Message, "didn't answer in time");
            Assert.AreEqual("Hello from the test extension", (await (await fixture.ApprovedCommand("hello")).ExecuteAsync(CancellationToken.None)).Message, "still answering other requests");
        }
        finally
        {
            ExternalCommands.RunTimeout = original;
        }
    }

    [TestMethod]
    public async Task AProgramWhoseOutputClosed_CountsAsStopped()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Needs a shell that can close its own output; the code under test is the same on Windows.");
        }

        // A crash as Keynova sees it on a busy machine: the output has closed, but the system hasn't reported the
        // exit yet. Treated as running, the next command was written to the dead program ("isn't running") instead
        // of starting it again. Here the program closes its output and stays, to hold that moment.
        using var temp = new TempDirectory();
        var environment = new Dictionary<string, string> { ["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin" };
        await using var program = ExtensionProcess.Start("Closer", "/bin/sh", ["-c", "exec >&-; sleep 30"], temp.Path, environment, (_, _, _) => Task.FromResult<JsonNode?>(null));

        Assert.IsTrue(SpinWait.SpinUntil(() => program.HasExited, TimeSpan.FromSeconds(5)), "it can't answer any more, so it is stopped");
        var refused = await Assert.ThrowsExactlyAsync<ExtensionException>(() => program.RequestAsync("hello", null, TimeSpan.FromSeconds(5), CancellationToken.None));
        StringAssert.Contains(refused.Message, "isn't running", "refused at once rather than after the timeout");
    }

    [TestMethod]
    public async Task IdleExtensions_AreStopped_AndTurningOffStopsThem()
    {
        await using var fixture = new Fixture();
        var original = ExtensionHost.IdleTimeout;
        ExtensionHost.IdleTimeout = TimeSpan.FromMilliseconds(300);
        try
        {
            var hello = await fixture.ApprovedCommand("hello");
            await hello.ExecuteAsync(CancellationToken.None);
            var host = HostOf(fixture);
            Assert.IsTrue(host.IsRunning);
            Assert.IsTrue(SpinWait.SpinUntil(() => !host.IsRunning, TimeSpan.FromSeconds(5)), "stopped when idle");

            await hello.ExecuteAsync(CancellationToken.None);
            await fixture.Registry.SetEnabledAsync("com.test.sample", false);
            Assert.IsTrue(SpinWait.SpinUntil(() => !host.IsRunning, TimeSpan.FromSeconds(5)), "turning it off ends its program");
            Assert.IsEmpty(fixture.Registry.GetCommands());
        }
        finally
        {
            ExtensionHost.IdleTimeout = original;
        }
    }

    [TestMethod]
    public async Task TurningOffThenRemoving_WaitsForTheProgramToExit()
    {
        await using var fixture = new Fixture();
        var pid = int.Parse((await (await fixture.ApprovedCommand("pid")).ExecuteAsync(CancellationToken.None)).Message!, System.Globalization.CultureInfo.InvariantCulture);

        await fixture.Registry.SetEnabledAsync("com.test.sample", false);
        await fixture.Registry.UninstallAsync("com.test.sample");

        // On Windows a running program's files are locked, so removal only works once it has exited.
        Assert.IsFalse(Directory.Exists(fixture.InstalledDirectory));
        Assert.IsTrue(HasExited(pid), "the extension's program was stopped, not left running");
    }

    private static bool HasExited(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    [TestMethod]
    public async Task Extensions_InstallFromAFolder_AndRemoveCleanly()
    {
        await using var fixture = new Fixture();
        await fixture.Registry.UninstallAsync("com.test.sample");
        Assert.IsEmpty(fixture.Registry.Extensions);
        Assert.IsFalse(Directory.Exists(fixture.InstalledDirectory));

        Assert.IsNull(await fixture.Registry.InstallAsync(fixture.Source));
        Assert.IsTrue(File.Exists(Path.Combine(fixture.InstalledDirectory, "Keynova.TestExtension.dll")));
        Assert.AreEqual(ExtensionState.NeedsApproval, fixture.Registry.Extensions.Single().State, "installing isn't approving");

        await fixture.Registry.SetEnabledAsync("com.test.sample", true);
        await (await fixture.ApprovedCommand("hello")).ExecuteAsync(CancellationToken.None);
        await fixture.Registry.UninstallAsync("com.test.sample");
        Assert.IsFalse(Directory.Exists(Path.Combine(fixture.Directories.Data, "com.test.sample")), "its data goes too");
        Assert.IsEmpty(fixture.Settings.Current.Extensions.Approvals);

        var broken = Path.Combine(Path.GetDirectoryName(fixture.Source)!, "broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, ExtensionManifest.FileName), "{ \"id\": \"Bad Id\" }");
        StringAssert.Contains(await fixture.Registry.InstallAsync(broken), "id must be");
    }

    [TestMethod]
    public async Task BrokenExtensions_AreListedWithTheReason()
    {
        await using var fixture = new Fixture();
        var broken = Path.Combine(fixture.Directories.User, "broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, ExtensionManifest.FileName), "{ not json");

        fixture.Registry.Scan();

        var entry = fixture.Registry.Extensions.Single(e => e.State == ExtensionState.Broken);
        StringAssert.Contains(entry.Error, "isn't valid JSON");
        var info = ((IExtensionManager)fixture.Registry).Extensions.Single(e => e.Id == "broken");
        Assert.AreEqual(ExtensionState.Broken, info.State);
    }

    [TestMethod]
    public async Task TheBundledThemesExtension_IsOnWithoutApproval()
    {
        using var temp = new TempDirectory();
        await using var registry = new ExtensionRegistry(
            new ExtensionDirectories(Path.Combine(AppContext.BaseDirectory, "extensions"), temp.Combine("user"), temp.Combine("data")),
            new InMemorySettingsService(), new FakeClipboard(), new FakeShell());

        var themes = registry.Extensions.Single(e => e.Id == "keynova.themes");
        Assert.AreEqual(ExtensionState.Enabled, themes.State, "colours only: nothing to approve");
        Assert.IsTrue(themes.IsBundled);
        CollectionAssert.AreEquivalent(
            new[] { "Night Owl", "Light Owl", "Catppuccin Mocha", "Catppuccin Macchiato", "Catppuccin Frappé", "Catppuccin Latte" },
            registry.Schemes.Select(s => s.Name).ToArray());
        Assert.IsEmpty(registry.GetCommands());

        await registry.SetEnabledAsync("keynova.themes", false);
        Assert.IsEmpty(registry.Schemes, "turned off: its schemes go away");
        StringAssert.Contains(await registry.InstallAsync(Path.Combine(AppContext.BaseDirectory, "extensions", "keynova.themes")), "comes with Keynova");
    }

    [TestMethod]
    public async Task ExtensionCommands_JoinSearch_WhenApproved()
    {
        await using var fixture = new Fixture();
        var registry = new CommandRegistry([new FakeCommand("keynova.quit", "Quit Keynova", "power")], [fixture.Registry]);
        var changed = 0;
        registry.Changed += (_, _) => changed++;

        Assert.HasCount(1, registry.Commands);
        await fixture.Registry.SetEnabledAsync("com.test.sample", true);

        Assert.AreEqual(1, changed);
        Assert.HasCount(12, registry.Commands);
        Assert.IsNotNull(registry.Find("ext.com.test.sample.hello"));
    }

    private static ExtensionHost HostOf(Fixture fixture)
    {
        var field = typeof(ExtensionRegistry).GetField("_hosts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return ((Dictionary<string, ExtensionHost>)field.GetValue(fixture.Registry)!).Values.Single();
    }
}
