using System.Globalization;
using Keynova.Domain.Text;

namespace Keynova.UnitTests.Domain;

[TestClass]
public sealed class NumberGroupingTests
{
    private const char Nbsp = '\u00A0';
    private const char Thin = NumberGrouping.ThinSpace;

    /// <summary>Ukrainian-style: no-break space between groups, comma for decimals.</summary>
    private static readonly NumberFormatInfo Spaced = new() { NumberGroupSeparator = "\u00A0", NumberDecimalSeparator = "," };

    private static readonly NumberFormatInfo English = new() { NumberGroupSeparator = ",", NumberDecimalSeparator = "." };

    private static string Group(string text, NumberFormatInfo format) =>
        NumberGrouping.TryGroup(text, text.Length, format, out var result, out _) ? result : text;

    [TestMethod]
    [DataRow("1234", "1\u00A0234")]
    [DataRow("1234567", "1\u00A0234\u00A0567")]
    [DataRow("1234567,891", "1\u00A0234\u00A0567,891", DisplayName = "fractions are not grouped")]
    [DataRow("1234567.891", "1\u00A0234\u00A0567.891")]
    [DataRow("12345 + 678 * 90000", "12\u00A0345 + 678 * 90\u00A0000")]
    [DataRow("(1000000)/4", "(1\u00A0000\u00A0000)/4")]
    [DataRow("-25000", "-25\u00A0000")]
    [DataRow("2^1024", "2^1\u00A0024")]
    [DataRow("15% x 20000", "15% x 20\u00A0000")]
    [DataRow("1\u00A023456", "123\u00A0456", DisplayName = "stale groups are regrouped")]
    [DataRow("12\u00A0345\u00A0", "12\u00A0345", DisplayName = "a separator left without digits is dropped")]
    public void Numbers_AreGrouped(string text, string expected)
    {
        Assert.AreEqual(expected, Group(text, Spaced));
    }

    [TestMethod]
    [DataRow("123")]
    [DataRow("1\u00A0234")]
    [DataRow("7zip 12345")]
    [DataRow("Windows 10000")]
    [DataRow("sqrt(10000)", DisplayName = "letters make it a search, not a number")]
    [DataRow("0,12345")]
    [DataRow(".12345")]
    [DataRow("")]
    public void Unchanged_ReturnsFalse(string text)
    {
        Assert.IsFalse(NumberGrouping.TryGroup(text, text.Length, Spaced, out var result, out var caret));
        Assert.AreEqual(text, result);
        Assert.AreEqual(text.Length, caret);
    }

    [TestMethod]
    public void LongText_IsLeftAlone()
    {
        var text = new string('1', NumberGrouping.MaxLength + 1);

        Assert.IsFalse(NumberGrouping.TryGroup(text, text.Length, Spaced, out _, out _));
    }

    [TestMethod]
    public void CommaOrDotCultures_GroupWithAThinSpace()
    {
        Assert.AreEqual(Thin, NumberGrouping.SeparatorFor(English));
        Assert.AreEqual($"1{Thin}234{Thin}567.5", Group("1234567.5", English));
        Assert.AreEqual($"1{Thin}234,5", Group("1234,5", new NumberFormatInfo { NumberGroupSeparator = ".", NumberDecimalSeparator = "," }));
    }

    [TestMethod]
    public void SeparatorFor_KeepsSpacesAndApostrophes()
    {
        Assert.AreEqual(Nbsp, NumberGrouping.SeparatorFor(Spaced));
        Assert.AreEqual('\u202F', NumberGrouping.SeparatorFor(new NumberFormatInfo { NumberGroupSeparator = "\u202F" }));
        Assert.AreEqual('\u2019', NumberGrouping.SeparatorFor(new NumberFormatInfo { NumberGroupSeparator = "\u2019" }));
        Assert.AreEqual(Nbsp, NumberGrouping.SeparatorFor(new NumberFormatInfo { NumberGroupSeparator = " " }), "a plain space would split the number");
    }

    [TestMethod]
    public void CulturesWithoutGrouping_AreLeftAlone()
    {
        var none = new NumberFormatInfo { NumberGroupSeparator = string.Empty };

        Assert.AreEqual('\0', NumberGrouping.SeparatorFor(none));
        Assert.IsFalse(NumberGrouping.TryGroup("1234567", 7, none, out _, out _));
    }

    [TestMethod]
    public void GroupSizes_FollowTheCulture()
    {
        var indian = new NumberFormatInfo { NumberGroupSeparator = "\u00A0", NumberGroupSizes = [3, 2] };
        var firstOnly = new NumberFormatInfo { NumberGroupSeparator = "\u00A0", NumberGroupSizes = [3, 0] };

        Assert.AreEqual("1\u00A000\u00A000\u00A0000", Group("10000000", indian));
        Assert.AreEqual("10000\u00A0000", Group("10000000", firstOnly));
    }

    [TestMethod]
    [DataRow("1234|", "1\u00A0234|", DisplayName = "typing at the end")]
    [DataRow("12|34", "1\u00A02|34", DisplayName = "the caret stays after the same digit")]
    [DataRow("1|234", "1|\u00A0234")]
    [DataRow("|1234", "|1\u00A0234")]
    [DataRow("1\u00A0234\u00A0567|0", "12\u00A0345\u00A067|0")]
    [DataRow("1000 +| 2", "1\u00A0000 +| 2")]
    public void Caret_KeepsItsPlaceAmongTheDigits(string before, string after)
    {
        var caret = before.IndexOf('|');
        var text = before.Remove(caret, 1);

        Assert.IsTrue(NumberGrouping.TryGroup(text, caret, Spaced, out var result, out var resultCaret));
        Assert.AreEqual(after, result.Insert(resultCaret, "|"));
    }

    [TestMethod]
    [DataRow("1\u00A0234\u00A0567,5 + 0")]
    [DataRow("1\u2009234.5 * 2")]
    public void GroupedText_IsRecognizedAsSeparators(string text)
    {
        foreach (var c in text.Where(c => !char.IsAsciiDigit(c) && c is not (',' or '.' or ' ' or '+' or '*')))
        {
            Assert.IsTrue(NumberGrouping.IsGroupSeparator(c), $"U+{(int)c:X4}");
        }
    }
}
