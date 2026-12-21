using Keynova.Application.Settings;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Tests.Shared;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class FileSearchTests
{
    private static async Task<(TempDirectory Temp, InMemorySettingsService Settings)> TreeAsync(bool includeHidden = false)
    {
        var temp = new TempDirectory();
        foreach (var file in new[]
        {
            "Documents/report",
            "Documents/Annual Report 2026.docx",
            "Documents/myreport.txt",
            "Documents/report-final.pdf",
            "Documents/old/reports.zip",
            "Projects/keynova/src/Program.cs",
            "Projects/keynova/node_modules/left-pad/report.js",
            "Projects/keynova/.git/config",
            "Projects/keynova/obj/report.cache",
            ".secrets/report.txt",
            "a/b/c/d/e/f/g/h/i/deep-report.txt",
        })
        {
            temp.WriteFile(file, [1]);
        }

        var settings = new InMemorySettingsService();
        await settings.UpdateAsync(s => s with { FileSearch = new FileSearchSettings { Folders = [temp.Path], IncludeHidden = includeHidden } });
        return (temp, settings);
    }

    [TestMethod]
    public async Task TheIndex_SkipsNoiseHiddenFilesAndVeryDeepFolders()
    {
        var (temp, settings) = await TreeAsync();
        using var _ = temp;
        using var index = new FileIndex(settings);

        var snapshot = await index.GetAsync();
        var names = snapshot.Entries.Select(e => Path.GetFileName(e.Path)).ToArray();

        CollectionAssert.Contains(names, "Program.cs");
        CollectionAssert.Contains(names, "reports.zip");
        CollectionAssert.DoesNotContain(names, "left-pad", "node_modules is skipped");
        CollectionAssert.DoesNotContain(names, "config", ".git is skipped");
        CollectionAssert.DoesNotContain(names, "report.cache", "obj is skipped");
        CollectionAssert.DoesNotContain(names, "report.txt", "hidden folders are skipped");
        CollectionAssert.DoesNotContain(names, "deep-report.txt", $"deeper than {FileIndex.MaxDepth} levels");
        Assert.IsTrue(snapshot.Entries.Single(e => e.Path.EndsWith("Projects", StringComparison.Ordinal)).IsDirectory);
    }

    [TestMethod]
    public async Task HiddenFiles_CanBeIncluded()
    {
        var (temp, settings) = await TreeAsync(includeHidden: true);
        using var _ = temp;
        using var index = new FileIndex(settings);

        var names = (await index.GetAsync()).Entries.Select(e => Path.GetFileName(e.Path)).ToArray();

        CollectionAssert.Contains(names, "report.txt");
        CollectionAssert.DoesNotContain(names, "config", "noise folders stay skipped");
    }

    [TestMethod]
    public async Task Search_RanksExactThenPrefixThenWordThenAnywhere()
    {
        var (temp, settings) = await TreeAsync();
        using var _ = temp;
        using var index = new FileIndex(settings);
        var snapshot = await index.GetAsync();

        var results = snapshot.Search("report", 10, CancellationToken.None).Select(e => Path.GetFileName(e.Path)).ToArray();

        // Exact name, then starts with the text (shorter first), then a word starting with it, then anywhere.
        CollectionAssert.AreEqual(new[] { "report", "reports.zip", "report-final.pdf", "Annual Report 2026.docx", "myreport.txt" }, results);
        Assert.AreEqual("Annual Report 2026.docx", Path.GetFileName(snapshot.Search("report 2026", 10, CancellationToken.None).Single().Path), "every word must match");
        Assert.IsEmpty(snapshot.Search("nothing-like-this", 10, CancellationToken.None));
        Assert.ThrowsExactly<OperationCanceledException>(() => snapshot.Search("report", 10, new CancellationToken(true)));
    }

    [TestMethod]
    public async Task ChangingTheFolders_RebuildsTheIndex()
    {
        var (temp, settings) = await TreeAsync();
        using var _ = temp;
        using var index = new FileIndex(settings);
        var first = await index.GetAsync();

        await settings.UpdateAsync(s => s with { Favorites = ["x"] });
        Assert.AreSame(first, await index.GetAsync(), "unrelated settings keep the index");

        await settings.UpdateAsync(s => s with { FileSearch = s.FileSearch with { Folders = [temp.Combine("Documents")] } });
        var second = await index.GetAsync();

        Assert.AreNotSame(first, second);
        Assert.IsFalse(second.Entries.Any(e => e.Path.Contains("Projects", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task AnUnusedIndex_IsReleased()
    {
        var (temp, settings) = await TreeAsync();
        using var _ = temp;
        using var index = new FileIndex(settings);
        await index.GetAsync();
        SpinWait.SpinUntil(() => index.IsLoaded, TimeSpan.FromSeconds(2));
        Assert.IsTrue(index.IsLoaded);

        var original = FileIndex.ReleaseAfter;
        FileIndex.ReleaseAfter = TimeSpan.FromMilliseconds(50);
        try
        {
            index.ScheduleRelease();
            Assert.IsTrue(SpinWait.SpinUntil(() => !index.IsLoaded, TimeSpan.FromSeconds(5)), "memory is given back after a while");

            await index.GetAsync();
            SpinWait.SpinUntil(() => index.IsLoaded, TimeSpan.FromSeconds(2));
            index.ScheduleRelease();
            await index.GetAsync();
            await Task.Delay(200);
            Assert.IsTrue(index.IsLoaded, "using it again cancels the release");
        }
        finally
        {
            FileIndex.ReleaseAfter = original;
        }
    }

    [TestMethod]
    public async Task SearchFiles_ListsFoldersFirstThenMatches()
    {
        var (temp, settings) = await TreeAsync();
        using var _ = temp;
        using var index = new FileIndex(settings);
        var shell = new FakeShell();
        var clipboard = new FakeClipboard();
        var command = new SearchFilesCommand(index, shell, clipboard);

        var start = await command.SearchAsync(string.Empty, CancellationToken.None);
        Assert.AreEqual("Folders", start.Single().Title);
        Assert.IsTrue(start.Single().Items.Any(i => i.Subtitle is not null || i.Title.Length > 0));
        Assert.IsTrue(start.Single().Items.Any(i => i.Id == "path:" + temp.Path), "the configured folder is offered");

        var sections = await command.SearchAsync("report", CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "Files" }, sections.Select(s => s.Title).ToArray());
        var pdf = sections[0].Items.Single(i => i.Title == "report-final.pdf");
        // Shown relative to the home folder ("~\AppData\…") when the temp folder is inside it, as on Windows.
        var documents = Path.Combine(temp.Path, "Documents");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var underHome = home.Length > 0
            && documents.StartsWith(home + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        Assert.AreEqual(underHome ? "~" + documents[home.Length..] : documents, pdf.Subtitle);
        CollectionAssert.AreEqual(new[] { "open", "reveal", "copy-path", "copy-name" }, pdf.Actions.Select(a => a.Id).ToArray());

        await pdf.Actions[0].Execute(CancellationToken.None);
        await pdf.Actions[1].Execute(CancellationToken.None);
        await pdf.Actions[2].Execute(CancellationToken.None);
        var path = Path.Combine(temp.Path, "Documents", "report-final.pdf");
        Assert.AreEqual(path, shell.OpenedPaths.Single());
        Assert.AreEqual(path, shell.Revealed.Single());
        Assert.AreEqual(path, clipboard.Text);

        var folders = await command.SearchAsync("keynova", CancellationToken.None);
        Assert.AreEqual("Open Folder", folders.Single(s => s.Title == "Folders").Items.Single().Actions[0].Title);
        command.OnClosed();
    }

    [TestMethod]
    public async Task Search_KeepsOnlyTheBestMatchesInOrder()
    {
        using var temp = new TempDirectory();
        for (var i = 0; i < 300; i++)
        {
            temp.WriteFile($"many/note-{i:D3}.txt", [1]);
        }

        temp.WriteFile("many/note", [1]);
        temp.WriteFile("deeper/than/the/rest/note-000.txt", [1]);
        var settings = new InMemorySettingsService();
        await settings.UpdateAsync(s => s with { FileSearch = new FileSearchSettings { Folders = [temp.Path] } });
        using var index = new FileIndex(settings);
        var snapshot = await index.GetAsync();

        var top = snapshot.Search("note", 4, CancellationToken.None);

        Assert.HasCount(4, top);
        Assert.AreEqual("note", Path.GetFileName(top[0].Path), "the exact name wins over three hundred longer ones");
        Assert.IsTrue(top.Skip(1).All(e => Path.GetFileName(e.Path).StartsWith("note-", StringComparison.Ordinal)));
        Assert.IsFalse(top.Any(e => e.Path.Contains("deeper", StringComparison.Ordinal)), "of equal names, the shorter path comes first");
        CollectionAssert.AreEqual(
            snapshot.Search("note", 400, CancellationToken.None).Take(4).Select(e => e.Path).ToArray(),
            top.Select(e => e.Path).ToArray(),
            "a short list is the start of the long one");
        Assert.IsEmpty(snapshot.Search("note", 0, CancellationToken.None));
    }

    [TestMethod]
    public async Task TheMainSearch_FindsFilesByName()
    {
        var (temp, settings) = await TreeAsync();
        using var _ = temp;
        for (var i = 0; i < 10; i++)
        {
            temp.WriteFile($"Documents/archive/report-{i}.txt", [1]);
        }

        using var index = new FileIndex(settings);
        var shell = new FakeShell();
        var provider = new FileResultProvider(index, shell, new FakeClipboard(), settings);
        Assert.AreEqual("Files", provider.Title);
        Assert.IsTrue(provider.IsEnabled);

        Assert.IsEmpty(await provider.SearchAsync("r", CancellationToken.None), "one letter says nothing about what is wanted");
        Assert.IsFalse(index.IsLoaded, "and doesn't build the index");

        var results = await provider.SearchAsync(" report ", CancellationToken.None);
        Assert.HasCount(FileResultProvider.ResultLimit, results, "few enough to leave the applications in view");
        Assert.AreEqual("report", results[0].Title);
        var path = Path.Combine(temp.Path, "Documents", "report");
        Assert.AreEqual(path, results[0].PreviewPath, "the selected file is previewed");
        Assert.AreEqual("Open File", results[0].Actions[0].Title);
        await results[0].Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual(path, shell.OpenedPaths.Single());

        var folder = (await provider.SearchAsync("keynova", CancellationToken.None)).Single();
        Assert.AreEqual("Folder", folder.Accessory);
        Assert.IsEmpty(await provider.SearchAsync("nothing-like-this", CancellationToken.None));
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.SearchAsync("report", new CancellationToken(true)));

        await settings.UpdateAsync(s => s with { FileSearch = s.FileSearch with { ShowInMainSearch = false } });
        Assert.IsFalse(provider.IsEnabled, "turned off in Settings");
        await settings.UpdateAsync(s => s with { FileSearch = s.FileSearch with { ShowInMainSearch = true }, DisabledCommands = [SearchFilesCommand.CommandId] });
        Assert.IsFalse(provider.IsEnabled, "turning Search Files off turns its results off everywhere");
    }

    [TestMethod]
    public async Task AfterTheLauncherCloses_TheMainSearchGivesTheIndexBack()
    {
        var (temp, settings) = await TreeAsync();
        using var _ = temp;
        using var index = new FileIndex(settings);
        var provider = new FileResultProvider(index, new FakeShell(), new FakeClipboard(), settings);
        await provider.SearchAsync("report", CancellationToken.None);
        Assert.IsTrue(index.IsLoaded);

        var original = FileIndex.ReleaseAfter;
        FileIndex.ReleaseAfter = TimeSpan.FromMilliseconds(50);
        try
        {
            provider.OnClosed();
            Assert.IsTrue(SpinWait.SpinUntil(() => !index.IsLoaded, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            FileIndex.ReleaseAfter = original;
        }
    }

    [TestMethod]
    public async Task TypedPaths_OpenFilesAndFolders()
    {
        var (temp, _) = await TreeAsync();
        using var __ = temp;
        var folder = temp.Combine("Documents");
        var file = temp.Combine("Documents", "report-final.pdf");

        Assert.AreEqual(folder, TypedTargets.ParseExistingPath(folder));
        Assert.AreEqual(file, TypedTargets.ParseExistingPath($"\"{file}\""), "quotes from a copied path are ignored");
        Assert.AreEqual(folder, TypedTargets.ParseExistingPath("~/Documents", home: temp.Path));
        Assert.IsNull(TypedTargets.ParseExistingPath(temp.Combine("missing")));
        Assert.IsNull(TypedTargets.ParseExistingPath("Documents"), "relative paths are not paths");
        Assert.IsNull(TypedTargets.ParseExistingPath(@"\\server\share"), "network paths could block typing");

        var shell = new FakeShell();
        var provider = new OpenTypedTargetProvider(shell, new FakeClipboard());
        var item = provider.GetResults(folder).Single().Item;
        Assert.AreEqual("Documents", item.Title);
        Assert.AreEqual("Open Folder", item.Actions[0].Title);
        await item.Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual(folder, shell.OpenedPaths.Single());
    }

    [TestMethod]
    public async Task TheShell_RefusesWhatItShouldNotOpen()
    {
        var shell = new ShellService();

        Assert.AreEqual(LaunchStatus.Failed, (await shell.OpenUrlAsync(new Uri("file:///etc/passwd"), CancellationToken.None)).Status);
        Assert.AreEqual(LaunchStatus.Failed, (await shell.OpenPathAsync("/definitely/not/here", CancellationToken.None)).Status);
        Assert.AreEqual(LaunchStatus.Failed, (await shell.RevealPathAsync("/definitely/not/here", CancellationToken.None)).Status);
    }
}
