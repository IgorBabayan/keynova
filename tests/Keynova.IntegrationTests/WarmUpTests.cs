using System.Collections.Concurrent;
using Keynova.Desktop;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class WarmUpTests
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);

    [TestMethod]
    public void OnlyTheExactOption_IsAWarmUp()
    {
        Assert.IsTrue(WarmUp.IsRequested(["--warm-up"]));
        Assert.IsFalse(WarmUp.IsRequested([]));
        Assert.IsFalse(WarmUp.IsRequested(["--warm-up", "x"]));
        Assert.IsFalse(WarmUp.IsRequested(["--quit"]));
    }

    [TestMethod]
    public void KeynovasOwnFiles_ComeFirstAndTheFrameworkLast()
    {
        using var temp = new TempDirectory();
        foreach (var name in new[] { "System.Text.Json.dll", "Avalonia.Base.dll", "Keynova.Domain.dll", "keynova.dll", "Microsoft.Data.Sqlite.dll", "settings.json" })
        {
            File.WriteAllText(temp.Combine(name), "");
        }

        CollectionAssert.AreEqual(
            new[] { "keynova.dll", "Keynova.Domain.dll", "Avalonia.Base.dll", "Microsoft.Data.Sqlite.dll", "System.Text.Json.dll" },
            WarmUp.FindFiles(temp.Path).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public void Files_AreLoadedOnceAndSeveralAtATime()
    {
        var files = Enumerable.Range(0, 40).Select(i => $"f{i}.dll").ToArray();
        var loaded = new ConcurrentBag<string>();
        using var together = new Barrier(2);

        var result = WarmUp.Run(files, file =>
        {
            loaded.Add(file);
            if (file is "f0.dll" or "f1.dll")
            {
                // Passes only when both are being loaded at the same time.
                Assert.IsTrue(together.SignalAndWait(Generous));
            }
        }, Generous);

        Assert.IsTrue(result.Completed);
        Assert.AreEqual(0, result.Failed);
        CollectionAssert.AreEquivalent(files, loaded.ToArray());
    }

    [TestMethod]
    public void AFileThatFails_DoesNotStopTheOthers()
    {
        var result = WarmUp.Run(["a.dll", "b.dll", "c.dll"], file =>
        {
            if (file == "b.dll")
            {
                throw new IOException("in use");
            }
        }, Generous);

        Assert.IsTrue(result.Completed);
        Assert.AreEqual(3, result.Files);
        Assert.AreEqual(1, result.Failed);
    }

    [TestMethod]
    public void AFileThatNeverLoads_OnlyCostsTheLimit()
    {
        using var release = new ManualResetEventSlim();

        var result = WarmUp.Run(["stuck.dll"], _ => release.Wait(Generous), TimeSpan.FromMilliseconds(100));
        release.Set();

        Assert.IsFalse(result.Completed);
        Assert.IsTrue(result.Elapsed < Generous);
    }

    [TestMethod]
    public void NoFiles_FinishesAtOnce() => Assert.IsTrue(WarmUp.Run([], _ => { }, Generous).Completed);
}
