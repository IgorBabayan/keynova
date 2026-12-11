using Avalonia.Media;
using Keynova.Application.Search;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Presentation.ViewModels;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class ColorParserTests
{
    [TestMethod]
    [DataRow("#ff8800", "#FF8800")]
    [DataRow("#F80", "#FF8800")]
    [DataRow("#ff880080", "#FF880080")]
    [DataRow("#f808", "#FF880088")]
    [DataRow("rgb(255, 136, 0)", "#FF8800")]
    [DataRow("rgb(255 136 0)", "#FF8800")]
    [DataRow("RGB(100%, 0%, 0%)", "#FF0000")]
    [DataRow("rgba(255, 136, 0, 0.5)", "#FF880080")]
    [DataRow("rgb(255 136 0 / 50%)", "#FF880080")]
    [DataRow("hsl(32, 100%, 50%)", "#FF8800")]
    [DataRow("hsl(32deg 100% 50%)", "#FF8800")]
    [DataRow("hsl(0.5turn 100% 50%)", "#00FFFF")]
    [DataRow("hsla(0, 0%, 100%, 0.25)", "#FFFFFF40")]
    [DataRow("hsl(-120 100% 50%)", "#0000FF")]
    [DataRow("tomato", "#FF6347")]
    [DataRow("RebeccaPurple", "#663399")]
    public void Notations_AreRead(string text, string hex)
    {
        Assert.IsTrue(ColorParser.TryParse(text, out var color), text);
        Assert.AreEqual(hex, color.Hex);
    }

    [TestMethod]
    [DataRow("#ff88")]
    [DataRow("#12345")]
    [DataRow("#gg0000")]
    [DataRow("rgb(256, 0, 0)")]
    [DataRow("rgb(1, 2)")]
    [DataRow("rgb(1, 2, 3")]
    [DataRow("rgba(1, 2, 3, 2)")]
    [DataRow("hsl(0, 120%, 50%)")]
    [DataRow("rgbx(1, 2, 3)")]
    [DataRow("notacolor")]
    [DataRow("")]
    public void OtherText_IsNotAColor(string text)
    {
        // "#ff88" is #RGBA and valid; the rest are not.
        if (text == "#ff88")
        {
            Assert.IsTrue(ColorParser.TryParse(text, out var rgba));
            Assert.AreEqual("#FFFF8888", rgba.Hex8);
            return;
        }

        Assert.IsFalse(ColorParser.TryParse(text, out _), text);
    }

    [TestMethod]
    public void Notations_AreWrittenAsCssReadsThem()
    {
        Assert.AreEqual("rgb(255, 136, 0)", new RgbaColor(255, 136, 0).Rgb);
        Assert.AreEqual("hsl(32, 100%, 50%)", new RgbaColor(255, 136, 0).Hsl);
        Assert.AreEqual("rgba(255, 136, 0, 0.5)", new RgbaColor(255, 136, 0, 0.5).Rgb);
        Assert.AreEqual("hsla(32, 100%, 50%, 0.5)", new RgbaColor(255, 136, 0, 0.5).Hsl);
        Assert.AreEqual("hsl(0, 0%, 50%)", new RgbaColor(128, 128, 128).Hsl, "greys have no hue");
        Assert.AreEqual("#FF8800FF", new RgbaColor(255, 136, 0).Hex8);
    }

    [TestMethod]
    public void HslRoundTrips()
    {
        foreach (var color in new[] { new RgbaColor(255, 136, 0), new RgbaColor(18, 52, 86), new RgbaColor(200, 10, 150), new RgbaColor(0, 0, 0) })
        {
            var (h, s, l) = color.ToHsl();
            Assert.AreEqual(color, RgbaColor.FromHsl(h, s, l), color.Hex);
        }
    }

    [TestMethod]
    public void Contrast_FollowsWcag()
    {
        Assert.AreEqual(21, RgbaColor.Contrast(new RgbaColor(0, 0, 0), new RgbaColor(255, 255, 255)), 1e-9);
        Assert.AreEqual(1, RgbaColor.Contrast(new RgbaColor(9, 9, 9), new RgbaColor(9, 9, 9)), 1e-9);
        Assert.AreEqual(4.54, RgbaColor.Contrast(new RgbaColor(118, 118, 118), new RgbaColor(255, 255, 255)), 0.01, "#767676 is the classic AA grey");

        Assert.AreEqual("21:1 · passes AAA", ColorProvider.ContrastText(21));
        Assert.AreEqual("4.54:1 · passes AA", ColorProvider.ContrastText(4.5442));
        Assert.AreEqual("3.2:1 · AA for large text only", ColorProvider.ContrastText(3.2));
        Assert.AreEqual("1.5:1 · fails", ColorProvider.ContrastText(1.5));
        Assert.AreEqual("4.49:1 · AA for large text only", ColorProvider.ContrastText(4.499), "never rounded up into a pass");
    }

    [TestMethod]
    public void SeeThroughColors_AreRatedOnWhatShowsThrough()
    {
        var halfBlack = new RgbaColor(0, 0, 0, 0.5);

        Assert.AreEqual(new RgbaColor(128, 128, 128), ColorProvider.Over(halfBlack, new RgbaColor(255, 255, 255)));
        Assert.AreEqual(new RgbaColor(0, 0, 0), ColorProvider.Over(halfBlack, new RgbaColor(0, 0, 0)));
    }

    [TestMethod]
    public void AllCssNames_AreThere()
    {
        Assert.AreEqual(148, CssColors.Count);
        Assert.IsTrue(CssColors.TryFind("grey", out var grey) && CssColors.TryFind("gray", out var gray) && grey == gray);
    }
}

