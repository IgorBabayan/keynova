using System.IO.Pipes;
using System.Runtime.Versioning;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.Logging;

namespace Keynova.Platform.Windows;

/// <summary>
/// Keynova's end of the channel to the administrator helper: hands it the Win shortcuts and runs the ones it
/// reports. Waiting for a helper is a single pending asynchronous accept, so it costs nothing when the
/// helper is not installed.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class AdminShortcutBridge : IDisposable
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private readonly Action<int> _onFired;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Lock _gate = new();
    private byte[] _frame = AdminShortcutProtocol.EncodeShortcuts([]);
    private NamedPipeServerStream? _client;

    public AdminShortcutBridge(Func<string> pipeName, Action<int> onFired, ILogger logger)
    {
        _onFired = onFired;
        _logger = logger;
        _ = Task.Run(() => AcceptLoopAsync(pipeName(), _stop.Token));
    }

    /// <summary>Whether a helper is connected right now.</summary>
    public bool IsConnected
    {
        get
        {
            lock (_gate)
            {
                return _client is not null;
            }
        }
    }

    /// <summary>Replaces the set of shortcuts the helper watches for.</summary>
    public void Publish(IReadOnlyCollection<AdminShortcut> shortcuts)
    {
        var frame = AdminShortcutProtocol.EncodeShortcuts(shortcuts);
        NamedPipeServerStream? client;
        lock (_gate)
        {
            _frame = frame;
            client = _client;
        }

        if (client is not null)
        {
            _ = SendAsync(client, null, _stop.Token);
        }
    }

    /// <summary>
    /// Asks the helper to bring <paramref name="window"/> (Keynova's own) to the front. False when no helper is
    /// connected, so nothing is allocated or written.
    /// </summary>
    public bool RequestFocus(nint window)
    {
        NamedPipeServerStream? client;
        lock (_gate)
        {
            client = _client;
        }

        if (client is null || window == 0)
        {
            return false;
        }

        var frame = new byte[AdminShortcutProtocol.FocusSize];
        AdminShortcutProtocol.EncodeFocus(window, frame);
        _ = SendAsync(client, frame, _stop.Token);
        return true;
    }

    public void Dispose()
    {
        _stop.Cancel();
        lock (_gate)
        {
            _client?.Dispose();
            _client = null;
        }
    }

    private async Task AcceptLoopAsync(string pipeName, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another process holds the name; the helper checks who it talks to, so just give up.
                _logger.LogWarning(ex, "Shortcuts in administrator apps are unavailable: the helper channel is in use");
                return;
            }

            try
            {
                await server.WaitForConnectionAsync(stopping).ConfigureAwait(false);
                lock (_gate)
                {
                    _client = server;
                }

                await SendAsync(server, null, stopping).ConfigureAwait(false);
                await ReadFiredAsync(server, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                _logger.LogDebug(ex, "The administrator helper disconnected");
            }
            finally
            {
                lock (_gate)
                {
                    if (_client == server)
                    {
                        _client = null;
                    }
                }

                await server.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task ReadFiredAsync(NamedPipeServerStream server, CancellationToken stopping)
    {
        var frame = new byte[AdminShortcutProtocol.FiredSize];
        while (true)
        {
            await server.ReadExactlyAsync(frame, stopping).ConfigureAwait(false);
            if (AdminShortcutProtocol.TryDecodeFired(frame, out var nativeId))
            {
                _onFired(nativeId);
            }
        }
    }

    /// <summary>
    /// Sends <paramref name="frame"/>, or with null whatever shortcut set is current, once the channel is free, so
    /// racing updates can't arrive out of order or interleave.
    /// </summary>
    private async Task SendAsync(NamedPipeServerStream client, byte[]? frame, CancellationToken stopping)
    {
        try
        {
            await _writeLock.WaitAsync(stopping).ConfigureAwait(false);
            try
            {
                if (frame is null)
                {
                    lock (_gate)
                    {
                        frame = _frame;
                    }
                }

                await client.WriteAsync(frame, stopping).ConfigureAwait(false);
                await client.FlushAsync(stopping).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The read loop notices the disconnect.
        }
    }
}
