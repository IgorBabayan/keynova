using Keynova.Presentation.Services;

namespace Keynova.UnitTests.Presentation;

[TestClass]
public sealed class StartupLogTests
{
    [TestMethod]
    public void ReadyLine_IsFoundInALogLine()
    {
        // As the file log writes it: timestamp, level, source, rendered message.
        var line = "2026-12-11 17:43:42.589 +02:00 [INF] Keynova.Presentation.App: "
            + StartupLog.ReadyTemplate.Replace("{ElapsedMs}", "1514", StringComparison.Ordinal);

        Assert.IsTrue(StartupLog.TryParseReady(line, out var milliseconds));
        Assert.AreEqual(1514, milliseconds);
    }

    [TestMethod]
    [DataRow("2026-12-11 17:43:41.327 +02:00 [INF] : Host ready in 228 ms")]
    [DataRow("Ready in soon ms after process start")]
    [DataRow("Ready in -5 ms after process start")]
    [DataRow("Ready in 900")]
    [DataRow("")]
    public void OtherLines_AreNotReadyLines(string line) =>
        Assert.IsFalse(StartupLog.TryParseReady(line, out _));

    [TestMethod]
    public void SinceProcessStart_IsPositiveAndGrows()
    {
        var first = StartupLog.SinceProcessStart();
        Thread.Sleep(20);

        Assert.IsGreaterThan(TimeSpan.Zero, first);
        Assert.IsGreaterThan(first, StartupLog.SinceProcessStart());
    }
}
