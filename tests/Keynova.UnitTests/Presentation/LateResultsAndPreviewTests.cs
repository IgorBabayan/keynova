using Keynova.Application.Preview;
using Keynova.Application.Search;
using Keynova.Extensions.Abstractions;
using Keynova.Presentation.ViewModels;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Presentation;

/// <summary>A late group whose answers the test hands over when it chooses.</summary>
internal sealed class FakeDeferredProvider : IDeferredResultProvider
{
    public List<string> Queries { get; } = [];

    public List<TaskCompletionSource<IReadOnlyList<ListItem>>> Pending { get; } = [];

    public int Closed { get; private set; }

    public bool Enabled { get; set; } = true;

    public string Id => "test.late";

    public string Title => "Files";

    public bool IsEnabled => Enabled;

    public Task<IReadOnlyList<ListItem>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        var source = new TaskCompletionSource<IReadOnlyList<ListItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Pending.Add(source);
        return source.Task.WaitAsync(cancellationToken);
    }

    public void OnClosed() => Closed++;

    public static ListItem File(string name, string? path = null) => new()
    {
        Id = "path:" + name,
        Title = name,
        IconKey = "file",
        PreviewPath = path,
        Actions = [new ItemAction("open", "Open File", "file", _ => Task.FromResult(CommandResult.Done))],
    };
}

internal sealed class FakeFallbackProvider : IInlineResultProvider
{
    public string Id => "test.fallback";

    public string Title => "Fallback";

    public string Description => "Test";

    public string IconKey => "search";

    public IReadOnlyList<InlineResult> GetResults(string query) =>
        [new InlineResult(FakeDeferredProvider.File("Search the web for " + query), InlinePlacement.Fallback)];
}

[TestClass]
public sealed class LateResultsAndPreviewTests
{
    private static string[] Titles(LauncherViewModel vm) => vm.Results.Select(r => r.Title).ToArray();

    private static string[] Headers(LauncherViewModel vm) => vm.Rows.OfType<GroupHeaderRow>().Select(h => h.Title).ToArray();

    private static async Task Settle(LauncherViewModel vm, Func<bool> until)
    {
        for (var i = 0; i < 400 && !until(); i++)
        {
            await Task.Delay(5);
        }

        Assert.IsTrue(until(), $"rows: {string.Join(", ", Titles(vm))}");
    }

    private static (LauncherFixture Fixture, FakeDeferredProvider Provider) Create()
    {
        var provider = new FakeDeferredProvider();
        var settings = new InMemorySettingsService();
        var fixture = new LauncherFixture(
            inline: new InlineResultService([new FakeFallbackProvider()], settings),
            deferred: new DeferredResultService([provider]));
        return (fixture, provider);
    }

    [TestMethod]
    public async Task FileNames_ArriveUnderTheInstantResultsAndAboveTheFallbacks()
    {
        var (fixture, provider) = Create();
        using var _ = fixture;
        var vm = fixture.ViewModel;

        vm.Query = "fire";
        Assert.AreEqual("Firefox", vm.SelectedRow!.Title, "the instant results never wait for the files");
        CollectionAssert.AreEqual(new[] { "fire" }, provider.Queries);
        var firefox = vm.SelectedRow;
        var before = Titles(vm).Length;

        provider.Pending.Single().SetResult([FakeDeferredProvider.File("fire-drill.txt"), FakeDeferredProvider.File("Campfire")]);
        await Settle(vm, () => vm.Results.Count == before + 2);

        CollectionAssert.AreEqual(new[] { "Applications", "Files", "Use “fire” with…" }, Headers(vm));
        var titles = Titles(vm);
        Assert.AreEqual("fire-drill.txt", titles[^3]);
        Assert.AreEqual("Campfire", titles[^2]);
        Assert.AreEqual("Search the web for fire", titles[^1]);
        Assert.AreSame(firefox, vm.SelectedRow, "what Enter opens does not change when the files arrive");
        Assert.IsTrue(firefox.IsSelected);
        for (var i = 0; i < vm.Rows.Count; i++)
        {
            if (vm.Rows[i] is ResultRow row)
            {
                Assert.AreEqual(i, row.RowIndex, "every row knows where it is, for scrolling");
            }
        }

        vm.MoveSelection(100);
        Assert.AreEqual("Search the web for fire", vm.SelectedRow!.Title);
        vm.MoveSelection(-1);
        Assert.AreEqual("Open File", vm.PrimaryActionTitle);
    }