[TestClass]
public sealed class ColorProviderTests
{
    private readonly FakeClipboard _clipboard = new();

    private ListItem? Row(string query) => new ColorProvider(_clipboard).GetResults(query).SingleOrDefault()?.Item;

    [TestMethod]
    public async Task AColor_ShowsWithASwatch_AndEveryNotationCopies()
    {
        var row = Row("#ff8800")!;

        Assert.AreEqual("#FF8800", row.Title);
        Assert.AreEqual("rgb(255, 136, 0) · hsl(32, 100%, 50%)", row.Subtitle);
        Assert.AreEqual("#FF8800FF", row.Swatch);
        Assert.AreEqual("Color", row.Accessory);
        CollectionAssert.AreEqual(new[] { "copy-hex", "copy-rgb", "copy-hsl" }, row.Actions.Select(a => a.Id).ToArray());

        await row.Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("#FF8800", _clipboard.Text);
        await row.Actions[1].Execute(CancellationToken.None);
        Assert.AreEqual("rgb(255, 136, 0)", _clipboard.Text);
        await row.Actions[2].Execute(CancellationToken.None);
        Assert.AreEqual("hsl(32, 100%, 50%)", _clipboard.Text);
    }

    [TestMethod]
    public void TheDetails_ShowContrast()
    {
        var detail = Row("rgb(118 118 118)")!.Detail!;

        Assert.AreEqual("#767676", detail.Title);
        Assert.IsTrue(detail.Monospace);
        Assert.AreEqual("4.54:1 · passes AA", detail.Metadata.Single(m => m.Label == "Contrast on white").Value);
        Assert.AreEqual("4.62:1 · passes AA", detail.Metadata.Single(m => m.Label == "Contrast on black").Value);
        Assert.AreEqual("100%", detail.Metadata.Single(m => m.Label == "Opacity").Value);
        Assert.AreEqual("50%", Row("#00000080")!.Detail!.Metadata.Single(m => m.Label == "Opacity").Value);
    }

    [TestMethod]
    public void Names_OnlyAfterTheWordColor()
    {
        Assert.IsNull(Row("tomato"), "searching for a word isn't taken over");
        Assert.IsNull(Row("tan"));
        Assert.AreEqual("#FF6347", Row("color tomato")!.Title);
        Assert.AreEqual("#FF6347", Row("Color Tomato")!.Title);
        Assert.IsNull(Row("color nothing"));
    }

    [TestMethod]
    [DataRow("firefox")]
    [DataRow("#")]
    [DataRow("#hashtag")]
    [DataRow("rgb")]
    [DataRow("hslu")]
    [DataRow("")]
    public void OtherText_GetsNothing(string query)
    {
        Assert.IsNull(Row(query), query);
    }

    [TestMethod]
    public void OrdinaryTyping_CostsNothing()
    {
        var provider = new ColorProvider(_clipboard);
        string[] queries = ["firefox", "visual studio code", "tomato", "12 * 4", "red"];
        foreach (var query in queries)
        {
            provider.GetResults(query);
        }

        var best = long.MaxValue;
        for (var round = 0; round < 5 && best > 0; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                foreach (var query in queries)
                {
                    provider.GetResults(query);
                }
            }

            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.AreEqual(0, best);
    }

    [TestMethod]
    public void TheRow_DrawsTheSwatch_InsteadOfTheGlyph()
    {
        var swatched = new ResultRow(SearchItems.FromListItem(Row("#ff880080")!), [], "Color", false);
        var plain = new ResultRow(SearchItems.FromListItem(new ListItem { Id = "x", Title = "x", Actions = [] }), [], string.Empty, false);

        Assert.IsTrue(swatched.HasSwatch);
        Assert.IsFalse(swatched.ShowsGlyph);
        Assert.AreEqual(Color.FromArgb(0x80, 0xFF, 0x88, 0x00), ((ISolidColorBrush)swatched.SwatchBrush!).Color);
        var first = swatched.SwatchBrush;
        var again = swatched.SwatchBrush;
        Assert.AreSame(first, again, "made once");
        Assert.IsFalse(plain.HasSwatch);
        Assert.IsTrue(plain.ShowsGlyph);
        Assert.IsFalse(new ResultRow(SearchItems.FromListItem(new ListItem { Id = "y", Title = "y", Swatch = "not a color", Actions = [] }), [], string.Empty, false).HasSwatch);

        Assert.IsTrue(ResultRow.TryParseSwatch("#FF8800", out var opaque));
        Assert.AreEqual(Color.FromArgb(0xFF, 0xFF, 0x88, 0x00), opaque, "six digits are opaque");
        Assert.IsFalse(ResultRow.TryParseSwatch("#FF88", out _));
        Assert.IsFalse(ResultRow.TryParseSwatch("FF8800", out _));
    }
}
