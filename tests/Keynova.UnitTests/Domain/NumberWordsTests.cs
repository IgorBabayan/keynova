using Keynova.Domain.Text;

namespace Keynova.UnitTests.Domain;

[TestClass]
public sealed class NumberWordsTests
{
    [TestMethod]
    [DataRow("0", "Zero")]
    [DataRow("13", "Thirteen")]
    [DataRow("20", "Twenty")]
    [DataRow("387", "Three Hundred Eighty-Seven")]
    [DataRow("1000", "One Thousand")]
    [DataRow("1000001", "One Million One")]
    [DataRow("12345", "Twelve Thousand Three Hundred Forty-Five")]
    [DataRow("999999999999999", "Nine Hundred Ninety-Nine Trillion Nine Hundred Ninety-Nine Billion Nine Hundred Ninety-Nine Million Nine Hundred Ninety-Nine Thousand Nine Hundred Ninety-Nine")]
    [DataRow("-1.05", "Minus One Point Zero Five")]
    [DataRow("0.5", "Zero Point Five")]
    public void Numbers_AreSpelled(string number, string expected) => Assert.AreEqual(expected, NumberWords.Spell(number));

    [TestMethod]
    [DataRow("")]
    [DataRow("-")]
    [DataRow("1.")]
    [DataRow("1E+20")]
    [DataRow("1,000")]
    public void AnythingElse_IsNot(string text) => Assert.IsNull(NumberWords.Spell(text));

    [TestMethod]
    public void LongText_IsCutInTheMiddle()
    {
        Assert.AreEqual("Sixteen", NumberWords.Shorten("Sixteen"));

        var shortened = NumberWords.Shorten(NumberWords.Spell("170.2351315093")!);
        Assert.AreEqual("One Hundred Seventy…Five Zero Nine Three", shortened);
        Assert.IsLessThanOrEqualTo(NumberWords.MaxShownLength, shortened.Length);
    }
}
