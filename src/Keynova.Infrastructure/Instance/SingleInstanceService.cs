using System.IO.Pipes;
using Keynova.Application.Instance;
using Microsoft.Extensions.Logging;

namespace Keynova.Infrastructure.Instance;

/// <summary>
/// One Keynova process per user. Primacy is decided by an exclusive lock on a file in the user's data
/// directory (released by the OS even after a crash). The primary process accepts requests on a named pipe
/// (a Unix domain socket on Linux) restricted to the current user: <see cref="PipeOptions.CurrentUserOnly"/>
/// makes .NET verify the peer's identity on both ends.
/// </summary>
public sealed class SingleInstanceService : ISingleInstanceService
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private readonly InstanceEndpoint _endpoint;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationTokenSource _accepting = new();
    private FileStream? _lock;
    private Task? _serverLoop;
    private int _disposed;

    private SingleInstanceService(InstanceEndpoint endpoint, FileStream? lockStream, ILogger logger)
    {
        _endpoint = endpoint;
        _lock = lockStream;
        _logger = logger;
    }

    public bool IsPrimary => _lock is not null;

    public InstanceEndpoint Endpoint => _endpoint;

    /// <summary>Tries to become the primary instance. Never throws for an already running instance.</summary>
    public static SingleInstanceService Acquire(InstanceEndpoint endpoint, ILogger logger)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(endpoint.LockFilePath)!);
        FileStream? lockStream = null;
        try
        {
            // FileShare.None is an exclusive lock on every OS (flock on Unix), held until the process exits.
            lockStream = new FileStream(endpoint.LockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            lockStream.SetLength(0);
            var pid = System.Text.Encoding.ASCII.GetBytes(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            lockStream.Write(pid);
            lockStream.Flush();
        }
        catch (IOException)
        {
            lockStream?.Dispose();
            lockStream = null;
        }
        catch (UnauthorizedAccessException)
        {
            lockStream?.Dispose();
            lockStream = null;
        }

        return new SingleInstanceService(endpoint, lockStream, logger);
    }

    /// <summary>Sends <paramref name="request"/> to the primary instance.</summary>
    /// <exception cref="TimeoutException">No primary instance accepted the connection in time.</exception>
    public static async Task<InstanceReply> SendAsync(InstanceEndpoint endpoint, InstanceRequest request, TimeSpan connectTimeout, CancellationToken cancellationToken = default)
    {
        await using var client = new NamedPipeClientStream(".", endpoint.PipeName, PipeDirection.InOut, Options);
        await client.ConnectAsync((int)connectTimeout.TotalMilliseconds, cancellationToken).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        await InstanceProtocol.WriteAsync(client, new WireRequest(InstanceProtocol.Version, request.Action, request.Argument), InstanceJsonContext.Default.WireRequest, timeout.Token).ConfigureAwait(false);
        var reply = await InstanceProtocol.ReadAsync(client, InstanceJsonContext.Default.WireReply, timeout.Token).ConfigureAwait(false)
            ?? throw new InvalidDataException("The running Keynova sent an invalid reply.");
        return new InstanceReply(reply.Ok, reply.Message);
    }

    public void StartListening(Func<InstanceRequest, CancellationToken, Task<InstanceReply>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (!IsPrimary)
        {
            throw new InvalidOperationException("Only the primary instance can accept requests.");
        }

        if (_serverLoop is not null)
        {
            return;
        }

        PrepareSocketLocation();

        // Open the first server instance before returning, so the endpoint is reachable as soon as this call
        // completes. Creating it on the thread pool left a window where a client could spend its whole connect
        // budget before the pipe existed when the pool was busy. If it cannot be opened yet, the loop retries.
        var first = TryCreateServer();
        _serverLoop = Task.Run(() => AcceptLoopAsync(handler, first, _accepting.Token, _stopping.Token));
    }

    public void StopAccepting()
    {
        if (!_accepting.IsCancellationRequested)
        {
            // Marks the source as cancelled right away; the accept loop then ends on the thread pool.
            _ = _accepting.CancelAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        StopAccepting();
        await _stopping.CancelAsync().ConfigureAwait(false);
        if (_serverLoop is not null)
        {
            try
            {
                await _serverLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
            }
        }

        if (IsPrimary && _endpoint.IsSocketPath)
        {
            TryDelete(_endpoint.PipeName);
        }

        _lock?.Dispose();
        _lock = null;
        _stopping.Dispose();
    }

    private void PrepareSocketLocation()
    {
        if (!_endpoint.IsSocketPath)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_endpoint.RuntimeDirectory);
        }
        else
        {
            // Owner-only directory; the socket itself is also checked with peer credentials.
            Directory.CreateDirectory(_endpoint.RuntimeDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        // We hold the lock, so any existing socket file is left over from a crashed instance.
        TryDelete(_endpoint.PipeName);
    }

    private async Task AcceptLoopAsync(Func<InstanceRequest, CancellationToken, Task<InstanceReply>> handler, NamedPipeServerStream? first, CancellationToken accepting, CancellationToken stopping)
    {
        _logger.LogInformation("Listening for Keynova requests on {Endpoint}", _endpoint.PipeName);

        // A waiting server instance must always exist before a connected one is released: on Unix all
        // instances share one listening socket that closes when the last instance is disposed, which would
        // reset clients connecting in that window.
        var waiting = first ?? await CreateServerAsync(accepting).ConfigureAwait(false);
        while (waiting is not null && !accepting.IsCancellationRequested)
        {
            try
            {
                await waiting.WaitForConnectionAsync(accepting).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Includes connections from other users, which CurrentUserOnly rejects.
                _logger.LogWarning(ex, "Rejected a request connection");
                var replacement = await CreateServerAsync(accepting).ConfigureAwait(false);
                await waiting.DisposeAsync().ConfigureAwait(false);
                waiting = replacement;
                continue;
            }

            var connected = waiting;
            waiting = await CreateServerAsync(accepting).ConfigureAwait(false);
            _ = Task.Run(() => ServeAsync(connected, handler, stopping), CancellationToken.None);
        }

        if (waiting is not null)
        {
            await waiting.DisposeAsync().ConfigureAwait(false);
        }
    }

    private NamedPipeServerStream? TryCreateServer()
    {
        try
        {
            return NewServer();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not open the request channel; retrying");
            return null;
        }
    }

    private NamedPipeServerStream NewServer() =>
        new(_endpoint.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, Options);

    private async Task<NamedPipeServerStream?> CreateServerAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                return NewServer();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Could not open the request channel; retrying");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        return null;
    }

    private async Task ServeAsync(NamedPipeServerStream server, Func<InstanceRequest, CancellationToken, Task<InstanceReply>> handler, CancellationToken stopping)
    {
        await using (server.ConfigureAwait(false))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(RequestTimeout);
            try
            {
                var wire = await InstanceProtocol.ReadAsync(server, InstanceJsonContext.Default.WireRequest, timeout.Token).ConfigureAwait(false);
                if (_accepting.IsCancellationRequested)
                {
                    // Quitting: no reply, so the sender tries again and takes over once this process is gone.
                    return;
                }

                InstanceReply reply;
                if (wire is null || !Enum.IsDefined(wire.Action))
                {
                    reply = InstanceReply.Fail("Malformed request.");
                }
                else if (wire.Version != InstanceProtocol.Version)
                {
                    reply = InstanceReply.Fail("A different Keynova version is running. Quit it and start this one again.");
                }
                else
                {
                    reply = await handler(new InstanceRequest(wire.Action, wire.Argument), timeout.Token).ConfigureAwait(false);
                }

                await InstanceProtocol.WriteAsync(server, new WireReply(reply.Ok, reply.Message), InstanceJsonContext.Default.WireReply, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or EndOfStreamException or InvalidDataException)
            {
                _logger.LogDebug(ex, "Request connection ended early");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Request handling failed");
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
