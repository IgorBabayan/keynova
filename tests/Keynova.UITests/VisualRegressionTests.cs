using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Keynova.UITests;

/// <summary>
/// Compares rendered launcher frames with reviewed baselines. The bundled Inter font keeps rendering
/// consistent across machines; a small per-pixel tolerance and a one-pixel neighbourhood absorb anti-aliasing differences.
/// Regenerate with KEYNOVA_UPDATE_BASELINES=1 after an intentional visual change, then review the images.
/// </summary>
[TestClass]
public sealed class VisualRegressionTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    [TestMethod]
    public void Launcher_Dark_Favorites() => HeadlessSetup.Run(async () =>
    {
        using var ui = await CreateWithFavoritesAsync();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        Verify(ui, "launcher-dark-favorites");
    });

    [TestMethod]
    public void Launcher_Light_Favorites() => HeadlessSetup.Run(async () =>
    {
        using var ui = await CreateWithFavoritesAsync();
        LauncherUi.UseTheme(ThemeVariant.Light);
        Verify(ui, "launcher-light-favorites");
    });

    [TestMethod]
    public void Launcher_Dark_SearchWithHighlights() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Type("vs");
        Verify(ui, "launcher-dark-search");
    });

    [TestMethod]
    public void Launcher_Dark_ActionPanel() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Type("rider");
        ui.ViewModel.OpenActionPanel();
        LauncherUi.Pump();
        Verify(ui, "launcher-dark-actions");
    });

    [TestMethod]
    public void Launcher_Dark_EmptyState() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Type("zzqq");
        Verify(ui, "launcher-dark-empty");
    });

    [TestMethod]
    public void Comparison_IgnoresEdgesMovedByAPixel_ButNotRealChanges()
    {
        const int Width = 40, Height = 20;
        var baseline = Frame(Width, Height, (x, y) => x is >= 10 and < 20 && y is >= 5 and < 15);

        Assert.AreEqual(0, VisualRegression.DifferentPixelRatio(baseline, baseline, Width, Height));
        Assert.AreEqual(0, VisualRegression.DifferentPixelRatio(baseline, Frame(Width, Height, (x, y) => x is >= 11 and < 21 && y is >= 5 and < 15), Width, Height),
            "a glyph edge a sub-pixel apart lands one pixel over");
        Assert.AreEqual(0, VisualRegression.DifferentPixelRatio(baseline, Frame(Width, Height, (x, y) => x is >= 10 and < 20 && y is >= 4 and < 14), Width, Height));

        Assert.AreEqual(100 / 800.0, VisualRegression.DifferentPixelRatio(baseline, Frame(Width, Height, (_, _) => false), Width, Height), "a control that is gone");
        Assert.IsGreaterThan(0.1, VisualRegression.DifferentPixelRatio(baseline, Frame(Width, Height, (x, y) => x is >= 25 and < 35 && y is >= 5 and < 15), Width, Height),
            "a control that moved");
        Assert.AreEqual(1 / 800.0, VisualRegression.DifferentPixelRatio(baseline, Frame(Width, Height, (x, y) => (x is >= 10 and < 20 && y is >= 5 and < 15) || (x == 30 && y == 10)), Width, Height),
            "a new dot");
        Assert.AreEqual(700 / 800.0, VisualRegression.DifferentPixelRatio(baseline, Frame(Width, Height, (x, y) => x is >= 10 and < 20 && y is >= 5 and < 15, background: 0x40), Width, Height),
            "a changed colour");
    }

    /// <summary>BGRA pixels: white where <paramref name="ink"/>, otherwise a grey background.</summary>
    private static byte[] Frame(int width, int height, Func<int, int, bool> ink, byte background = 0x20)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var value = ink(x, y) ? (byte)0xFF : background;
                var i = (y * width + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
                pixels[i + 3] = 0xFF;
            }
        }

        return pixels;
    }

    private static async Task<LauncherUi> CreateWithFavoritesAsync()
    {
        var ui = new LauncherUi();
        await ui.Settings.UpdateAsync(s => s with { Favorites = ["app:test:jetbrains-rider", "app:test:firefox", "app:test:terminal"] });
        LauncherUi.Pump();
        return ui;
    }

    private void Verify(LauncherUi ui, string name) => VisualRegression.Verify(TestContext, ui, name);
}

internal static class VisualRegression
{
    private const double MaxDifferentPixelRatio = 0.01;
    private const int ChannelTolerance = 24;

