using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Keynova.UITests;

/// <summary>
/// Compares rendered launcher frames with reviewed baselines. The bundled Inter font keeps rendering
/// consistent across machines; a small per-pixel tolerance absorbs anti-aliasing differences.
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

        var different = 0;
        for (var i = 0; i < a.Length; i += 4)
        {
            if (Math.Abs(a[i] - b[i]) > ChannelTolerance
                || Math.Abs(a[i + 1] - b[i + 1]) > ChannelTolerance
                || Math.Abs(a[i + 2] - b[i + 2]) > ChannelTolerance
                || Math.Abs(a[i + 3] - b[i + 3]) > ChannelTolerance)
            {
                different++;
            }
        }

        return different / (double)(size.Width * size.Height);
    }
}
