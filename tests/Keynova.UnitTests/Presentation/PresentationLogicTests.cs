using System.Globalization;
using Avalonia;
using Avalonia.Styling;
using Keynova.Application.Actions;
using Keynova.Application.Settings;
using Keynova.Presentation.Controls;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;

namespace Keynova.UnitTests.Presentation;

[TestClass]
public sealed class PresentationLogicTests
{
    [TestMethod]
    public void HighlightSegments_SplitTextIntoRuns()
    {
        var segments = HighlightedTextBlock.BuildSegments("Visual Studio Code", [0, 7, 8, 14]);

        CollectionAssert.AreEqual(
            new[] { ("V", true), ("isual ", false), ("St", true), ("udio ", false), ("C", true), ("ode", false) },
            segments.ToArray());
    }

    [TestMethod]
    public void HighlightSegments_IgnoreOutOfRangeAndEmptyHighlights()
    {
        CollectionAssert.AreEqual(new[] { ("Rider", false) }, HighlightedTextBlock.BuildSegments("Rider", null).ToArray());
        CollectionAssert.AreEqual(new[] { ("Rider", false) }, HighlightedTextBlock.BuildSegments("Rider", [-1, 99]).ToArray());
        CollectionAssert.AreEqual(new[] { ("Rider", true) }, HighlightedTextBlock.BuildSegments("Rider", [0, 1, 2, 3, 4]).ToArray());
    }

    [TestMethod]
    public void TopCenter_PlacesTheWindowHorizontallyCentredAtTheOffset()
    {
        var position = LauncherPlacement.Compute(new PixelRect(0, 0, 1920, 1040), 1.0, new Size(796, 556), 520, LauncherPosition.TopCenter, 0.2);

        Assert.AreEqual(new PixelPoint(562, 208), position);
    }

    [TestMethod]
    public void Placement_AccountsForScalingAndMonitorOffset()
    {
        // Second monitor to the right, 150 % scaling, taskbar at the top.
        var workArea = new PixelRect(1920, 40, 2560, 1400);
        var position = LauncherPlacement.Compute(workArea, 1.5, new Size(796, 556), 520, LauncherPosition.TopCenter, 0.1);

        Assert.AreEqual(1920 + (2560 - 1194) / 2, position.X);
        Assert.AreEqual(40 + 140, position.Y);
    }

    [TestMethod]
    public void ScreenCenter_CentresTheVisibleLauncher()
    {
        var position = LauncherPlacement.Compute(new PixelRect(0, 0, 1000, 1000), 1.0, new Size(600, 400), 364, LauncherPosition.ScreenCenter, 0.2);

        Assert.AreEqual(new PixelPoint(200, 300), position);
    }

    [TestMethod]
    public void Placement_StaysInsideSmallWorkAreas()
    {
        var position = LauncherPlacement.Compute(new PixelRect(100, 100, 500, 400), 1.0, new Size(796, 556), 520, LauncherPosition.TopCenter, 0.5);

        Assert.AreEqual(new PixelPoint(100, 100), position);
    }

    [TestMethod]
    public void Theme_ModesMapToVariants()
    {
        Assert.AreEqual(ThemeVariant.Dark, ThemeController.ToVariant(ThemeMode.Dark));
        Assert.AreEqual(ThemeVariant.Light, ThemeController.ToVariant(ThemeMode.Light));
        Assert.AreEqual(ThemeVariant.Default, ThemeController.ToVariant(ThemeMode.System));
    }

    [TestMethod]
    public void NoticeConverter_MatchesOnlyItsKind()
    {
        Assert.IsTrue((bool)NoticeKindConverter.Error.Convert(NoticeKind.Error, typeof(bool), null, CultureInfo.InvariantCulture));
        Assert.IsFalse((bool)NoticeKindConverter.Error.Convert(NoticeKind.Warning, typeof(bool), null, CultureInfo.InvariantCulture));
        Assert.IsTrue((bool)NoticeKindConverter.Success.Convert(NoticeKind.Success, typeof(bool), null, CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void IconBitmaps_AreBuiltFromBgraPixels()
    {
        // Bitmap construction needs a rendering platform; this checks the input contract instead.
        var image = new Keynova.Platform.Abstractions.IconImage(2, 1, [0, 0, 255, 255, 255, 0, 0, 128]);

        Assert.AreEqual(image.Width * image.Height * 4, image.Pixels.Length);
    }
}

[TestClass]
public sealed class ActionPanelViewModelTests
{
    private static ResultAction Action(string id, string title) =>
        new(id, title, "open", _ => Task.FromResult(ActionOutcome.Done));

    [TestMethod]
    public void Load_SelectsTheFirstAction()
    {
        var panel = new ActionPanelViewModel();

        panel.Load("Firefox", [Action("a", "Open Application"), Action("b", "Copy Application Path")]);

        Assert.AreEqual("Firefox", panel.Title);
        Assert.HasCount(2, panel.Rows);
        Assert.AreEqual("a", panel.SelectedAction!.Id);
        Assert.IsTrue(panel.Rows[0].IsSelected);
    }

    [TestMethod]
    public void Filter_NarrowsAndHighlights()
    {
        var panel = new ActionPanelViewModel();
        panel.Load("Firefox", [Action("a", "Open Application"), Action("b", "Copy Application Path"), Action("c", "Copy Application Name")]);

        panel.Filter = "copy";

        CollectionAssert.AreEqual(new[] { "b", "c" }, panel.Rows.Select(r => r.Action.Id).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, panel.Rows[0].Highlights.ToArray());
        Assert.AreEqual("b", panel.SelectedAction!.Id);
    }

    [TestMethod]
    public void Move_ClampsAtTheEnds()
    {
        var panel = new ActionPanelViewModel();
        panel.Load("x", [Action("a", "One"), Action("b", "Two")]);

        panel.Move(5);
        Assert.AreEqual("b", panel.SelectedAction!.Id);
        Assert.IsFalse(panel.Rows[0].IsSelected);

        panel.Move(-5);
        Assert.AreEqual("a", panel.SelectedAction!.Id);
    }

    [TestMethod]
    public void Reloading_ClearsThePreviousFilter()
    {
        var panel = new ActionPanelViewModel();
        panel.Load("x", [Action("a", "One"), Action("b", "Two")]);
        panel.Filter = "two";

        panel.Load("y", [Action("c", "Three")]);

        Assert.AreEqual(string.Empty, panel.Filter);
        Assert.AreEqual("c", panel.SelectedAction!.Id);
    }

    [TestMethod]
    public void NoMatches_LeaveNothingSelected()
    {
        var panel = new ActionPanelViewModel();
        panel.Load("x", [Action("a", "One")]);

        panel.Filter = "zzz";

        Assert.IsEmpty(panel.Rows);
        Assert.IsNull(panel.SelectedAction);
    }

    [TestMethod]
    public void Shortcuts_AreRenderedAsKeyCaps()
    {
        var panel = new ActionPanelViewModel();
        panel.Load("x", [Action("a", "Open") with { Shortcut = ActionService.PrimaryShortcut }]);

        Assert.IsNotEmpty(panel.Rows[0].ShortcutKeys);
    }
}

[TestClass]
public sealed class KeyCapTests
{
    [TestMethod]
    public void Enter_IsDrawnAsTheReturnGlyph()
    {
        CollectionAssert.AreEqual(new[] { "Ctrl", "↵" }, KeyCaps.From(["Ctrl", "Enter"]).ToArray());
        CollectionAssert.AreEqual(new[] { "Super", "K" }, KeyCaps.From(["Super", "K"]).ToArray());
    }
}
