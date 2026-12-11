using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace Keynova.UITests;

[TestClass]
public sealed class NumberGroupingUiTests
{
    /// <summary>No-break space between groups, comma for decimals (as in Ukrainian).</summary>
    private static readonly NumberFormatInfo Spaced = new() { NumberGroupSeparator = " ", NumberDecimalSeparator = "," };

    [TestMethod]
    public void TypingANumber_GroupsItsDigits() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Window.GroupingFormat = Spaced;

        foreach (var digit in "1234567")
        {
            ui.Type(digit.ToString());
        }

        Assert.AreEqual("1 234 567", ui.Window.SearchBox.Text);
        Assert.AreEqual(ui.Window.SearchBox.Text, ui.ViewModel.Query);
        Assert.AreEqual(ui.Window.SearchBox.Text!.Length, ui.Window.SearchBox.CaretIndex);

        ui.Type("*2");

        Assert.AreEqual("1 234 567*2", ui.ViewModel.Query);
        Assert.AreEqual("2,469,134", ui.ViewModel.SelectedRow!.Title, "the calculator reads grouped numbers");
    });

    [TestMethod]
    public void TypingInsideANumber_RegroupsItAndKeepsTheCaret() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Window.GroupingFormat = Spaced;
        ui.Type("1000");
        ui.Window.SearchBox.CaretIndex = 1;

        ui.Type("5");

        Assert.AreEqual("15 000", ui.Window.SearchBox.Text);
        Assert.AreEqual(2, ui.Window.SearchBox.CaretIndex);
    });

    [TestMethod]
    public void TypingAName_IsLeftAlone() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Window.GroupingFormat = Spaced;

        ui.Type("vsc 2026");

        Assert.AreEqual("vsc 2026", ui.ViewModel.Query);
    });

    [TestMethod]
    public void PastingANumber_GroupsItsDigits() => HeadlessSetup.Run(async () =>
    {
        using var ui = new LauncherUi();
        ui.Window.GroupingFormat = Spaced;
        var clipboard = TopLevel.GetTopLevel(ui.Window)!.Clipboard!;
        await clipboard.SetTextAsync("9876543,21\n");

        ui.Window.SearchBox.Paste();
        await Task.Delay(50);
        LauncherUi.Pump();

        Assert.AreEqual("9 876 543,21", ui.ViewModel.Query);
    });

    [TestMethod]
    public void PastingText_InsertsItAsUsual() => HeadlessSetup.Run(async () =>
    {
        using var ui = new LauncherUi();
        ui.Window.GroupingFormat = Spaced;
        var clipboard = TopLevel.GetTopLevel(ui.Window)!.Clipboard!;
        await clipboard.SetTextAsync("Visual 12345");

        ui.Window.SearchBox.Paste();
        await Task.Delay(50);
        LauncherUi.Pump();

        Assert.AreEqual("Visual 12345", ui.ViewModel.Query);
    });
}