    [TestMethod]
    public async Task FileNames_ForTextNoLongerTyped_AreDropped()
    {
        var (fixture, provider) = Create();
        using var _ = fixture;
        var vm = fixture.ViewModel;

        vm.Query = "fi";
        vm.Query = "fir";
        var stale = provider.Pending[0];
        stale.TrySetResult([FakeDeferredProvider.File("stale.txt")]);
        provider.Pending[1].SetResult([FakeDeferredProvider.File("fir-tree.png")]);
        await Settle(vm, () => Titles(vm).Contains("fir-tree.png"));

        CollectionAssert.DoesNotContain(Titles(vm), "stale.txt");
        Assert.AreEqual(1, Headers(vm).Count(h => h == "Files"));

        vm.Query = string.Empty;
        CollectionAssert.DoesNotContain(Headers(vm), "Files", "nothing typed: no file search");
        Assert.HasCount(2, provider.Queries);
    }

    [TestMethod]
    public async Task WithNoOtherResults_TheFirstFileIsSelected()
    {
        var provider = new FakeDeferredProvider();
        using var fixture = new LauncherFixture(deferred: new DeferredResultService([provider]));
        var vm = fixture.ViewModel;

        vm.Query = "qqqzzz";
        Assert.IsTrue(vm.IsEmpty);

        provider.Pending.Single().SetResult([FakeDeferredProvider.File("qqqzzz.md")]);
        await Settle(vm, () => vm.Results.Count == 1);

        Assert.IsFalse(vm.IsEmpty);
        Assert.AreEqual("qqqzzz.md", vm.SelectedRow!.Title);
    }

    [TestMethod]
    public void AHiddenLauncher_SearchesNoFiles()
    {
        var (fixture, provider) = Create();
        using var _ = fixture;
        var vm = fixture.ViewModel;
        vm.Query = "fire";

        vm.OnHidden();
        Assert.AreEqual(1, provider.Closed, "the file index may be given back");

        // The application index changing behind a hidden launcher must not wake the file index.
        vm.Refresh();
        Assert.HasCount(1, provider.Queries);

        vm.OnOpening();
        vm.Query = "fired";
        Assert.AreEqual("fired", provider.Queries[^1]);
    }

    [TestMethod]
    public void ADisabledProvider_IsNotAsked_AndAFailingOneIsSkipped()
    {
        var off = new FakeDeferredProvider { Enabled = false };
        var service = new DeferredResultService([off]);
        Assert.IsNull(service.Search("report", CancellationToken.None), "nothing to wait for");
        Assert.IsEmpty(off.Queries);
        Assert.IsNull(new DeferredResultService([new FakeDeferredProvider()]).Search("   ", CancellationToken.None));

        var failing = new FakeDeferredProvider();
        var working = new FakeDeferredProvider();
        var pending = new DeferredResultService([failing, working]).Search(" report ", CancellationToken.None)!;
        CollectionAssert.AreEqual(new[] { "report" }, working.Queries);
        failing.Pending.Single().SetException(new IOException("disk"));
        working.Pending.Single().SetResult([FakeDeferredProvider.File("report.txt")]);

        var groups = pending.GetAwaiter().GetResult();
        Assert.AreEqual("Files", groups.Single().Title);
        Assert.AreEqual("report.txt", groups.Single().Items.Single().Title);
        Assert.AreEqual(SearchItemKind.Result, groups.Single().Items.Single().Kind);
    }

