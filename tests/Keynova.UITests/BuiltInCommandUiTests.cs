using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Styling;
using Keynova.Platform.Abstractions;

namespace Keynova.UITests;

[TestClass]
public sealed class BuiltInCommandUiTests
{
    [TestMethod]
    public void Enter_CopiesACalculation() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Type("12*4");

        Assert.AreEqual("48", ui.ViewModel.SelectedRow!.Title);
        ui.Press(PhysicalKey.Enter);

        Assert.AreEqual("48", ui.Clipboard.Text);
    });

    [TestMethod]
    public void SearchShortcuts_AreTheFirstResult_AndEnterOpensTheSite() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Type("!");
        Assert.AreEqual("Search Google", ui.ViewModel.SelectedRow!.Title, "typing “!” lists the shortcuts");

        ui.Type("w:kyiv");
        Assert.AreEqual("Search Wikipedia for “kyiv”", ui.ViewModel.SelectedRow!.Title);
        ui.Press(PhysicalKey.Enter);

        SpinWait.SpinUntil(() => ui.Shell.OpenedUrls.Count > 0, TimeSpan.FromSeconds(2));
        Assert.AreEqual("https://en.wikipedia.org/wiki/Special:Search?search=kyiv", ui.Shell.OpenedUrls.Single().AbsoluteUri);
    });

    [TestMethod]
    public void ChoosingAListedShortcut_TypesIt() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Type("!b");
        ui.Press(PhysicalKey.Enter);

        Assert.AreEqual("!b:", ui.ViewModel.Query);
        Assert.AreEqual(0, ui.HideRequests);
    });

    [TestMethod]
    public void ListCommands_OpenAndCloseFromTheKeyboard() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Type("search files");
        ui.Press(PhysicalKey.Enter);

        Assert.IsTrue(ui.Window.ListChip.IsVisible);
        Assert.AreEqual("Search the test list…", ui.Window.SearchBox.PlaceholderText);
        Assert.AreEqual(string.Empty, ui.Window.SearchBox.Text);
        Assert.AreSame(ui.Window.SearchBox, ui.Focused);

        ui.Type("x");
        Assert.AreEqual("First x", ui.ViewModel.SelectedRow!.Title);
        ui.Press(PhysicalKey.Backspace);
        Assert.IsTrue(ui.ViewModel.IsInList, "Backspace deletes text first");

        ui.Press(PhysicalKey.Backspace);
        Assert.IsFalse(ui.ViewModel.IsInList, "Backspace on an empty search goes back");
        Assert.IsFalse(ui.Window.ListChip.IsVisible);
        Assert.AreEqual(0, ui.HideRequests);
    });

    [TestMethod]
    public void Restart_WaitsForEnterAndIgnoresTyping() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Type("restart");
        ui.Press(PhysicalKey.Enter);

        Assert.IsTrue(ui.Window.ConfirmPanel.IsVisible);
        Assert.AreSame(ui.Window.ConfirmPanel, ui.Focused);
        ui.Type("abc");
        ui.Press(PhysicalKey.Space);
        Assert.AreEqual("restart", ui.ViewModel.Query, "typing never reaches the search box");
        Assert.IsEmpty(ui.Power.Executed);

        ui.Press(PhysicalKey.Escape);
        Assert.IsFalse(ui.Window.ConfirmPanel.IsVisible);
        Assert.AreSame(ui.Window.SearchBox, ui.Focused);
        Assert.IsEmpty(ui.Power.Executed);

        ui.Press(PhysicalKey.Enter);
        ui.Press(PhysicalKey.Enter);
        SpinWait.SpinUntil(() => ui.Power.Executed.Count > 0, TimeSpan.FromSeconds(2));
        CollectionAssert.AreEqual(new[] { PowerAction.Restart }, ui.Power.Executed);
    });
}

[TestClass]
public sealed class BuiltInCommandVisualTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    [TestMethod]
    public void Launcher_Dark_Calculator() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Type("(1200 + 345) * 15%");
        VisualRegression.Verify(TestContext, ui, "launcher-dark-calculator");
    });

    [TestMethod]
    public void Launcher_Light_Conversion() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        LauncherUi.UseTheme(ThemeVariant.Light);
        ui.Type("100 km to mi");
        VisualRegression.Verify(TestContext, ui, "launcher-light-conversion");
    });

    [TestMethod]
    public void Launcher_Dark_Translation() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Translations.Answer = (_, _) => Task.FromResult(new Keynova.Application.Translation.Translation("Зустріч переноситься на понеділок о десятій ранку", "en"));
        AnswerCardUiTests.Translate(ui, "!gt: \"The meeting is moved to Monday at ten in the morning\" in Ukrainian");
        VisualRegression.Verify(TestContext, ui, "launcher-dark-translation");
    });

    [TestMethod]
    public void Launcher_Dark_List() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.List.Results = q =>
        [
            new("Files",
            [
                new() { Id = "a", Title = "report-final.pdf", Subtitle = "~/Documents", IconKey = "file", Actions = [] },
                new() { Id = "b", Title = "Report 2026.docx", Subtitle = "~/Documents/Work", IconKey = "file", Actions = [] },
            ]),
            new("Folders", [new() { Id = "c", Title = "reports", Subtitle = "~/Projects", IconKey = "folder", Accessory = "Folder", Actions = [] }]),
        ];
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.ViewModel.EnterList(ui.List);
        ui.Type("report");
        Assert.AreEqual("Open", ui.ViewModel.PrimaryActionTitle);
        VisualRegression.Verify(TestContext, ui, "launcher-dark-list");
    });

    [TestMethod]
    public void Launcher_Dark_Confirmation() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        LauncherUi.UseTheme(ThemeVariant.Dark);
        ui.Type("restart");
        ui.Press(PhysicalKey.Enter);
        VisualRegression.Verify(TestContext, ui, "launcher-dark-confirm");
    });
}

