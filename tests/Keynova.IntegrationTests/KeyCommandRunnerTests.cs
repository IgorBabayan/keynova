using System.Diagnostics;
using Keynova.Application.Ai;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class KeyCommandRunnerTests
{
    private static CommandLine Script(string unix, string windows) => OperatingSystem.IsWindows()
        ? new CommandLine("cmd.exe", ["/d", "/c", windows])
        : new CommandLine("/bin/sh", ["-c", unix]);

    [TestMethod]
    public async Task Output_AndErrors_AreKeptApart()
    {
        var output = await new KeyCommandRunner().RunAsync(
            Script("echo sk-test-key; echo noise 1>&2", "echo sk-test-key& echo noise 1>&2"),
            TimeSpan.FromSeconds(20),
            CancellationToken.None);

        Assert.AreEqual(0, output.ExitCode);
        Assert.AreEqual("sk-test-key", output.Output.Trim());
        Assert.AreEqual("noise", output.Error.Trim());
    }

    [TestMethod]
    public async Task TheExitCode_IsReported()
    {
        var output = await new KeyCommandRunner().RunAsync(Script("exit 3", "exit /b 3"), TimeSpan.FromSeconds(20), CancellationToken.None);

        Assert.AreEqual(3, output.ExitCode);
    }

    [TestMethod]
    public async Task ACommandThatWaitsForInput_GetsNone()
    {
        // stdin is closed at once: a prompt for a password reads end-of-file instead of hanging until the timeout.
        var watch = Stopwatch.StartNew();
        var output = await new KeyCommandRunner().RunAsync(
            Script("read line; echo \"got:$line\"", "set /p line= & echo got:%line%"),
            TimeSpan.FromSeconds(20),
            CancellationToken.None);

        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(10), "didn't wait for the timeout");
        StringAssert.StartsWith(output.Output.Trim(), "got:");
    }

    [TestMethod]
    public async Task ASlowCommand_IsStopped()
    {
        var watch = Stopwatch.StartNew();

        var error = await Assert.ThrowsExactlyAsync<TimeoutException>(() => new KeyCommandRunner().RunAsync(
            Script("sleep 30", "ping -n 30 127.0.0.1 >nul"),
            TimeSpan.FromMilliseconds(500),
            CancellationToken.None));

        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(15), "stopped, not waited for");
        StringAssert.Contains(error.Message, "didn't finish");
    }

    [TestMethod]
    public async Task AMissingProgram_SaysSo()
    {
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => new KeyCommandRunner().RunAsync(
            new CommandLine("keynova-no-such-program-" + Guid.NewGuid().ToString("n"), []),
            TimeSpan.FromSeconds(5),
            CancellationToken.None));

        StringAssert.Contains(error.Message, "couldn't be started");
    }

    [TestMethod]
    public async Task HugeOutput_IsCapped()
    {
        var output = await new KeyCommandRunner().RunAsync(
            Script("head -c 300000 /dev/zero | tr '\\0' 'x'", "for /l %i in (1,1,6000) do @echo xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx"),
            TimeSpan.FromSeconds(30),
            CancellationToken.None);

        Assert.AreEqual(KeyCommandRunner.MaxOutputChars, output.Output.Length);
    }
}
