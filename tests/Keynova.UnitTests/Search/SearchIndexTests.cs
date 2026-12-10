using Keynova.Application.Search;

namespace Keynova.UnitTests.Search;

[TestClass]
public sealed class SearchIndexTests
{
    private static SearchItem Item(string title, string? alias = null, string? executable = null, string? description = null, int boost = 0, params string[] keywords) => new()
    {
        Id = "item:" + title,
        Title = title,
        Kind = SearchItemKind.Application,
        Payload = title,
        Alias = alias,
        ExecutableName = executable,
        Description = description,
        Keywords = keywords,
        Boost = boost,
    };

    private static readonly SearchIndex Index = new(
    [
        Item("Visual Studio Code", executable: "Code"),
        Item("Visual Studio", executable: "devenv"),
        Item("Firefox", keywords: ["browser"]),
        Item("JetBrains Rider", executable: "rider64"),
        Item("Terminal", executable: "wt"),
        Item("Task Manager", executable: "Taskmgr", description: "Monitor running processes"),
        Item("Discord"),
    ]);

    private static string[] Titles(string query, int limit = 10) =>
        Index.Search(query, limit).Select(h => h.Item.Title).ToArray();

    [TestMethod]
    [DataRow("vs", "Visual Studio")]
    [DataRow("vsc", "Visual Studio Code")]
    [DataRow("ff", "Firefox")]
    [DataRow("rd", "JetBrains Rider")]
    [DataRow("term", "Terminal")]
    public void SpecExamples_RankExpectedResultFirst(string query, string expected)
    {
        Assert.AreEqual(expected, Titles(query)[0]);
    }

    [TestMethod]
    public void PrefixMatches_RankAboveFuzzyMatches()
    {
        var results = Titles("t");

        // Both are prefix matches; the shorter title is the closer match.
        CollectionAssert.AreEqual(new[] { "Terminal", "Task Manager" }, results[..2]);
    }

    [TestMethod]
    public void ExecutableName_IsSearchable()
    {
        Assert.AreEqual("Visual Studio", Titles("devenv")[0]);
        Assert.AreEqual("Terminal", Titles("wt")[0]);
    }

    [TestMethod]
    public void Keywords_AreSearchable()
    {
        Assert.AreEqual("Firefox", Titles("browser")[0]);
    }

    [TestMethod]
    public void Description_IsSearchedForLongerQueries()
    {
        Assert.AreEqual("Task Manager", Titles("processes")[0]);
        Assert.IsFalse(Titles("pr").Contains("Task Manager"));
    }

    [TestMethod]
    public void Alias_BeatsEveryOtherMatch()
    {
        var index = new SearchIndex([Item("Terminal"), Item("Windows Terminal Preview", alias: "term")]);

        Assert.AreEqual("Windows Terminal Preview", index.Search("term", 5)[0].Item.Title);
    }

    [TestMethod]
    public void Boost_RaisesFavorites()
    {
        var index = new SearchIndex([Item("Firefox"), Item("Firefox Developer Edition", boost: 200)]);

        Assert.AreEqual("Firefox Developer Edition", index.Search("fire", 5)[0].Item.Title);
    }

    [TestMethod]
    public void EqualScores_AreOrderedAlphabetically()
    {
        // Same length and the same prefix match, so the scores tie.
        var index = new SearchIndex([Item("Notes Zeta"), Item("Notes Beta"), Item("Notes Mono")]);

        CollectionAssert.AreEqual(
            new[] { "Notes Beta", "Notes Mono", "Notes Zeta" },
            index.Search("notes", 5).Select(h => h.Item.Title).ToArray());
    }

    [TestMethod]
    public void Results_AreLimited()
    {
        Assert.HasCount(2, Index.Search("e", 2));
    }

    [TestMethod]
    public void Highlights_ComeFromTheTitle()
    {
        var hit = Index.Search("vsc", 1)[0];

        CollectionAssert.AreEqual(new[] { 0, 7, 14 }, hit.Highlights);
    }

    [TestMethod]
    public void NonTitleMatches_HaveNoHighlights()
    {
        var hit = Index.Search("devenv", 1)[0];

        Assert.IsEmpty(hit.Highlights);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public void BlankQuery_ReturnsNothing(string? query)
    {
        Assert.IsEmpty(Index.Search(query, 10));
    }

    [TestMethod]
    public void Search_HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsExactly<OperationCanceledException>(() => Index.Search("v", 10, cts.Token));
    }

    [TestMethod]
    public void Search_IsRepeatable()
    {
        CollectionAssert.AreEqual(Titles("s"), Titles("s"));
    }

    [TestMethod]
    public void Versions_AreUniquePerIndex()
    {
        Assert.AreNotEqual(new SearchIndex([]).Version, new SearchIndex([]).Version);
    }

    [TestMethod]
    [DoNotParallelize]
    public void LargeIndex_SearchesWithinBudget()
    {
        var words = new[] { "Studio", "Code", "Office", "Manager", "Player", "Editor", "Viewer", "Tools", "Center", "Browser" };
        var items = Enumerable.Range(0, 5000)
            .Select(i => Item($"{words[i % 10]} {words[(i / 10) % 10]} {i}", executable: "app" + i))
            .ToList();
        var index = new SearchIndex(items);

        // Measure the optimized code, as shipped (ReadyToRun): the JIT first runs the search unoptimized and swaps in
        // the optimized version only after ~30 calls and a background delay. A single warm-up search measured that
        // first version instead, 5-20x slower, and failed on slow CI runners.
        var warmUp = System.Diagnostics.Stopwatch.StartNew();
        while (warmUp.ElapsedMilliseconds < 500)
        {
            index.Search("smv", 60);
            index.Search("studio", 60);
        }

        // Best of several batches, so a busy machine measures the code rather than the scheduler.
        var best = double.MaxValue;
        for (var batch = 0; batch < 5; batch++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 20; i++)
            {
                index.Search("smv", 60);
            }

            best = Math.Min(best, watch.Elapsed.TotalMilliseconds / 20);
        }

        // 5000 items is far above a typical install; the target is < 20 ms per search (about 1-2 ms on a CI runner).
        Assert.IsLessThan(20.0, best, $"Average search took {best:F2} ms");
    }
}
