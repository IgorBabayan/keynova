using System.Buffers.Binary;
using System.IO.Pipes;
using Keynova.Application.Instance;
using Keynova.Infrastructure;
using Keynova.Infrastructure.Instance;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class SingleInstanceTests
{
    private static readonly TimeSpan Connect = TimeSpan.FromSeconds(3);

    private static InstanceEndpoint EndpointIn(TempDirectory temp) =>
        InstanceEndpoint.For(new AppPaths(temp.Combine("config"), temp.Combine("data"), temp.Combine("logs"), temp.Combine("run")));

    private static SingleInstanceService Acquire(InstanceEndpoint endpoint) =>
        SingleInstanceService.Acquire(endpoint, NullLogger.Instance);

    [TestMethod]
    public async Task OnlyTheFirstInstance_IsPrimary()
    {
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);

        await using var first = Acquire(endpoint);
        await using var second = Acquire(endpoint);

        Assert.IsTrue(first.IsPrimary);
        Assert.IsFalse(second.IsPrimary);
        Assert.ThrowsExactly<InvalidOperationException>(() => second.StartListening((_, _) => Task.FromResult(InstanceReply.Done)));
    }

    [TestMethod]
    public async Task ReleasingTheLock_LetsTheNextInstanceTakeOver()
    {
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);

        var first = Acquire(endpoint);
        await first.DisposeAsync();
        await using var next = Acquire(endpoint);

        Assert.IsTrue(next.IsPrimary);
    }

    [TestMethod]
    public async Task Requests_ReachThePrimaryAndRepliesComeBack()
    {
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        await using var primary = Acquire(endpoint);
        var received = new List<InstanceRequest>();
        primary.StartListening((request, _) =>
        {
            lock (received)
            {
                received.Add(request);
            }

            return Task.FromResult(new InstanceReply(true, $"did {request.Action}"));
        });

        var toggle = await SingleInstanceService.SendAsync(endpoint, new InstanceRequest(InstanceAction.Toggle), Connect);
        var run = await SingleInstanceService.SendAsync(endpoint, new InstanceRequest(InstanceAction.Run, "win:programs/ünïcode app.lnk"), Connect);

        Assert.AreEqual(new InstanceReply(true, "did Toggle"), toggle);
        Assert.AreEqual(new InstanceReply(true, "did Run"), run);
        CollectionAssert.AreEqual(
            new[] { new InstanceRequest(InstanceAction.Toggle), new InstanceRequest(InstanceAction.Run, "win:programs/ünïcode app.lnk") },
            received);
    }

    [TestMethod]
    public async Task TheEndpoint_IsReachableAsSoonAsStartListeningReturns()
    {
        // Regression: the first pipe instance used to be created on the thread pool after StartListening
        // returned, so on a busy machine a client could time out before the endpoint existed.
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        await using var primary = Acquire(endpoint);
        primary.StartListening((_, _) => Task.FromResult(InstanceReply.Done));

        // A zero timeout makes exactly one connection attempt, with no retrying.
        using var client = new NamedPipeClientStream(".", endpoint.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        client.Connect(0);

        Assert.IsTrue(client.IsConnected);
    }

    [TestMethod]
    public async Task ConcurrentRequests_AreAllServed()
    {
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        await using var primary = Acquire(endpoint);
        primary.StartListening(async (request, ct) =>
        {
            await Task.Delay(50, ct);
            return new InstanceReply(true, request.Argument);
        });

        // Generous timeout: this checks that every request is served, not how fast under a busy test run.
        var replies = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            SingleInstanceService.SendAsync(endpoint, new InstanceRequest(InstanceAction.Command, $"c{i}"), TimeSpan.FromSeconds(15))));

        CollectionAssert.AreEquivalent(Enumerable.Range(0, 8).Select(i => $"c{i}").ToArray(), replies.Select(r => r.Message).ToArray());
    }

    [TestMethod]
    public async Task BackToBackRequests_NeverHitAClosedListener()
    {
        // Regression: fast requests used to dispose the only server instance before the next one existed,
        // briefly closing the shared Unix listening socket and resetting the next client.
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        await using var primary = Acquire(endpoint);
        primary.StartListening((_, _) => Task.FromResult(InstanceReply.Done));

        for (var i = 0; i < 50; i++)
        {
            Assert.IsTrue((await SingleInstanceService.SendAsync(endpoint, new InstanceRequest(InstanceAction.Show), Connect)).Ok);
        }
    }

    [TestMethod]
    public async Task Sending_WithoutARunningInstance_TimesOut()
    {
        using var temp = new TempDirectory();

        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            SingleInstanceService.SendAsync(EndpointIn(temp), new InstanceRequest(InstanceAction.Show), TimeSpan.FromMilliseconds(200)));
    }

    [TestMethod]
    public async Task MalformedMessages_AreRejectedAndTheServerKeepsWorking()
    {
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        await using var primary = Acquire(endpoint);
        primary.StartListening((_, _) => Task.FromResult(InstanceReply.Done));

        await SendRawAsync(endpoint, "{\"version\":1,\"action\":\"Explode\"}"u8.ToArray());
        await SendRawAsync(endpoint, "not json at all"u8.ToArray());
        await using (var client = await ConnectAsync(endpoint))
        {
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, 50 * 1024 * 1024);
            await client.WriteAsync(header);
        }

        var reply = await SingleInstanceService.SendAsync(endpoint, new InstanceRequest(InstanceAction.Show), Connect);
        Assert.IsTrue(reply.Ok);
    }

    [TestMethod]
    public async Task OlderOrNewerProtocolVersions_GetAClearAnswer()
    {
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        await using var primary = Acquire(endpoint);
        primary.StartListening((_, _) => Task.FromResult(InstanceReply.Done));

        var reply = await SendRawAsync(endpoint, "{\"version\":99,\"action\":\"Show\"}"u8.ToArray());

        StringAssert.Contains(reply, "different Keynova version");
    }

    [TestMethod]
    public async Task StaleSocketFiles_FromACrash_AreReplaced()
    {
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        if (!endpoint.IsSocketPath)
        {
            Assert.Inconclusive("Windows named pipes leave no file behind.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(endpoint.PipeName)!);
        await File.WriteAllTextAsync(endpoint.PipeName, "stale");
        await using var primary = Acquire(endpoint);
        primary.StartListening((_, _) => Task.FromResult(InstanceReply.Done));

        var reply = await SingleInstanceService.SendAsync(endpoint, new InstanceRequest(InstanceAction.Show), Connect);

        Assert.IsTrue(reply.Ok);
    }

    [TestMethod]
    public async Task Shutdown_StopsListeningAndRemovesTheSocket()
    {
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        var primary = Acquire(endpoint);
        primary.StartListening((_, _) => Task.FromResult(InstanceReply.Done));
        await SingleInstanceService.SendAsync(endpoint, new InstanceRequest(InstanceAction.Show), Connect);

        await primary.DisposeAsync();

        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            SingleInstanceService.SendAsync(endpoint, new InstanceRequest(InstanceAction.Show), TimeSpan.FromMilliseconds(200)));
        if (endpoint.IsSocketPath)
        {
            Assert.IsFalse(File.Exists(endpoint.PipeName));
        }
    }

    [TestMethod]
    public async Task AQuittingInstance_TurnsNewRequestsAwayButAnswersTheOneInProgress()
    {
        // Regression: "start" was accepted by a Keynova that was already quitting, and lost.
        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        await using var primary = Acquire(endpoint);
        var handled = new System.Collections.Concurrent.ConcurrentQueue<InstanceAction>();
        primary.StartListening((request, _) =>
        {
            handled.Enqueue(request.Action);
            if (request.Action == InstanceAction.Quit)
            {
                primary.StopAccepting();
            }

            return Task.FromResult(InstanceReply.Done);
        });

        // Connected before the quit, but its request only arrives afterwards.
        await using var early = await ConnectAsync(endpoint);
        var quit = await SingleInstanceService.SendAsync(endpoint, new InstanceRequest(InstanceAction.Quit), Connect);

        Assert.IsTrue(quit.Ok);
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await early.WriteAsync(new byte[] { 2, 0, 0, 0, (byte)'{', (byte)'}' });
            await early.ReadExactlyAsync(new byte[4]);
        });
        var refused = await Assert.ThrowsAsync<Exception>(() =>
            SingleInstanceService.SendAsync(endpoint, InstanceRequest.Start, TimeSpan.FromMilliseconds(300)));
        Assert.IsTrue(refused is TimeoutException or IOException, refused.ToString());
        CollectionAssert.AreEqual(new[] { InstanceAction.Quit }, handled.ToArray());
        await using var next = Acquire(endpoint);
        Assert.IsFalse(next.IsPrimary, "the lock is held until the process is done");
    }

    [TestMethod]
    public void UnixSocketDirectory_IsPrivateToTheUser()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Windows pipes are protected by their ACL instead.");
        }

        using var temp = new TempDirectory();
        var endpoint = EndpointIn(temp);
        if (!endpoint.IsSocketPath)
        {
            // A long temp path can exceed the socket path limit; Keynova then uses a pipe name,
            // which .NET still restricts to the current user. Installed paths are well within the limit.
            Assert.Inconclusive($"Socket path too long for this temp directory; fell back to '{endpoint.PipeName}'.");
        }

        using var primary = new DisposableInstance(Acquire(endpoint));
        primary.Instance.StartListening((_, _) => Task.FromResult(InstanceReply.Done));

        var mode = File.GetUnixFileMode(Path.GetDirectoryName(endpoint.PipeName)!);
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, mode);
    }

    [TestMethod]
    public void Endpoints_AreStablePerDataDirectoryAndDistinctAcrossThem()
    {
        using var a = new TempDirectory();
        using var b = new TempDirectory();

        Assert.AreEqual(EndpointIn(a), EndpointIn(a));
        Assert.AreNotEqual(EndpointIn(a).PipeName, EndpointIn(b).PipeName);
        StringAssert.StartsWith(Path.GetFileName(EndpointIn(a).PipeName), "keynova-");
    }

    private static async Task<NamedPipeClientStream> ConnectAsync(InstanceEndpoint endpoint)
    {
        var client = new NamedPipeClientStream(".", endpoint.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(3000);
        return client;
    }

    private static async Task<string> SendRawAsync(InstanceEndpoint endpoint, byte[] payload)
    {
        await using var client = await ConnectAsync(endpoint);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await client.WriteAsync(header);
        await client.WriteAsync(payload);
        await client.FlushAsync();

        var replyHeader = new byte[4];
        await client.ReadExactlyAsync(replyHeader);
        var reply = new byte[BinaryPrimitives.ReadInt32LittleEndian(replyHeader)];
        await client.ReadExactlyAsync(reply);
        return System.Text.Encoding.UTF8.GetString(reply);
    }

    private sealed class DisposableInstance(SingleInstanceService instance) : IDisposable
    {
        public SingleInstanceService Instance { get; } = instance;

        public void Dispose() => Instance.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
