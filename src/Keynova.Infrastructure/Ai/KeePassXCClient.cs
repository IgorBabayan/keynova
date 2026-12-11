using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keynova.Application.Ai;
using Keynova.Application.Settings;

namespace Keynova.Infrastructure.Ai;

/// <summary>
/// Talks to a running KeePassXC the way its browser extension does: over KeePassXC's local socket (a named pipe on
/// Windows), with every message encrypted by NaCl boxes. Keynova never sees the master password or the database file;
/// KeePassXC asks the user before it connects and before it hands out an entry.
/// </summary>
public sealed class KeePassXCClient : IKeePassXCClient
{
    public const string ServerName = "org.keepassxc.KeePassXC.BrowserServer";
    public const int MaxMessageBytes = 1024 * 1024;

    private const int DatabaseNotOpened = 1;
    private const int ActionDenied = 6;
    private const int AssociationFailed = 8;
    private const int NoLoginsFound = 15;

    private readonly Func<CancellationToken, Task<Stream>> _connect;

    public KeePassXCClient()
        : this(null)
    {
    }

    /// <param name="connect">Opens the connection to KeePassXC; tests pass their own.</param>
    public KeePassXCClient(Func<CancellationToken, Task<Stream>>? connect) => _connect = connect ?? ConnectAsync;

    /// <summary>How long a quick request may take.</summary>
    public static TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long to wait while KeePassXC shows a dialog (naming the connection, allowing access, unlocking).</summary>
    public static TimeSpan DialogTimeout { get; set; } = TimeSpan.FromMinutes(2);

    public Task<KeePassXCAssociation> AssociateAsync(CancellationToken cancellationToken) => Explained<KeePassXCAssociation>(async () =>
    {
        await using var session = await Session.OpenAsync(_connect, cancellationToken).ConfigureAwait(false);
        var (identity, _) = NaCl.CreateKeyPair();
        var request = new JsonObject
        {
            ["action"] = "associate",
            ["key"] = Convert.ToBase64String(session.PublicKey),
            ["idKey"] = Convert.ToBase64String(identity),
        };
        var answer = await session.SendEncryptedAsync("associate", request, triggerUnlock: true, DialogTimeout, cancellationToken).ConfigureAwait(false);
        var id = Text(answer["id"]);
        if (string.IsNullOrEmpty(id))
        {
            throw new KeePassXCException("KeePassXC didn't confirm the connection.");
        }

        return new KeePassXCAssociation { Id = id, Key = Convert.ToBase64String(identity) };
    });

    public Task<string?> GetPasswordAsync(string url, KeePassXCAssociation association, CancellationToken cancellationToken) => Explained<string?>(async () =>
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            throw new KeePassXCException($"\"{url}\" isn't a URL; KeePassXC finds entries by their URL.");
        }

        await using var session = await Session.OpenAsync(_connect, cancellationToken).ConfigureAwait(false);
        var request = new JsonObject
        {
            ["action"] = "get-logins",
            ["url"] = url,
            ["keys"] = new JsonArray(new JsonObject { ["id"] = association.Id, ["key"] = association.Key }),
        };
        JsonObject answer;
        try
        {
            answer = await session.SendEncryptedAsync("get-logins", request, triggerUnlock: true, DialogTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (KeePassXCRefusedException ex) when (ex.Code == NoLoginsFound)
        {
            return null;
        }

        if (answer["entries"] is not JsonArray entries)
        {
            return null;
        }

        foreach (var entry in entries)
        {
            if (Text(entry?["password"]) is { Length: > 0 } password)
            {
                return password;
            }
        }

        return (string?)null;
    });

