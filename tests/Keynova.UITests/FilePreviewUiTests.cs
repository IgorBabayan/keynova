using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Keynova.Application.Search;
using Keynova.Presentation.Services;
using Keynova.Tests.Shared;

namespace Keynova.UITests;

[TestClass]
public sealed class FilePreviewUiTests
{
    private static ListItem File(string title, string? path) => new()
    {
        Id = "path:" + title,
        Title = title,
        IconKey = "file",
        PreviewPath = path,
        Actions = [new ItemAction("open", "Open File", "file", _ => Task.FromResult(CommandResult.Done))],
    };

    /// <summary>A real picture file, as wide and tall as asked.</summary>
    private static void SavePicture(string path, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xF2;
            pixels[i + 1] = 0x65;
            pixels[i + 2] = 0x58;
            pixels[i + 3] = 0xFF;
        }

        using var bitmap = (Bitmap)IconCache.ToBitmap(new IconImage(width, height, pixels));
        bitmap.Save(path, new PngBitmapEncoderOptions());
    }

    /// <summary>Waits for the file to be read off the UI thread, then lets the UI show it.</summary>
    private static async Task Loaded(LauncherUi ui)
    {
        await ui.ViewModel.Preview.Loading;
        LauncherUi.Pump();
    }

    [TestMethod]
    public void ASelectedFile_IsShownBesideTheResults() => HeadlessSetup.Run(async () =>
    {
        var folder = Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var picture = Path.Combine(folder, "wide.png");
            var notes = Path.Combine(folder, "notes.md");
            SavePicture(picture, 1600, 400);
            System.IO.File.WriteAllText(notes, "# Notes\n\nA line long enough to run past the edge of the pane: " + new string('x', 300));

            using var ui = new LauncherUi(builtIns: true);
            var pane = ui.Window.FindControl<Border>("PreviewPane")!;
            var results = ui.Window.FindControl<ScrollViewer>("ResultsScroller")!;
            var fullWidth = results.Bounds.Width;
            Assert.IsFalse(pane.IsVisible, "applications and commands keep the whole width");

            ui.List.Results = _ => [new ListSection("Files", [File("wide.png", picture), File("notes.md", notes), File("Rebuild", null)])];
            ui.ViewModel.EnterList(ui.List);
            LauncherUi.Pump();
            await Loaded(ui);

            Assert.IsTrue(pane.IsVisible);
            Assert.AreEqual(320, pane.Bounds.Width);
            Assert.AreEqual(fullWidth - 320, results.Bounds.Width, 0.5, "the results make room");
            var image = ui.Window.FindControl<Image>("PreviewImage")!;
            Assert.IsTrue(image.IsEffectivelyVisible);
            var shown = (Bitmap)ui.ViewModel.Preview.Image!;
            Assert.AreEqual(Keynova.Presentation.ViewModels.PreviewImages.MaxSide, shown.PixelSize.Width, "decoded at the size it is shown, not in full");
            Assert.AreEqual(160, shown.PixelSize.Height);
            Assert.IsTrue(image.Bounds.Width <= 320 - 28 + 0.5, "inside the pane");
            Assert.AreEqual(4, image.Bounds.Width / image.Bounds.Height, 0.05, "in its own proportions");
            Assert.AreEqual("wide.png", ui.Window.FindControl<TextBlock>("PreviewTitle")!.Text);
            var details = ui.Window.FindControl<ItemsControl>("PreviewMetadata")!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            CollectionAssert.Contains(details, "Dimensions");
            CollectionAssert.Contains(details, "1600 × 400");
            Assert.IsInstanceOfType<TextBox>(ui.Focused, "typing still goes to the search box");

            ui.Press(PhysicalKey.ArrowDown);
            await Loaded(ui);

            var text = ui.Window.FindControl<TextBlock>("PreviewText")!;
            Assert.IsTrue(text.IsEffectivelyVisible);
            Assert.IsFalse(image.IsEffectivelyVisible);
            StringAssert.StartsWith(text.Text, "# Notes");
            Assert.IsNull(ui.ViewModel.Preview.Image, "the picture is freed");
            Assert.AreEqual(320, pane.Bounds.Width, "a long line is cut at the edge, it does not widen the pane");

            ui.Press(PhysicalKey.ArrowDown);
            Assert.IsFalse(pane.IsVisible, "a result that isn't a file takes the whole width back");
            Assert.AreEqual(fullWidth, results.Bounds.Width, 0.5);

            ui.Press(PhysicalKey.ArrowUp);
            await Loaded(ui);
            Assert.IsTrue(pane.IsVisible);
            ui.ViewModel.OnHidden();
            LauncherUi.Pump();
            Assert.IsFalse(pane.IsVisible);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    });

    [TestMethod]
    public void APhotoStoredOnItsSide_StandsUpright() => HeadlessSetup.Run(async () =>
    {
        var folder = Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            // As a phone writes it: 400 × 200 pixels lying on their side, and a note (EXIF orientation 6) saying so.
            var pixels = Path.Combine(folder, "pixels.png");
            SavePicture(pixels, 400, 200);
            var photo = Path.Combine(folder, "photo.jpg");
            System.IO.File.WriteAllBytes(photo,
            [
                0xFF, 0xD8,
                0xFF, 0xE1, 0x00, 0x24, .. "Exif\0\0"u8, .. "MM"u8, 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0, 0, 0,
                0xFF, 0xC0, 0x00, 0x11, 8, 0x00, 0xC8, 0x01, 0x90, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            ]);

            using var ui = new LauncherUi(builtIns: true);
            ui.ViewModel.Preview.DecodeImage = (_, _) => new Bitmap(pixels);
            ui.List.Results = _ => [new ListSection("Files", [File("photo.jpg", photo)])];
            ui.ViewModel.EnterList(ui.List);
            LauncherUi.Pump();
            await Loaded(ui);

            Assert.AreEqual(90, ui.ViewModel.Preview.Rotation);
            var rotator = ui.Window.FindControl<LayoutTransformControl>("PreviewRotator")!;
            Assert.IsInstanceOfType<Avalonia.Media.RotateTransform>(rotator.LayoutTransform);
            Assert.AreEqual(0.5, rotator.Bounds.Width / rotator.Bounds.Height, 0.02, "taller than wide, as it was taken");
            var details = ui.Window.FindControl<ItemsControl>("PreviewMetadata")!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            CollectionAssert.Contains(details, "200 × 400");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    });

    [TestMethod]
    public void FilesFoundByName_JoinTheMainSearch() => HeadlessSetup.Run(async () =>
    {
        var folder = Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Keynova.Extensions.BuiltIn.FileIndex? index = null;
        try
        {
            System.IO.File.WriteAllText(Path.Combine(folder, "firewall-rules.txt"), "allow 443\ndeny all");
            System.IO.File.WriteAllText(Path.Combine(folder, "unrelated.txt"), "x");
            var shell = new FakeShell();
            using var ui = new LauncherUi(deferred: settings =>
            {
                settings.UpdateAsync(s => s with { FileSearch = s.FileSearch with { Folders = [folder] } }).GetAwaiter().GetResult();
                index = new Keynova.Extensions.BuiltIn.FileIndex(settings);
                return new DeferredResultService([new Keynova.Extensions.BuiltIn.FileResultProvider(index, shell, new FakeClipboard(), settings)]);
            });
            var pane = ui.Window.FindControl<Border>("PreviewPane")!;

            ui.Type("fire");
            Assert.AreEqual("Firefox", ui.ViewModel.SelectedRow!.Title, "applications show at once");
            for (var i = 0; i < 500 && ui.ViewModel.Results.All(r => r.Title != "firewall-rules.txt"); i++)
            {
                await Task.Delay(10);
                LauncherUi.Pump();
            }

            var titles = ui.ViewModel.Results.Select(r => r.Title).ToArray();
            CollectionAssert.Contains(titles, "firewall-rules.txt");
            CollectionAssert.DoesNotContain(titles, "unrelated.txt");
            CollectionAssert.Contains(ui.ViewModel.Rows.OfType<Keynova.Presentation.ViewModels.GroupHeaderRow>().Select(h => h.Title).ToArray(), "Files");
            Assert.AreEqual("Firefox", ui.ViewModel.SelectedRow!.Title, "Enter still opens what it did");
            Assert.IsFalse(pane.IsVisible);

            while (ui.ViewModel.SelectedRow!.Title != "firewall-rules.txt")
            {
                var before = ui.ViewModel.SelectedIndex;
                ui.Press(PhysicalKey.ArrowDown);
                Assert.AreNotEqual(before, ui.ViewModel.SelectedIndex, "the file can be reached with the arrow keys");
            }

            await Loaded(ui);
            Assert.IsTrue(pane.IsVisible);
            StringAssert.StartsWith(ui.Window.FindControl<TextBlock>("PreviewText")!.Text, "allow 443");

            ui.Press(PhysicalKey.Enter);
            SpinWait.SpinUntil(() => shell.OpenedPaths.Count > 0, TimeSpan.FromSeconds(2));
            Assert.AreEqual(Path.Combine(folder, "firewall-rules.txt"), shell.OpenedPaths.Single());
        }
        finally
        {
            index?.Dispose();
            Directory.Delete(folder, true);
        }
    });
}
