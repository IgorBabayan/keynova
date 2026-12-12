using System.Diagnostics;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Linux;
using Keynova.Platform.Windows;

namespace Keynova.IntegrationTests;

/// <summary>Ends real processes, but only ones these tests start themselves.</summary>
[TestClass]
public sealed class ProcessControlTests
{
    /// <summary>A harmless process that waits about a minute: sleep on Unix, ping on Windows (no window of its own).</summary>
    private static Process StartIdle()
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true }
            : new ProcessStartInfo("sleep", "60") { UseShellExecute = false };
        var process = Process.Start(start)!;
        Thread.Sleep(150);
        return process;
    }

    private static IProcessService? Service() =>
        OperatingSystem.IsWindows() ? new WindowsProcessService() : OperatingSystem.IsLinux() ? new LinuxProcessService() : null;

    private static RunningProcess Listed(IProcessService service, Process process) =>
        service.GetProcesses().SingleOrDefault(p => p.Id == process.Id) ?? throw new AssertFailedException($"{process.ProcessName} ({process.Id}) isn't listed.");

    [TestMethod]
    public void ForceQuit_EndsTheProcess()
    {
        if (Service() is not { } service)
        {
            Assert.Inconclusive("Ending processes is implemented on Windows and Linux.");
            return;
        }

        using var idle = StartIdle();
        var listed = Listed(service, idle);
        Assert.IsGreaterThan(0, listed.MemoryBytes);

        var result = service.Quit([listed], "idle", force: true);

        Assert.AreEqual(LaunchStatus.Success, result.Status, result.Error);
        Assert.IsTrue(idle.WaitForExit(TimeSpan.FromSeconds(5)));
        // The test still holds a handle to the ended process; Windows may also hand its id to a new program.
        Assert.IsFalse(service.GetProcesses().Any(p => p.Id == idle.Id && p.Name == listed.Name), "gone from the list");
    }

    [TestMethod]
    public void Quit_AsksPolitely()
    {
        if (Service() is not { } service)
        {
            Assert.Inconclusive("Ending processes is implemented on Windows and Linux.");
            return;
        }

        using var idle = StartIdle();
        var listed = Listed(service, idle);

        var result = service.Quit([listed], "ping", force: false);

        if (OperatingSystem.IsWindows())
        {
            // A console program has no window of its own to close: Quit says so instead of ending it.
            Assert.AreEqual(LaunchStatus.Failed, result.Status);
            StringAssert.Contains(result.Error, "Force Quit");
            Assert.IsFalse(idle.HasExited);
            idle.Kill();
        }
        else
        {
            Assert.AreEqual(LaunchStatus.Success, result.Status, result.Error);
            Assert.IsTrue(idle.WaitForExit(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(128 + 15, idle.ExitCode, "SIGTERM");
        }
    }

    [TestMethod]
    public void AnIdNowUsedByAnotherProgram_IsLeftAlone()
    {
        if (Service() is not { } service)
        {
            Assert.Inconclusive("Ending processes is implemented on Windows and Linux.");
            return;
        }

        using var idle = StartIdle();
        var listed = Listed(service, idle);
        var other = listed with { Name = "something-else", ExecutablePath = listed.ExecutablePath is null ? null : listed.ExecutablePath + "-other" };

        var result = service.Quit([other], "something else", force: true);

        Assert.AreEqual(LaunchStatus.Success, result.Status, "nothing of that program is running any more");
        Assert.IsFalse(idle.WaitForExit(TimeSpan.FromMilliseconds(300)), "the process with that id now was not touched");
        idle.Kill();
        idle.WaitForExit();
    }

    [TestMethod]
    public void AProcessThatAlreadyEnded_CountsAsEnded()
    {
        using var idle = StartIdle();
        var target = new RunningProcess(idle.Id, idle.ProcessName, null, 0);
        idle.Kill();
        idle.WaitForExit();

        Assert.AreEqual(LaunchStatus.Success, ProcessControl.Kill([target], "idle").Status);
        if (Service() is { } service)
        {
            Assert.AreEqual(LaunchStatus.Success, service.Quit([target], "idle", force: true).Status);
        }
    }

    [TestMethod]
    public void ProcessControl_Kill_EndsAndChecksTheProgram()
    {
        using var idle = StartIdle();
        var wrong = new RunningProcess(idle.Id, "not-" + idle.ProcessName, null, 0);

        Assert.AreEqual(LaunchStatus.Success, ProcessControl.Kill([wrong], "x").Status);
        Assert.IsFalse(idle.HasExited, "a different program name is never killed");

        Assert.AreEqual(LaunchStatus.Success, ProcessControl.Kill([new RunningProcess(idle.Id, idle.ProcessName, null, 0)], "idle").Status);
        Assert.IsTrue(idle.WaitForExit(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public void Listing_IsQuick()
    {
        if (Service() is not { } service)
        {
            Assert.Inconclusive("Ending processes is implemented on Windows and Linux.");
            return;
        }

        service.GetProcesses();
        var watch = Stopwatch.StartNew();
        var listed = service.GetProcesses();

        Assert.IsGreaterThan(0, listed.Count);
        Assert.IsFalse(listed.Any(p => p.Id == Environment.ProcessId), "never Keynova itself");
        Assert.IsLessThan(TimeSpan.FromSeconds(2), watch.Elapsed, "it runs once per opening, off the UI thread, but should still be quick");
    }
}
