using System.Globalization;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class CalculatorTests
{
    [TestMethod]
    [DataRow("2+2", 4)]
    [DataRow("2 + 3 * 4", 14)]
    [DataRow("(2 + 3) * 4", 20)]
    [DataRow("10 / 4", 2.5)]
    [DataRow("2^10", 1024)]
    [DataRow("2^3^2", 512)]
    [DataRow("-2^2", -4)]
    [DataRow("2^-1", 0.5)]
    [DataRow("-(3 - 5)", 2)]
    [DataRow("3x4", 12)]
    [DataRow("3 × 4 ÷ 2", 6)]
    [DataRow("2(3 + 4)", 14)]
    [DataRow("2pi", 6.283185307179586)]
    [DataRow("sqrt(16) + abs(-2)", 6)]
    [DataRow("round(2.6) + floor(2.6) + ceil(2.1)", 8)]
    [DataRow("log(1000)", 3)]
    [DataRow("ln(e)", 1)]
    [DataRow("log2(8)", 3)]
    [DataRow("sin(0) + cos(0)", 1)]
    [DataRow("pi", 3.141592653589793)]
    [DataRow("20% of 50", 10)]
    [DataRow("80 + 15%", 92)]
    [DataRow("80 - 25%", 60)]
    [DataRow("50%", 0.5)]
    [DataRow("2,5 * 2", 5)]
    [DataRow(".5 + .25", 0.75)]
    [DataRow("  1 + 1  ", 2)]
    [DataRow("1\u00A0000 + 1", 1001, DisplayName = "digit groups from the search box")]
    [DataRow("1\u202F000\u202F000,5 * 2", 2000001)]
    [DataRow("1\u2009234.5 - 0.5", 1234)]
    [DataRow("1'000 / 4", 250)]
    [DataRow("12\u2019345 + 5", 12350)]
    [DataRow("10\u00A0000%", 100)]
    public void Calculations_Evaluate(string expression, double expected)
    {
        Assert.IsTrue(ExpressionEvaluator.TryEvaluate(expression, out var value), expression);
        Assert.AreEqual(expected, value, 1e-9, expression);
    }

    [TestMethod]
    [DataRow("42", DisplayName = "a plain number is not a calculation")]
    [DataRow("-5")]
    [DataRow("7zip")]
    [DataRow("firefox")]
    [DataRow("x")]
    [DataRow("e3")]
    [DataRow("2 +")]
    [DataRow("(2 + 3")]
    [DataRow("1 / 0", DisplayName = "infinity is not an answer")]
    [DataRow("0 / 0")]
    [DataRow("sqrt 4")]
    [DataRow("1.2.3 + 1")]
    [DataRow("2 of 3")]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("1\u00A0000", DisplayName = "a grouped number alone is not a calculation")]
    [DataRow("1,5\u00A0000 + 1", DisplayName = "groups belong to the whole part")]
    [DataRow("1\u00A0\u00A0000 + 1")]
    [DataRow("1''000 + 1")]
    public void NonCalculations_AreIgnored(string text)
    {
        Assert.IsFalse(ExpressionEvaluator.TryEvaluate(text, out _), text);
    }

    [TestMethod]
    public void HugeOrDeeplyNestedInput_IsRejectedQuickly()
    {
        Assert.IsFalse(ExpressionEvaluator.TryEvaluate(new string('1', 300) + "+1", out _));
        Assert.IsFalse(ExpressionEvaluator.TryEvaluate(new string('(', 100) + "1" + new string(')', 100), out _));
    }

    [TestMethod]
    [DataRow(0.1 + 0.2, "0.3")]
    [DataRow(4.0, "4")]
    [DataRow(-2.5, "-2.5")]
    [DataRow(1.0 / 3, "0.3333333333")]
    [DataRow(123456789012.0, "123,456,789,012")]
    [DataRow(1e20, "1E+20")]
    [DataRow(0.0, "0")]
    public void Answers_AreFormattedPlainly(double value, string expected)
    {
        Assert.AreEqual(expected, ExpressionEvaluator.Format(value, English));
    }

    [TestMethod]
    [DataRow(1000.0, "1,000")]
    [DataRow(999.0, "999")]
    [DataRow(1000000.0, "1,000,000")]
    [DataRow(-1234567.5, "-1,234,567.5")]
    [DataRow(1234.0625, "1,234.0625")]
    [DataRow(999999999999999.0, "999,999,999,999,999")]
    public void Answers_AreGroupedByThousands(double value, string expected)
    {
        Assert.AreEqual(expected, ExpressionEvaluator.Format(value, English));
    }

    [TestMethod]
    [DataRow(1000000.0, "1.000.000")]
    [DataRow(1234.5, "1.234,5")]
    [DataRow(0.25, "0,25")]
    public void Answers_UseTheCulturesSeparators(double value, string expected)
    {
        Assert.AreEqual(expected, ExpressionEvaluator.Format(value, German));
    }

    [TestMethod]
    public void Answers_UseTheCurrentCultureByDefault()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("en-US") { NumberFormat = German };
            Assert.AreEqual("1.000.000,5", ExpressionEvaluator.Format(1000000.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    [DataRow(1000000.0, "1000000")]
    [DataRow(1234.5, "1234,5")]
    public void UngroupedAnswers_KeepOnlyTheDecimalSeparator(double value, string expected)
    {
        Assert.AreEqual(expected, ExpressionEvaluator.Format(value, German, grouped: false));
    }

    [TestMethod]
    public void IndianGrouping_IsRespected()
    {
        var indian = (NumberFormatInfo)English.Clone();
        indian.NumberGroupSizes = [3, 2];
        Assert.AreEqual("1,00,00,000", ExpressionEvaluator.Format(10000000, indian));
    }

    [TestMethod]
    public void CopiedAnswers_PasteBackIntoACalculation()
    {
        var copied = ExpressionEvaluator.Format(1234567.5, German, grouped: false);

        Assert.IsTrue(ExpressionEvaluator.TryEvaluate(copied + " * 2", out var value));
        Assert.AreEqual(2469135, value, 1e-9);
    }

    [TestMethod]
    public async Task Provider_ShowsTheAnswerFirstAndCopiesIt()
    {
        var clipboard = new FakeClipboard();
        var provider = new CalculatorProvider(clipboard, English);

        var result = provider.GetResults("12 * 4.5").Single();

        Assert.AreEqual(InlinePlacement.Top, result.Placement);
        Assert.AreEqual("54", result.Item.Title);
        Assert.AreEqual("= 12 * 4.5", result.Item.Subtitle);
        await result.Item.Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("54", clipboard.Text);
        await result.Item.Actions[1].Execute(CancellationToken.None);
        Assert.AreEqual("12 * 4.5 = 54", clipboard.Text);
        Assert.IsEmpty(provider.GetResults("chrome"));
    }

    [TestMethod]
    [DataRow("(10+2)-3*5^3*-1", "Equation", "387", "Three Hundred Eighty-Seven")]
    [DataRow("sqrt(69*420)", "Square Root", "170.2351315093", "One Hundred Seventy…Five Zero Nine Three")]
    [DataRow("20% of 80", "Percentage", "16", "Sixteen")]
    [DataRow("1000 * 1000", "Equation", "1,000,000", "One Million")]
    [DataRow("10^20", "Equation", "1E+20", "Scientific Notation")]
    public void Provider_ShowsACard(string query, string questionLabel, string answer, string answerLabel)
    {
        var item = new CalculatorProvider(new FakeClipboard(), English).GetResults(query).Single().Item;

        Assert.AreEqual(new AnswerCard(query, questionLabel, answer, answerLabel), item.Card);
    }

    [TestMethod]
    [DataRow("SQRT (16)", "Square Root")]
    [DataRow("log2(8)", "Binary Logarithm")]
    [DataRow("sin((1+2)*3)", "Sine")]
    [DataRow("sqrt(4) + sqrt(9)", "Equation")]
    [DataRow("2(3+4)", "Equation")]
    [DataRow("(1+2)", "Equation")]
    [DataRow("80 + 15%", "Percentage")]
    public void Expressions_AreDescribed(string expression, string expected)
    {
        Assert.IsTrue(ExpressionEvaluator.TryEvaluate(expression, out _), expression);
        Assert.AreEqual(expected, ExpressionEvaluator.Describe(expression));
    }

    [TestMethod]
    public async Task Provider_GroupsLargeAnswers_ButCopiesThemUngrouped()
    {
        var clipboard = new FakeClipboard();
        var provider = new CalculatorProvider(clipboard, German);

        var result = provider.GetResults("1000000 * 2,5").Single();

        Assert.AreEqual("2.500.000", result.Item.Title);
        Assert.AreEqual("= 1000000 * 2,5", result.Item.Subtitle);
        await result.Item.Actions[0].Execute(CancellationToken.None);
        Assert.AreEqual("2500000", clipboard.Text);
        await result.Item.Actions[1].Execute(CancellationToken.None);
        Assert.AreEqual("1000000 * 2,5 = 2500000", clipboard.Text);
    }

    [TestMethod]
    public void PlainNumbers_StillShowNoCalculatorResult()
    {
        var provider = new CalculatorProvider(new FakeClipboard(), English);

        Assert.IsEmpty(provider.GetResults("1000000"));
    }

    // Built by hand so the expectations don't depend on the ICU version of the machine running the tests.
    private static NumberFormatInfo English { get; } = NumberFormatInfo.ReadOnly(new NumberFormatInfo
    {
        NumberDecimalSeparator = ".",
        NumberGroupSeparator = ",",
        NumberGroupSizes = [3],
        NegativeSign = "-",
    });

    private static NumberFormatInfo German { get; } = NumberFormatInfo.ReadOnly(new NumberFormatInfo
    {
        NumberDecimalSeparator = ",",
        NumberGroupSeparator = ".",
        NumberGroupSizes = [3],
        NegativeSign = "-",
    });
}
