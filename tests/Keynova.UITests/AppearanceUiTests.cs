using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keynova.Application.Settings;
using Keynova.Application.Updates;
using Keynova.Presentation.Services;

namespace Keynova.UITests;

[TestClass]
public sealed class AppearanceUiTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Reset() => HeadlessSetup.Run(() =>
    {
        ThemeController.ApplyAccent(Avalonia.Application.Current!, AccentColor.Indigo);
        LauncherUi.UseTheme(ThemeVariant.Dark);
    });

    [TestMethod]
    public void SizeDensityAndTaskbar_AreApplied() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var appearance = new AppearanceSettings { Size = InterfaceSize.Large, Density = ResultDensity.Compact, ShowInTaskbar = true };

        LauncherController.ApplyAppearance(ui.Window, appearance);
        LauncherUi.Pump();

        Assert.AreEqual(1.1, ui.Window.LayoutScale, 1e-9);
        Assert.IsTrue(ui.Window.ShowInTaskbar);
        var margin = ui.Window.TryFindResource("LauncherShadowMargin", out var value) && value is Avalonia.Thickness t ? t.Left : 18;
        Assert.AreEqual((760 + (margin * 2)) * 1.1, ui.Window.Width, 1.0, "windows are sized in whole pixels");
        var row = ui.Window.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("result-row"));
        Assert.AreEqual(36, row.Bounds.Height, 0.5, "compact rows");

        LauncherController.ApplyAppearance(ui.Window, new AppearanceSettings());
        LauncherUi.Pump();
        Assert.AreEqual(1.0, ui.Window.LayoutScale);
        Assert.IsFalse(ui.Window.ShowInTaskbar);
        Assert.AreEqual(44, ui.Window.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("result-row")).Bounds.Height, 0.5);
    });

    [TestMethod]
    public void TheAccent_ChangesLive() => HeadlessSetup.Run(() =>
    {
        var app = Avalonia.Application.Current!;

        ThemeController.ApplyAccent(app, AccentColor.Teal);

        Assert.IsTrue(app.TryGetResource("AccentBrush", ThemeVariant.Dark, out var dark) && dark is ISolidColorBrush darkBrush);
        Assert.AreEqual(AccentPalette.For(AccentColor.Teal, dark: true), ((ISolidColorBrush)dark!).Color);
        Assert.IsTrue(app.TryGetResource("AccentColor", ThemeVariant.Light, out var light));
        Assert.AreEqual(AccentPalette.For(AccentColor.Teal, dark: false), (Color)light!);
    });

    [TestMethod]
    public void AvailableUpdates_AreMentionedOnce() => HeadlessSetup.Run(async () =>
    {
        var updates = new UpdateService(new Checker());
        using var ui = new LauncherUi(updates: updates);

        await updates.CheckNowAsync();
        LauncherUi.Pump();
        StringAssert.Contains(ui.ViewModel.Notice, "0.9.0 is available");

        ui.ViewModel.Query = "x";
        await updates.CheckNowAsync();
        LauncherUi.Pump();
        Assert.IsNull(ui.ViewModel.Notice, "the same version is not announced again");
    });

    [TestMethod]
    public void Launcher_Dark_CompactTeal() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ThemeController.ApplyAccent(Avalonia.Application.Current!, AccentColor.Teal);
        LauncherController.ApplyAppearance(ui.Window, new AppearanceSettings { Density = ResultDensity.Compact });
        ui.Window.Width = 796;
        ui.Window.Height = 556;
        ui.Type("o");
        VisualRegression.Verify(TestContext, ui, "launcher-dark-compact-teal");
    });

    private sealed class Checker : IUpdateChecker
    {
        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new UpdateCheckResult(UpdateStatus.Available, "Keynova 0.9.0 is available (you have 0.1.0).", "0.9.0"));
    }
}
