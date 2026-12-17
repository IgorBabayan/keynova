using System.Diagnostics;
using Keynova.Application.Instance;
using Keynova.Infrastructure;
using Keynova.Infrastructure.Instance;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.IntegrationTests;

/// <summary>
/// Runs the real keynova executable as a second process against a primary instance owned by the test,
/// exactly as a compositor or desktop shortcut would.
/// </summary>
[TestClass]
public sealed class CommandLineProcessTests
{
    private static string KeynovaDll
    {
        get
        {
            // tests/Keynova.IntegrationTests/bin/<Configuration>/net10.0 → src/Keynova.Desktop/bin/<Configuration>/net10.0
            var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            var configuration = testOutput.Parent!.Name;
            var root = testOutput.Parent.Parent!.Parent!.Parent!.Parent!.FullName;
            return Path.Combine(root, "src", "Keynova.Desktop", "bin", configuration, testOutput.Name, "keynova.dll");
        }
    }

    [TestMethod]
    public async Task Toggle_IsForwardedToTheRunningInstance()
    {
        using var home = new TempDirectory();
        await using var primary = StartPrimary(home, out var received);

        var result = await RunAsync(home, "--toggle");

        Assert.AreEqual(0, result.ExitCode, result.Output);
        Assert.AreEqual(new InstanceRequest(InstanceAction.Toggle), received.Single());
    }

    [TestMethod]
    public async Task PlainStart_AsksTheRunningInstanceToShowItself()
    {
        using var home = new TempDirectory();
        await using var primary = StartPrimary(home, out var received);

        var result = await RunAsync(home);

        Assert.AreEqual(0, result.ExitCode, result.Output);
        Assert.AreEqual(InstanceRequest.Start, received.Single());
    }

    [TestMethod]
    public async Task Replies_ArePrintedAndFailuresSetTheExitCode()
    {
        using var home = new TempDirectory();
        await using var primary = StartPrimary(home, out _, request =>
            request.Action == InstanceAction.Run ? InstanceReply.Fail($"No application matches '{request.Argument}'.") : new InstanceReply(true, "Indexed 12 applications."));

        var failed = await RunAsync(home, "--run", "missing-app");
        var succeeded = await RunAsync(home, "--reindex");

        Assert.AreEqual(1, failed.ExitCode);
        StringAssert.Contains(failed.Error, "No application matches 'missing-app'.");
        Assert.AreEqual(0, succeeded.ExitCode);
        StringAssert.Contains(succeeded.Output, "Indexed 12 applications.");
    }

    [TestMethod]
    public async Task Quit_WithNothingRunning_ExitsWithoutStartingTheUi()
    {
        using var home = new TempDirectory();

        var result = await RunAsync(home, "--quit");

        Assert.AreEqual(0, result.ExitCode, result.Error);
        StringAssert.Contains(result.Output, "Keynova is not running.");
        await using var after = SingleInstanceService.Acquire(EndpointFor(home), NullLogger.Instance);
        Assert.IsTrue(after.IsPrimary, "the lock is released when the process exits");
    }

    [TestMethod]
    public async Task WhileTheRunningInstanceQuits_ANewOneWaitsAndTakesOver()
    {
        using var home = new TempDirectory();
        await using var primary = StartPrimary(home, out var received);
        primary.StopAccepting();

        // --quit rather than a plain start: taking over as primary then ends without opening the UI.
        var next = RunAsync(home, "--quit");
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.IsFalse(next.IsCompleted, "the new process waits while the lock is held");
        await primary.DisposeAsync();
        var result = await next;

        Assert.AreEqual(0, result.ExitCode, result.Error);
        StringAssert.Contains(result.Output, "Keynova is not running.", "it became the primary instance");
        Assert.AreEqual(0, received.Count);
    }

    [TestMethod]
    public async Task WarmUp_LoadsTheProgramFilesAndLeavesARunningInstanceAlone()
    {
        using var home = new TempDirectory();
        await using var primary = StartPrimary(home, out var received);

        var result = await RunAsync(home, "--warm-up");

        Assert.AreEqual(0, result.ExitCode, result.Error);
        Assert.AreEqual(0, received.Count);
        var log = string.Concat(Directory.GetFiles(home.Combine("logs"), "*.log").Select(File.ReadAllText));
        StringAssert.Contains(log, "Warm-up finished: ");
        StringAssert.Contains(log, "(0 not loaded)");
    }

    [TestMethod]
    public async Task InvalidOptions_PrintUsageAndExitWithCode2()
    {
        using var home = new TempDirectory();

        var result = await RunAsync(home, "--bogus");

        Assert.AreEqual(2, result.ExitCode);
        StringAssert.Contains(result.Error, "Unknown option '--bogus'.");
        StringAssert.Contains(result.Error, "Usage: keynova");
    }

    [TestMethod]
    public async Task Help_PrintsUsage()
    {
        using var home = new TempDirectory();

        var result = await RunAsync(home, "--help");

        Assert.AreEqual(0, result.ExitCode);
        StringAssert.Contains(result.Output, "--run <application-id>");
    }

    private static InstanceEndpoint EndpointFor(TempDirectory home) =>
        InstanceEndpoint.For(AppPaths.Create(name => name == AppPaths.HomeOverrideVariable ? home.Path : null));

    private static SingleInstanceService StartPrimary(TempDirectory home, out List<InstanceRequest> received, Func<InstanceRequest, InstanceReply>? reply = null)
    {
        var requests = new List<InstanceRequest>();
        received = requests;
        var primary = SingleInstanceService.Acquire(EndpointFor(home), NullLogger.Instance);
        Assert.IsTrue(primary.IsPrimary);
        primary.StartListening((request, _) =>
        {
            lock (requests)
            {
                requests.Add(request);
            }

            return Task.FromResult(reply?.Invoke(request) ?? InstanceReply.Done);
        });
        return primary;
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(TempDirectory home, params string[] args)
    {
        Assert.IsTrue(File.Exists(KeynovaDll), $"Desktop build output not found at {KeynovaDll}");
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(KeynovaDll);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment[AppPaths.HomeOverrideVariable] = home.Path;
        start.Environment.Remove("DISPLAY");
        start.Environment.Remove("WAYLAND_DISPLAY");

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("keynova did not exit in time.");
        }

        return (process.ExitCode, await output, await error);
    }
}
