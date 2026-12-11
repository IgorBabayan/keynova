using System.Diagnostics;
using Keynova.Platform.Abstractions;

namespace Keynova.UnitTests.Platform;

[TestClass]
public sealed class ProcessRunnerTests
{
    [TestMethod]
    public void Run_ReturnsTheExitCodeAndBothOutputs()
    {
        var (program, arguments) = Shell("echo out; echo err 1>&2; exit 3", "echo out& echo err 1>&2& exit /b 3");

        var (exitCode, output) = new ProcessRunner().Run(program, arguments, TimeSpan.FromSeconds(10));

        Assert.AreEqual(3, exitCode);
        StringAssert.Contains(output, "out");
        StringAssert.Contains(output, "err");
    }

    [TestMethod]
    public void Run_DoesNotWait_ForABackgroundChildThatKeptTheOutputOpen()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Uses a POSIX shell.");
        }

        // gsettings can leave a D-Bus daemon behind like this. Waiting for the pipe to close took as long as the
        // child lived; the answer was written long before.
        var watch = Stopwatch.StartNew();
        var (exitCode, output) = new ProcessRunner().Run("/bin/sh", ["-c", "echo answer; sleep 20 &"], TimeSpan.FromSeconds(10));

        Assert.AreEqual(0, exitCode);
        Assert.AreEqual("answer", output);
        Assert.IsLessThan(TimeSpan.FromSeconds(5), watch.Elapsed);
    }

    [TestMethod]
    public void Run_StopsAProgramThatTakesTooLong()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Uses a POSIX shell.");
        }

        var watch = Stopwatch.StartNew();
        var (exitCode, output) = new ProcessRunner().Run("/bin/sh", ["-c", "sleep 20"], TimeSpan.FromMilliseconds(300));

        Assert.AreEqual(-1, exitCode);
        Assert.AreEqual("Timed out.", output);
        Assert.IsLessThan(TimeSpan.FromSeconds(10), watch.Elapsed);
    }

    [TestMethod]
    [DoNotParallelize]
    public void Run_QueuesNoWorkToTheThreadPool()
    {
        // At start-up on Linux the icon loads fill the pool, all waiting on one icon-theme lookup that runs gsettings.
        // When its output was read as pool work, that work waited behind them: gsettings exited in milliseconds and
        // the launcher still opened seconds late. Callers block here, so nothing may depend on the pool.
        var (program, arguments) = Shell("echo out; echo err 1>&2", "echo out& echo err 1>&2");
        var runner = new ProcessRunner();
        runner.Run(program, arguments, TimeSpan.FromSeconds(20));
        // The counts are process-wide, so a stray timer elsewhere can add one: any clean attempt proves it.
        var attempts = new List<long>();
        for (var attempt = 0; attempt < 5 && !attempts.Contains(0); attempt++)
        {
            (int ExitCode, string Output) result = default;
            long queued = -1;
            var thread = new Thread(() =>
            {
                var before = ThreadPool.CompletedWorkItemCount + ThreadPool.PendingWorkItemCount;
                result = runner.Run(program, arguments, TimeSpan.FromSeconds(20));
                queued = ThreadPool.CompletedWorkItemCount + ThreadPool.PendingWorkItemCount - before;
            });

            thread.Start();
            Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)));
            Assert.AreEqual(0, result.ExitCode);
            StringAssert.Contains(result.Output, "out");
            StringAssert.Contains(result.Output, "err");
            attempts.Add(queued);
        }

        CollectionAssert.Contains(attempts, 0L, "pool work items queued per attempt: " + string.Join(", ", attempts));
    }

    private static (string Program, string[] Arguments) Shell(string posix, string windows) =>
        OperatingSystem.IsWindows() ? ("cmd.exe", ["/c", windows]) : ("/bin/sh", ["-c", posix]);
}
