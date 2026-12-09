using Keynova.Application.Search;

namespace Keynova.UnitTests.Search;

[TestClass]
public sealed class FuzzyMatcherTests
{
    [TestMethod]
    [DataRow("vs", "Visual Studio")]
    [DataRow("vsc", "Visual Studio Code")]
    [DataRow("ff", "Firefox")]
    [DataRow("rd", "Rider")]
    [DataRow("term", "Terminal")]
    [DataRow("RIDER", "JetBrains Rider")]
    public void SpecExamples_Match(string query, string text)
    {
        Assert.IsTrue(FuzzyMatcher.Match(query, text).Result.IsMatch);
    }

    [TestMethod]
    [DataRow("xyz", "Firefox")]
    [DataRow("fox fire", "Firefox")]
    [DataRow("terminals", "Terminal")]
    public void NonMatches_ReturnNone(string query, string text)
    {
        var (result, positions) = FuzzyMatcher.Match(query, text);

        Assert.IsFalse(result.IsMatch);
        Assert.IsEmpty(positions);
    }

    [TestMethod]
    public void MatchKinds_AreClassified()
    {
        Assert.AreEqual(MatchKind.Exact, FuzzyMatcher.Match("terminal", "Terminal").Result.Kind);
        Assert.AreEqual(MatchKind.Prefix, FuzzyMatcher.Match("term", "Terminal").Result.Kind);
        Assert.AreEqual(MatchKind.WordPrefix, FuzzyMatcher.Match("stu", "Visual Studio").Result.Kind);
        Assert.AreEqual(MatchKind.Acronym, FuzzyMatcher.Match("vsc", "Visual Studio Code").Result.Kind);
        Assert.AreEqual(MatchKind.WordFuzzy, FuzzyMatcher.Match("ff", "Firefox").Result.Kind);
        Assert.AreEqual(MatchKind.Contains, FuzzyMatcher.Match("efo", "Firefox").Result.Kind);
        Assert.AreEqual(MatchKind.Fuzzy, FuzzyMatcher.Match("ix", "Firefox").Result.Kind);
    }

    [TestMethod]
    public void StrongMatches_OutrankWeakOnes()
    {
        int Score(string q, string t) => FuzzyMatcher.Match(q, t).Result.Score;

        Assert.IsGreaterThan(Score("term", "Terminal"), Score("terminal", "Terminal"));
        Assert.IsGreaterThan(Score("stu", "Visual Studio"), Score("term", "Terminal"));
        Assert.IsGreaterThan(Score("vsc", "Visual Studio Code"), Score("stu", "Visual Studio"));
        Assert.IsGreaterThan(Score("ff", "Firefox"), Score("vsc", "Visual Studio Code"));
        Assert.IsGreaterThan(Score("efo", "Firefox"), Score("ff", "Firefox"));
        Assert.IsGreaterThan(Score("ix", "Firefox"), Score("efo", "Firefox"));
    }

    [TestMethod]
    public void CamelCaseAndDigits_AreWordBoundaries()
    {
        Assert.AreEqual(MatchKind.WordPrefix, FuzzyMatcher.Match("storm", "PhpStorm").Result.Kind);
        Assert.AreEqual(MatchKind.Acronym, FuzzyMatcher.Match("ps", "PhpStorm").Result.Kind);
        Assert.AreEqual(MatchKind.WordPrefix, FuzzyMatcher.Match("2022", "Studio2022").Result.Kind);
    }

    [TestMethod]
    public void Acronym_PrefersFewerUnmatchedWords()
    {
        var shorter = FuzzyMatcher.Match("vs", "Visual Studio").Result.Score;
        var longer = FuzzyMatcher.Match("vs", "Visual Studio Code").Result.Score;

        Assert.IsGreaterThan(longer, shorter);
    }

    [TestMethod]
    public void WordAnchoredSubsequences_BeatMidWordSubstrings()
    {
        var rider = FuzzyMatcher.Match("rd", "JetBrains Rider").Result;
        var discord = FuzzyMatcher.Match("rd", "Discord").Result;

        Assert.AreEqual(MatchKind.WordFuzzy, rider.Kind);
        Assert.AreEqual(MatchKind.Contains, discord.Kind);
        Assert.IsGreaterThan(discord.Score, rider.Score);
    }

    [TestMethod]
    public void Positions_PointAtMatchedCharacters()
    {
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, FuzzyMatcher.Match("term", "Terminal").Positions);
        CollectionAssert.AreEqual(new[] { 7, 8, 9 }, FuzzyMatcher.Match("stu", "Visual Studio").Positions);
        CollectionAssert.AreEqual(new[] { 0, 7, 14 }, FuzzyMatcher.Match("vsc", "Visual Studio Code").Positions);
        CollectionAssert.AreEqual(new[] { 0, 4 }, FuzzyMatcher.Match("ff", "Firefox").Positions);
    }

    [TestMethod]
    public void Fuzzy_PrefersWordStarts()
    {
        // "r" should land on "Rider", not on the "r" inside "JetBrains".
        var positions = FuzzyMatcher.Match("rd", "JetBrains Rider").Positions;

        Assert.AreEqual(10, positions[0]);
    }

    [TestMethod]
    public void Matching_IsCaseInsensitive()
    {
        var lower = FuzzyMatcher.Match("visual", "VISUAL STUDIO").Result;
        var upper = FuzzyMatcher.Match("VISUAL", "visual studio").Result;

        Assert.AreEqual(lower, upper);
        Assert.AreEqual(MatchKind.Prefix, lower.Kind);
    }

    [TestMethod]
    public void Scores_AreDeterministic()
    {
        var first = FuzzyMatcher.Match("vsc", "Visual Studio Code");
        var second = FuzzyMatcher.Match("vsc", "Visual Studio Code");

        Assert.AreEqual(first.Result, second.Result);
        CollectionAssert.AreEqual(first.Positions, second.Positions);
    }

    [TestMethod]
    public void EmptyOrOverlongQueries_DoNotMatch()
    {
        Assert.IsFalse(FuzzyMatcher.Match(string.Empty, "Firefox").Result.IsMatch);
        Assert.IsFalse(FuzzyMatcher.Match("Firefox Developer Edition", "Firefox").Result.IsMatch);
    }

    [TestMethod]
    public void SpanOverload_RejectsTooSmallBuffer()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
        {
            Span<int> buffer = stackalloc int[1];
            FuzzyMatcher.Match("abc", "abcdef", buffer);
        });
    }
}