    /// <summary>Every refusal reaches the caller as a <see cref="KeePassXCException"/> with a message for the user.</summary>
    private static async Task<T> Explained<T>(Func<Task<T>> run)
    {
        try
        {
            return await run().ConfigureAwait(false);
        }
        catch (KeePassXCRefusedException ex)
        {
            throw new KeePassXCException(ex.Message, ex);
        }
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>KeePassXC's socket: a named pipe per user on Windows, a Unix socket in the runtime or temporary folder elsewhere.</summary>
    private static async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", $"{ServerName}_{Environment.UserName}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync((int)TimeSpan.FromSeconds(2).TotalMilliseconds, cancellationToken).ConfigureAwait(false);
                return pipe;
            }
            catch (TimeoutException ex)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw NotRunning(ex);
            }
        }

        foreach (var path in SocketPaths(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"), Path.GetTempPath()))
        {
            if (!File.Exists(path))
            {
                continue;
            }

            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException)
            {
                socket.Dispose();
            }
        }

        throw NotRunning(null);
    }

    /// <summary>Where KeePassXC 2.7+ (also as a Flatpak), older versions and macOS put the socket, in that order.</summary>
    internal static IEnumerable<string> SocketPaths(string? runtimeDirectory, string temporaryDirectory)
    {
        if (!string.IsNullOrEmpty(runtimeDirectory))
        {
            yield return Path.Combine(runtimeDirectory, "app", "org.keepassxc.KeePassXC", ServerName);
            yield return Path.Combine(runtimeDirectory, ServerName);
        }

        yield return Path.Combine(temporaryDirectory, ServerName);
    }

    private static KeePassXCException NotRunning(Exception? inner) => new(
        "KeePassXC isn't running, or browser integration is off. Open KeePassXC and turn on Settings → Browser Integration.", inner);

    /// <summary>KeePassXC answered with an error code.</summary>
    private sealed class KeePassXCRefusedException(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }

    /// <summary>One connection: its own key pair and client id, exchanged with KeePassXC's public key first.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly Stream _stream;
        private readonly byte[] _secret;
        private readonly string _clientId;
        private readonly byte[] _buffer = new byte[16 * 1024];
        private readonly MemoryStream _pending = new();
        private byte[] _serverKey = [];

        private Session(Stream stream)
        {
            _stream = stream;
            (PublicKey, _secret) = NaCl.CreateKeyPair();
            _clientId = Convert.ToBase64String(RandomNumberGenerator.GetBytes(NaCl.NonceBytes));
        }

        public byte[] PublicKey { get; }

        public static async Task<Session> OpenAsync(Func<CancellationToken, Task<Stream>> connect, CancellationToken cancellationToken)
        {
            Stream stream;
            try
            {
                stream = await connect(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException)
            {
                throw NotRunning(ex);
            }

            var session = new Session(stream);
            try
            {
                await session.ExchangeKeysAsync(cancellationToken).ConfigureAwait(false);
                return session;
            }
            catch
            {
                await session.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            CryptographicOperations.ZeroMemory(_secret);
            await _stream.DisposeAsync().ConfigureAwait(false);
        }

        private async Task ExchangeKeysAsync(CancellationToken cancellationToken)
        {
            var nonce = RandomNumberGenerator.GetBytes(NaCl.NonceBytes);
            var request = new JsonObject
            {
                ["action"] = "change-public-keys",
                ["publicKey"] = Convert.ToBase64String(PublicKey),
                ["nonce"] = Convert.ToBase64String(nonce),
                ["clientID"] = _clientId,
            };
            var answer = await RoundTripAsync("change-public-keys", request, RequestTimeout, cancellationToken).ConfigureAwait(false);
            ThrowIfError(answer);
            CheckNonce(answer, nonce);
            _serverKey = Base64(answer["publicKey"]) is { Length: NaCl.KeyBytes } key
                ? key
                : throw new KeePassXCException("KeePassXC didn't send its key.");
        }

        /// <summary>Sends an encrypted request and returns KeePassXC's decrypted answer.</summary>
        public async Task<JsonObject> SendEncryptedAsync(string action, JsonObject message, bool triggerUnlock, TimeSpan timeout, CancellationToken cancellationToken)
        {
            for (var attempt = 0; ; attempt++)
            {
                var nonce = RandomNumberGenerator.GetBytes(NaCl.NonceBytes);
                var box = NaCl.Box(Encoding.UTF8.GetBytes(message.ToJsonString()), nonce, _serverKey, _secret);
                var request = new JsonObject
                {
                    ["action"] = action,
                    ["message"] = Convert.ToBase64String(box),
                    ["nonce"] = Convert.ToBase64String(nonce),
                    ["clientID"] = _clientId,
                };
                if (triggerUnlock)
                {
                    request["triggerUnlock"] = "true";
                }

                var answer = await RoundTripAsync(action, request, timeout, cancellationToken).ConfigureAwait(false);
                try
                {
                    ThrowIfError(answer);
                }
                catch (KeePassXCRefusedException ex) when (ex.Code == DatabaseNotOpened && triggerUnlock && attempt == 0)
                {
                    // KeePassXC shows its unlock dialog and announces when the database is open; then ask again.
                    await WaitForUnlockAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var replyNonce = Base64(answer["nonce"]) ?? throw new KeePassXCException("KeePassXC's answer had no nonce.");
                CheckNonce(answer, nonce);
                var plain = Base64(answer["message"]) is { } encrypted ? NaCl.Open(encrypted, replyNonce, _serverKey, _secret) : null;
                if (plain is null || JsonNode.Parse(plain) is not JsonObject decrypted)
                {
                    throw new KeePassXCException("KeePassXC's answer couldn't be decrypted.");
                }

                ThrowIfError(decrypted);
                return decrypted;
            }
        }

        private async Task WaitForUnlockAsync(CancellationToken cancellationToken)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(DialogTimeout);
            try
            {
                while (true)
                {
                    var message = await ReadMessageAsync(limit.Token).ConfigureAwait(false);
                    if (Text(message["action"]) == "database-unlocked")
                    {
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new KeePassXCException("The KeePassXC database is locked. Unlock it and try again.");
            }
        }

        private async Task<JsonObject> RoundTripAsync(string action, JsonObject request, TimeSpan timeout, CancellationToken cancellationToken)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                var bytes = Encoding.UTF8.GetBytes(request.ToJsonString());
                await _stream.WriteAsync(bytes, limit.Token).ConfigureAwait(false);
                await _stream.FlushAsync(limit.Token).ConfigureAwait(false);
                while (true)
                {
                    // KeePassXC also sends notices (database locked or unlocked) whenever they happen: skip them.
                    var answer = await ReadMessageAsync(limit.Token).ConfigureAwait(false);
                    if (Text(answer["action"]) == action)
                    {
                        return answer;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new KeePassXCException("KeePassXC didn't answer in time.");
            }
            catch (IOException ex)
            {
                throw new KeePassXCException("The connection to KeePassXC was lost.", ex);
            }
        }

        /// <summary>The next JSON object KeePassXC sent. Messages aren't delimited, so read until one is complete.</summary>
        private async Task<JsonObject> ReadMessageAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                if (TakeMessage() is { } message)
                {
                    return message;
                }

                var read = await _stream.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new KeePassXCException("KeePassXC closed the connection.");
                }

                _pending.Write(_buffer, 0, read);
                if (_pending.Length > MaxMessageBytes)
                {
                    throw new KeePassXCException("KeePassXC sent too much data.");
                }
            }
        }

        private JsonObject? TakeMessage()
        {
            if (_pending.Length == 0)
            {
                return null;
            }

            var data = _pending.GetBuffer().AsSpan(0, (int)_pending.Length);
            var reader = new Utf8JsonReader(data, isFinalBlock: false, state: default);
            try
            {
                if (!reader.Read() || !reader.TrySkip())
                {
                    return null;
                }
            }
            catch (JsonException ex)
            {
                throw new KeePassXCException("KeePassXC sent something that isn't JSON.", ex);
            }

            var length = (int)reader.BytesConsumed;
            var node = JsonNode.Parse(data[..length]);
            var rest = data[length..].ToArray();
            _pending.SetLength(0);
            _pending.Write(rest);
            return node as JsonObject ?? throw new KeePassXCException("KeePassXC sent something unexpected.");
        }

        private static void CheckNonce(JsonObject answer, byte[] sent)
        {
            if (Base64(answer["nonce"]) is not { } nonce || !CryptographicOperations.FixedTimeEquals(nonce, NaCl.Increment(sent)))
            {
                throw new KeePassXCException("KeePassXC's answer didn't match the request.");
            }
        }

        private static void ThrowIfError(JsonObject answer)
        {
            if (answer["error"] is null && answer["errorCode"] is null)
            {
                return;
            }

            var code = answer["errorCode"] switch
            {
                JsonValue value when value.TryGetValue<int>(out var number) => number,
                JsonValue value when value.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed) => parsed,
                _ => 0,
            };
            var detail = answer["error"]?.ToString();
            var message = code switch
            {
                DatabaseNotOpened => "The KeePassXC database is locked. Unlock it and try again.",
                ActionDenied => "KeePassXC's request was cancelled or denied.",
                AssociationFailed => "KeePassXC didn't accept the connection. Connect again in Settings → Extensions → Ask AI.",
                _ => string.IsNullOrEmpty(detail) ? $"KeePassXC refused (error {code})." : $"KeePassXC refused: {detail}",
            };
            throw new KeePassXCRefusedException(code, message);
        }

        private static byte[]? Base64(JsonNode? node)
        {
            try
            {
                return Text(node) is { } text ? Convert.FromBase64String(text) : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