    [TestMethod]
    public async Task SelectingAFile_ShowsItBesideTheResults()
    {
        var folder = Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var notes = Path.Combine(folder, "notes.txt");
            File.WriteAllText(notes, "first line\nsecond line");
            var list = new FakeListCommand
            {
                Results = _ => [new ListSection("Files", [FakeDeferredProvider.File("notes.txt", notes), FakeDeferredProvider.File("no-preview"), FakeDeferredProvider.File("folder", folder)])],
            };
            using var fixture = new LauncherFixture();
            var vm = fixture.ViewModel;
            Assert.IsFalse(vm.Preview.IsOpen, "applications and commands have no preview");

            vm.EnterList(list);
            Assert.IsTrue(vm.Preview.IsOpen);
            Assert.AreEqual("notes.txt", vm.Preview.Title, "the name shows at once; the content follows");
            await vm.Preview.Loading;

            Assert.AreEqual("first line\nsecond line", vm.Preview.Text);
            Assert.IsTrue(vm.Preview.HasText);
            Assert.IsFalse(vm.Preview.ShowsPlaceholder);
            CollectionAssert.AreEqual(new[] { "Size", "Modified", "Where" }, vm.Preview.Metadata.Select(m => m.Label).ToArray());
            Assert.AreEqual("22 bytes", vm.Preview.Metadata[0].Value);

            vm.MoveSelection(1);
            Assert.IsFalse(vm.Preview.IsOpen, "a row without a file closes the pane");
            Assert.IsFalse(vm.Preview.HasText);

            vm.MoveSelection(1);
            await vm.Preview.Loading;
            Assert.IsTrue(vm.Preview.ShowsPlaceholder);
            Assert.AreEqual("folder", vm.Preview.IconKey);
            Assert.AreEqual("1 item", vm.Preview.Message);

            vm.OnHidden();
            Assert.IsFalse(vm.Preview.IsOpen, "nothing is read for a hidden launcher");
            Assert.IsNull(vm.Preview.Path);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    public async Task ThePreview_CanBeTurnedOff_AndOnlyTheLastSelectionIsRead()
    {
        var folder = Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var a = Path.Combine(folder, "a.txt");
            var b = Path.Combine(folder, "b.png");
            File.WriteAllText(a, "A");
            File.WriteAllBytes(b, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 8, 0, 0, 0, 4, 8, 6, 0, 0, 0, 0, 0, 0, 0]);
            var list = new FakeListCommand
            {
                Results = _ => [new ListSection("Files", [FakeDeferredProvider.File("a.txt", a), FakeDeferredProvider.File("b.png", b)])],
            };
            using var fixture = new LauncherFixture();
            var vm = fixture.ViewModel;
            var decoded = new List<string>();
            var picture = new FakePicture();
            vm.Preview.DecodeImage = (preview, _) =>
            {
                lock (decoded)
                {
                    decoded.Add(preview.Name);
                }

                return picture;
            };

            vm.EnterList(list);
            var first = vm.Preview.Loading;
            vm.MoveSelection(1);
            await first;
            await vm.Preview.Loading;

            Assert.AreEqual("b.png", vm.Preview.Title);
            Assert.IsFalse(vm.Preview.HasText, "the file passed over on the way was never shown");
            Assert.AreSame(picture, vm.Preview.Image);
            CollectionAssert.AreEqual(new[] { "b.png" }, decoded);
            CollectionAssert.Contains(vm.Preview.Metadata.Select(m => m.Value).ToArray(), "8 × 4");

            vm.MoveSelection(-1);
            await vm.Preview.Loading;
            Assert.IsTrue(picture.Disposed, "a picture no longer shown is freed");
            Assert.AreEqual("A", vm.Preview.Text);

            await fixture.Settings.UpdateAsync(s => s with { FileSearch = s.FileSearch with { ShowPreview = false } });
            vm.MoveSelection(1);
            Assert.IsFalse(vm.Preview.IsOpen);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    public void TheDetails_SayHowBigAndWhichWayUp()
    {
        var rows = PreviewViewModel.Describe(new FilePreview
        {
            Path = Path.Combine(Path.GetTempPath(), "photo.jpg"),
            Name = "photo.jpg",
            Kind = FilePreviewKind.Image,
            Size = 3 * 1024 * 1024,
            Image = new ImageInfo(4000, 3000, 90),
        });

        CollectionAssert.AreEqual(new[] { "Size", "Dimensions", "Where" }, rows.Select(r => r.Label).ToArray());
        Assert.AreEqual("3 MB", rows[0].Value);
        Assert.AreEqual("3000 × 4000", rows[1].Value, "as the photo is looked at, not as it is stored");
    }

    private sealed class FakePicture : Avalonia.Media.IImage, IDisposable
    {
        public bool Disposed { get; private set; }

        public Avalonia.Size Size => new(8, 4);

        public void Draw(Avalonia.Media.DrawingContext context, Avalonia.Rect sourceRect, Avalonia.Rect destRect)
        {
        }

        public void Dispose() => Disposed = true;
    }
}
