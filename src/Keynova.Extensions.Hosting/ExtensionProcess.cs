using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Extensions.Hosting;

/// <summary>An error the extension reported, or a failure talking to it (timeout, crash, bad message).</summary>
public sealed class ExtensionException(string message) : Exception(message);

/// <summary>
/// One running extension program. Keynova and the extension exchange JSON-RPC 2.0 messages, one per line, over the
/// program's standard input and output. The program runs as a separate process in its own folder with a minimal
/// environment, so a crash, hang or memory leak in an extension can't take Keynova down; Keynova never loads
/// extension code into its own process. Calls from the extension to Keynova go through <c>handler</c>, which checks
/// the extension's permissions.
/// </summary>
public sealed class ExtensionProcess : IAsyncDisposable
{
    /// <summary>The longest message accepted from an extension; anything longer ends the process.</summary>
    public const int MaxMessageChars = 2 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Process _process;
    private readonly Func<string, JsonElement, CancellationToken, Task<JsonNode?>> _handler;
    private readonly ILogger _logger;
    private readonly string _name;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _reader;
    private readonly Task _errors;
    private long _nextId;
    private int _disposed;

    /// <summary>Set when the program's output ends: from then on it can't answer, whether or not it has exited.</summary>
    private volatile bool _outputClosed;

    private ExtensionProcess(Process process, string name, Func<string, JsonElement, CancellationToken, Task<JsonNode?>> handler, ILogger logger)
    {
        _process = process;
        _name = name;
        _handler = handler;
        _logger = logger;
        _reader = Task.Run(ReadLoopAsync);
        _errors = Task.Run(ReadErrorsAsync);
    }

    /// <summary>
    /// True once the program has exited or its output has ended. The output ends first when it crashes: the system
    /// may report the exit a moment later, and a request sent in between would go to a program that can't answer.
    /// </summary>
    public bool HasExited
    {
        get
        {
            if (_outputClosed)
            {
                return true;
            }

            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    /// <summary>Starts <paramref name="program"/> with <paramref name="arguments"/> (never through a shell).</summary>
    public static ExtensionProcess Start(
        string name,
        string program,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        Func<string, JsonElement, CancellationToken, Task<JsonNode?>> handler,
        ILogger? logger = null)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            WorkingDirectory = workingDirectory,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // Only what a program needs to run: no inherited tokens, keys or proxies from Keynova's environment.
        start.Environment.Clear();
        foreach (var (key, value) in environment)
        {
            start.Environment[key] = value;
        }

        var process = Process.Start(start) ?? throw new ExtensionException($"{name} didn't start.");
        return new ExtensionProcess(process, name, handler, logger ?? NullLogger.Instance);
    }

    /// <summary>Sends a request and waits for its result, up to <paramref name="timeout"/>.</summary>
    public async Task<JsonElement> RequestAsync(string method, JsonNode? parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (HasExited)
        {
            throw new ExtensionException($"{_name} isn't running.");
        }

        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
            if (parameters is not null)
            {
                message["params"] = parameters;
            }

            await WriteAsync(message, cancellationToken).ConfigureAwait(false);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            try
            {
                return await completion.Task.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ExtensionException($"{_name} didn't answer in time.");
            }
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        try
        {
            // Closing stdin is the polite "please exit"; the process is ended if it doesn't.
            _process.StandardInput.Close();
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await _process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException)
        {
            Kill();
        }

        // Wait until it has really gone: on Windows its files stay locked while it runs.
        try
        {
            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
        }

        FailPending($"{_name} stopped.");
        await Task.WhenAll(_reader, _errors).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _process.Dispose();
        _writeLock.Dispose();
        _stopping.Dispose();
    }

    private void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
    }

    private async Task WriteAsync(JsonNode message, CancellationToken cancellationToken)
    {
        var line = message.ToJsonString();
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _process.StandardInput.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            throw new ExtensionException($"{_name} isn't running.");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        var reader = _process.StandardOutput;
        var buffer = new char[8192];
        var line = new StringBuilder();
        try
        {
            while (!_stopping.IsCancellationRequested)
            {
                var read = await reader.ReadAsync(buffer, _stopping.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                var start = 0;
                for (var i = 0; i < read; i++)
                {
                    if (buffer[i] != '\n')
                    {
                        continue;
                    }

                    line.Append(buffer, start, i - start);
                    start = i + 1;
                    Dispatch(line.ToString());
                    line.Clear();
                }

                line.Append(buffer, start, read - start);
                if (line.Length > MaxMessageChars)
                {
                    _logger.LogWarning("Extension {Extension} sent a message over the size limit; stopping it", _name);
                    Kill();
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }

        // Before failing the pending requests: whoever sees "stopped" must also see the program as stopped.
        _outputClosed = true;
        FailPending($"{_name} stopped.");
    }

    private void Dispatch(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException)
        {
            _logger.LogWarning("Extension {Extension} wrote something that isn't JSON-RPC", _name);
            return;
        }

        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            return;
        }

        if (root.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String)
        {
            // A call or notification from the extension.
            var id = root.TryGetProperty("id", out var idElement) ? idElement.Clone() : (JsonElement?)null;
            var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
            var name = method.GetString()!;
            document.Dispose();
            _ = HandleCallAsync(name, parameters, id);
            return;
        }

        if (root.TryGetProperty("id", out var responseId) && responseId.TryGetInt64(out var key) && _pending.TryRemove(key, out var completion))
        {
            if (root.TryGetProperty("error", out var error))
            {
                var message = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                    ? m.GetString()!
                    : "The extension reported an error.";
                completion.TrySetException(new ExtensionException(Truncate(message, 300)));
            }
            else
            {
                completion.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
            }
        }

        document.Dispose();
    }

    private async Task HandleCallAsync(string method, JsonElement parameters, JsonElement? id)
    {
        JsonObject reply;
        try
        {
            var result = await _handler(method, parameters, _stopping.Token).ConfigureAwait(false);
            reply = new JsonObject { ["jsonrpc"] = "2.0", ["result"] = result };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            reply = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["error"] = new JsonObject { ["code"] = -32000, ["message"] = ex.Message },
            };
        }

        if (id is not { } requestId)
        {
            return;
        }

        reply["id"] = JsonNode.Parse(requestId.GetRawText());
        try
        {
            await WriteAsync(reply, _stopping.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ExtensionException or OperationCanceledException)
        {
        }
    }

    /// <summary>Standard error is the extension's log: kept short and rate-limited so it can't flood Keynova's.</summary>
    private async Task ReadErrorsAsync()
    {
        var window = Stopwatch.StartNew();
        var lines = 0;
        try
        {
            while (await _process.StandardError.ReadLineAsync(_stopping.Token).ConfigureAwait(false) is { } line)
            {
                if (window.Elapsed > TimeSpan.FromMinutes(1))
                {
                    window.Restart();
                    lines = 0;
                }

                if (++lines <= 50)
                {
                    _logger.LogInformation("[{Extension}] {Line}", _name, Truncate(line, 500));
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
    }

    private void FailPending(string message)
    {
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var completion))
            {
                completion.TrySetException(new ExtensionException(message));
            }
        }
    }

    internal static string Truncate(string text, int length) => text.Length <= length ? text : string.Concat(text.AsSpan(0, length), "…");
}