[TestClass]
public sealed class AnswerCardUiTests
{
    [TestMethod]
    public void ACalculation_IsDrawnAsACard_WithTheQuestionAndTheAnswer() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Type("sqrt(69*420)");

        CollectionAssert.AreEqual(new[] { "sqrt(69*420)", "Square Root", "170.2351315093", "One Hundred Seventy…Five Zero Nine Three" }, Texts(Card(ui)));
        Assert.AreEqual(Card(ui).Bounds.Height, ui.Window.ResultsSelection!.Target.Height, "the selection covers the whole card");

        ui.Press(PhysicalKey.ArrowDown);
        Assert.IsFalse(Card(ui).Classes.Contains("selected"));
    });

    [TestMethod]
    public void TypingOn_UpdatesTheCard_AndOrdinaryRowsReturn() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Type("10 km to m");
        Assert.AreEqual("10,000 m", Texts(Card(ui))[2]);
        ui.Type("i");
        Assert.AreEqual("Miles", Texts(Card(ui))[3]);

        ui.ViewModel.Query = "firefox";
        LauncherUi.Pump();
        Assert.IsFalse(Cards(ui).Any());
    });

    [TestMethod]
    public void AVeryLongCalculation_StaysInsideTheCard() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.ViewModel.Query = string.Join(" + ", Enumerable.Repeat("123456789.123", 15));
        LauncherUi.Pump();

        var card = Card(ui);
        foreach (var text in card.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>())
        {
            var left = text.TranslatePoint(default, card)!.Value.X;
            var right = text.TranslatePoint(new Avalonia.Point(text.Bounds.Width, 0), card)!.Value.X;
            Assert.IsTrue(left >= 0 && right <= card.Bounds.Width, $"{text.Text}: {left}–{right}");
        }
    });

    [TestMethod]
    public void ATranslation_IsDrawnLikeACalculation() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Type("12*4");
        var size = Card(ui).Bounds.Size;

        ui.ViewModel.Query = string.Empty;
        Translate(ui, "!gt: \"hello\" in Ukrainian");

        CollectionAssert.AreEqual(new[] { "hello", "English (detected)", "hello (uk)", "Ukrainian" }, Texts(Card(ui)));
        Assert.AreEqual(size, Card(ui).Bounds.Size);
        Assert.AreEqual("Translate · TestTranslate", ui.ViewModel.Rows.OfType<Keynova.Presentation.ViewModels.GroupHeaderRow>().First().Title);

        ui.Press(PhysicalKey.Enter);
        Assert.AreEqual("hello (uk)", ui.Clipboard.Text);
    });

    [TestMethod]
    [DataRow(Keynova.Application.Settings.ResultDensity.Comfortable)]
    [DataRow(Keynova.Application.Settings.ResultDensity.Compact)]
    public void ALongTranslation_WrapsInsideTheCard_AtAReadableSize(Keynova.Application.Settings.ResultDensity density) => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);
        ui.Window.ApplyLayout(1, density == Keynova.Application.Settings.ResultDensity.Compact);
        Translate(ui, $"!gt: \"{string.Join(' ', Enumerable.Repeat("words", 60))}\" in uk");

        var card = Card(ui);
        foreach (var text in card.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>())
        {
            var start = text.TranslatePoint(default, card)!.Value;
            var end = text.TranslatePoint(new Avalonia.Point(text.Bounds.Width, text.Bounds.Height), card)!.Value;
            Assert.IsTrue(start.X >= 0 && start.Y >= 0 && end.X <= card.Bounds.Width && end.Y <= card.Bounds.Height, $"{text.Text![..5]}: {start}–{end}");
            Assert.IsGreaterThan(0.8, (end.X - start.X) / text.Bounds.Width, "hardly shrunk");
        }
    });

    /// <summary>Types a translation and waits until it is shown.</summary>
    internal static void Translate(LauncherUi ui, string query)
    {
        ui.ViewModel.Query = query;
        var shown = SpinWait.SpinUntil(() =>
        {
            LauncherUi.Pump();
            return ui.ViewModel.SelectedRow is Keynova.Presentation.ViewModels.AnswerRow { Title: not "Translating…" };
        }, TimeSpan.FromSeconds(10));
        Assert.IsTrue(shown);
        LauncherUi.Pump();
    }

    private static IEnumerable<Avalonia.Controls.Border> Cards(LauncherUi ui) => ui.Window.GetVisualDescendants().OfType<Avalonia.Controls.Border>()
        .Where(b => b.Classes.Contains("answer-card") && b.IsEffectivelyVisible);

    private static Avalonia.Controls.Border Card(LauncherUi ui) => Cards(ui).Single();

    private static string?[] Texts(Avalonia.Controls.Border card) =>
        card.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text).ToArray();
}

[TestClass]
public sealed class ColorUiTests
{
    [TestMethod]
    public void AColor_ShowsItsSwatchInTheRow() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(builtIns: true);

        ui.ViewModel.Query = "#ff8800";
        LauncherUi.Pump();

        var row = ui.ViewModel.SelectedRow!;
        Assert.AreEqual("#FF8800", row.Title);
        var swatch = ui.Window.GetVisualDescendants().OfType<Avalonia.Controls.Border>()
            .Single(b => b.Classes.Contains("swatch") && b.IsEffectivelyVisible);
        Assert.AreEqual(Avalonia.Media.Color.Parse("#FF8800"), ((Avalonia.Media.ISolidColorBrush)swatch.Background!).Color);
    });
}
