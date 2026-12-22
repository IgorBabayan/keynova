using Avalonia;
using Avalonia.Controls;
using Keynova.Presentation.Services;

namespace Keynova.UITests;

[TestClass]
public sealed class TrayMenuPlacementTests
{
    private static readonly PixelRect WorkArea = new(0, 0, 1920, 1032);
    private static readonly Size MenuSize = new(220, 150);

    [TestMethod]
    public void Compute_IconInTheTaskbar_EndsWhereTheTaskbarStarts()
    {
        var position = TrayMenuPlacement.Compute(WorkArea, 1, MenuSize, new PixelPoint(1500, 1056));

        Assert.AreEqual(new PixelPoint(1500, 1032 - 150), position);
    }

    [TestMethod]
    public void Compute_IconInTheOverflowFlyout_ClearsTheIcon()
    {
        var position = TrayMenuPlacement.Compute(WorkArea, 1, MenuSize, new PixelPoint(1500, 960));

        Assert.AreEqual(new PixelPoint(1500, 960 - 16 - 150), position);
    }

    [TestMethod]
    public void Compute_ScalesTheMenuAndTheGap()
    {
        var position = TrayMenuPlacement.Compute(new PixelRect(0, 0, 2880, 1548), 1.5, MenuSize, new PixelPoint(2000, 1440));

        Assert.AreEqual(new PixelPoint(2000, 1440 - 24 - 225), position);
    }

    [TestMethod]
    public void Compute_NearTheRightEdge_StaysOnScreen()
    {
        var position = TrayMenuPlacement.Compute(WorkArea, 1, MenuSize, new PixelPoint(1900, 1056));

        Assert.AreEqual(1920 - 220, position.X);
    }

    [TestMethod]
    public void Compute_ScreenLeftOfThePrimaryOne_StaysOnThatScreen()
    {
        var position = TrayMenuPlacement.Compute(new PixelRect(-1920, 0, 1920, 1032), 1, MenuSize, new PixelPoint(-10, 1056));

        Assert.AreEqual(new PixelPoint(-220, 882), position);
    }

    [TestMethod]
    public void Compute_TaskbarAtTheTop_OpensBelowTheIcon()
    {
        var position = TrayMenuPlacement.Compute(new PixelRect(0, 48, 1920, 1032), 1, MenuSize, new PixelPoint(1500, 40));

        Assert.AreEqual(new PixelPoint(1500, 56), position);
    }

    [TestMethod]
    public void Watch_MovesATrayMenuBeforeItIsShown() => HeadlessSetup.Run(() =>
    {
        using var watch = TrayMenuPlacement.Watch();
        var menu = CreateWindow(TrayMenuPlacement.MenuWindowNamePrefix + "Keynova", out var cursor, out var workArea);
        PixelPoint? whenShown = null;
        menu.Opened += (_, _) => whenShown = menu.Position;

        menu.Show();

        Assert.AreEqual(new PixelPoint(cursor.X, workArea.Bottom - 5 - 16 - 150), whenShown);
        menu.Close();
    });

    [TestMethod]
    public void Watch_LeavesOtherWindowsAlone() => HeadlessSetup.Run(() =>
    {
        using var watch = TrayMenuPlacement.Watch();
        var window = CreateWindow("Other", out var cursor, out _);

        window.Show();

        Assert.AreEqual(cursor, window.Position);
        window.Close();
    });

    [TestMethod]
    public void Watch_StopsWhenDisposed() => HeadlessSetup.Run(() =>
    {
        TrayMenuPlacement.Watch().Dispose();
        var menu = CreateWindow(TrayMenuPlacement.MenuWindowNamePrefix + "Keynova", out var cursor, out _);

        menu.Show();

        Assert.AreEqual(cursor, menu.Position);
        menu.Close();
    });

    /// <summary>A window set up like Avalonia's tray menu, clicked open just above the bottom of the screen.</summary>
    private static Window CreateWindow(string name, out PixelPoint cursor, out PixelRect workArea)
    {
        var window = new Window
        {
            Name = name,
            WindowDecorations = WindowDecorations.None,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = new Border { Width = MenuSize.Width, Height = MenuSize.Height },
        };
        workArea = window.Screens.Primary!.WorkingArea;
        cursor = new PixelPoint(workArea.X + 100, workArea.Bottom - 5);
        window.Position = cursor;
        return window;
    }
}