    public static void Verify(TestContext testContext, LauncherUi ui, string name, [CallerFilePath] string sourceFile = "") =>
        Verify(testContext, ui.Window, name, sourceFile);

    public static void Verify(TestContext testContext, Avalonia.Controls.TopLevel window, string name, [CallerFilePath] string sourceFile = "")
    {
        LauncherUi.Pump();
        using var frame = window.CaptureRenderedFrame() ?? throw new AssertFailedException("No frame was rendered.");
        var outputDirectory = Path.Combine(testContext.TestRunResultsDirectory ?? Path.GetTempPath(), "visual");
        Directory.CreateDirectory(outputDirectory);
        var actualPath = Path.Combine(outputDirectory, name + ".png");
        frame.Save(actualPath, PngBitmapEncoderOptions.Default);
        testContext.AddResultFile(actualPath);

        // Linux and Windows render the bundled Inter font identically within tolerance, so they share one
        // baseline. macOS rasterises text differently and needs its own "<name>.macos.png" baseline.
        var fileName = name + (OperatingSystem.IsMacOS() ? ".macos" : string.Empty) + ".png";
        var baselineDirectory = Path.Combine(Path.GetDirectoryName(sourceFile)!, "Baselines");
        var baselinePath = Path.Combine(baselineDirectory, fileName);
        if (Environment.GetEnvironmentVariable("KEYNOVA_UPDATE_BASELINES") == "1")
        {
            Directory.CreateDirectory(baselineDirectory);
            File.Copy(actualPath, baselinePath, overwrite: true);
            return;
        }

        var shipped = Path.Combine(AppContext.BaseDirectory, "Baselines", fileName);
        if (!File.Exists(shipped))
        {
            if (OperatingSystem.IsMacOS())
            {
                Assert.Inconclusive($"No macOS baseline for {name}. Run the UI tests on a Mac with KEYNOVA_UPDATE_BASELINES=1, review {baselinePath} and commit it. Rendered frame: {actualPath}");
            }

            Assert.Fail($"No baseline for {name}. Run with KEYNOVA_UPDATE_BASELINES=1 and review {baselinePath}.");
        }

        using var expected = new Bitmap(shipped);
        using var actual = new Bitmap(actualPath);
        var ratio = DifferentPixelRatio(expected, actual);
        Assert.IsLessThanOrEqualTo(MaxDifferentPixelRatio, ratio, $"{name}: {ratio:P2} of pixels differ from the baseline. Actual frame: {actualPath}");
    }

    private static unsafe double DifferentPixelRatio(Bitmap expected, Bitmap actual)
    {
        if (expected.PixelSize != actual.PixelSize)
        {
            return 1;
        }

        var size = expected.PixelSize;
        var stride = size.Width * 4;
        var a = new byte[stride * size.Height];
        var b = new byte[stride * size.Height];
        fixed (byte* pa = a, pb = b)
        {
            expected.CopyPixels(new PixelRect(size), (nint)pa, a.Length, stride);
            actual.CopyPixels(new PixelRect(size), (nint)pb, b.Length, stride);
        }

        return DifferentPixelRatio(a, b, size.Width, size.Height);
    }

    /// <summary>
    /// The share of pixels that differ, for two BGRA frames of the same size. A pixel differs only when neither frame has a
    /// matching colour within one pixel of it in the other: Windows and Linux rasterise glyph edges a sub-pixel apart,
    /// which moves anti-aliased edges by a pixel without changing anything a person would see. A missing or moved
    /// control, a changed colour or different text still differ.
    /// </summary>
    internal static double DifferentPixelRatio(byte[] expected, byte[] actual, int width, int height)
    {
        var different = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                if (Matches(expected, i, actual, i))
                {
                    continue;
                }

                if (!MatchesNearby(expected, i, actual, x, y, width, height) || !MatchesNearby(actual, i, expected, x, y, width, height))
                {
                    different++;
                }
            }
        }

        return different / (double)(width * height);
    }

    private static bool MatchesNearby(byte[] source, int index, byte[] other, int x, int y, int width, int height)
    {
        for (var ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
        {
            for (var nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
            {
                if (Matches(source, index, other, (ny * width + nx) * 4))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool Matches(byte[] a, int i, byte[] b, int j) =>
        Math.Abs(a[i] - b[j]) <= ChannelTolerance
        && Math.Abs(a[i + 1] - b[j + 1]) <= ChannelTolerance
        && Math.Abs(a[i + 2] - b[j + 2]) <= ChannelTolerance
        && Math.Abs(a[i + 3] - b[j + 3]) <= ChannelTolerance;
}
