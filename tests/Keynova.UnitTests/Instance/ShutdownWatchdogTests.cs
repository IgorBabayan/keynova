using Keynova.Application.Instance;

namespace Keynova.UnitTests.Instance;

[TestClass]
public sealed class ShutdownWatchdogTests
{
    [TestMethod]
    public void Arming_EndsTheProcessOnceAfterTheLimit()
    {
        var ended = 0;
        using var fired = new ManualResetEventSlim();
        var watchdog = new ShutdownWatchdog(TimeSpan.FromMilliseconds(100), () =>
        {
            Interlocked.Increment(ref ended);
            fired.Set();
        });
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        watchdog.Arm();
        watchdog.Arm();

        Assert.IsTrue(fired.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsTrue(System.Diagnostics.Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(90));
        Thread.Sleep(200);
        Assert.AreEqual(1, Volatile.Read(ref ended));
    }

    [TestMethod]
    public void WithoutArming_NothingHappens()
    {
        var ended = false;
        _ = new ShutdownWatchdog(TimeSpan.Zero, () => ended = true);

        Thread.Sleep(50);

        Assert.IsFalse(ended);
    }
}
