using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Keynova.Application.Ai;
using Keynova.Application.Settings;
using Keynova.Application.Updates;

namespace Keynova.Infrastructure.Ai;

/// <summary>One event of a server-sent event stream: its type ("event:") and data ("data:" lines joined).</summary>
internal readonly record struct ServerSentEvent(string? Type, string Data);

/// <summary>Reads a text/event-stream response line by line (the subset providers use: event, data, comments).</summary>
internal static class ServerSentEvents
{
    public static async IAsyncEnumerable<ServerSentEvent> ReadAsync(TextReader reader, TimeSpan idleTimeout, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? type = null;
        StringBuilder? data = null;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        while (true)
        {
            idle.CancelAfter(idleTimeout);
            string? line;
            try
            {
                line = await reader.ReadLineAsync(idle.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AiException(AiErrorKind.Failed, $"The answer stopped arriving (nothing for {idleTimeout.TotalSeconds:0} seconds).");
            }
            catch (IOException ex)
            {
                throw new AiException(AiErrorKind.Failed, "The connection was lost while the answer arrived.", ex);
            }

            if (line is null || line.Length == 0)
            {
                if (data is not null)
                {
                    yield return new ServerSentEvent(type, data.ToString());
                }

                type = null;
                data = null;
                if (line is null)
                {
                    yield break;
                }

                continue;
            }

            if (line[0] == ':')
            {
                continue;
            }

            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? string.Empty : line[(colon + 1)..];
            if (value.StartsWith(' '))
            {
                value = value[1..];
            }

            if (field == "event")
            {
                type = value;
            }
            else if (field == "data")
            {
                if (data is null)
                {
                    data = new StringBuilder(value);
                }
                else
                {
                    data.Append('\n').Append(value);
                }
            }
        }
    }
}

/// <summary>
/// Streams answers from OpenAI (Responses API) and Anthropic (Messages API) over plain HTTPS, without their SDKs: one
/// HTTP client, created on the first question, so nothing about AI is loaded until it is used.
/// </summary>
public sealed class AiClient : IAiClient, IDisposable
{
    public static readonly Uri OpenAIEndpoint = new("https://api.openai.com/v1/responses");
    public static readonly Uri AnthropicEndpoint = new("https://api.anthropic.com/v1/messages");
    public const string AnthropicVersion = "2023-06-01";
    public const int MaxOutputTokens = 4096;

    private readonly HttpMessageHandler? _handler;
    private readonly Lock _gate = new();
    private HttpClient? _client;

    public AiClient()
        : this(null)
    {
    }

    public AiClient(HttpMessageHandler? handler) => _handler = handler;

    /// <summary>How long to wait for the provider to start answering, and between pieces of the answer.</summary>
    public static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    private HttpClient Client
    {
        get
        {
            lock (_gate)
            {
                if (_client is null)
                {
                    _client = _handler is null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);

                    // Covers the whole request for HttpClient; the stream has its own idle limit instead.
                    _client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
                    _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Keynova", AppVersion.Parse(AppVersion.Current)?.ToString() ?? "0"));
                }

                return _client;
            }
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(AiRequest request, string apiKey, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var message = request.Provider == AiProvider.Anthropic ? AnthropicRequest(request, apiKey) : OpenAIRequest(request, apiKey);
        HttpResponseMessage response;
        using (var start = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            start.CancelAfter(Timeout);
            try
            {
                response = await Client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, start.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AiException(AiErrorKind.Failed, $"{AiSettings.ProviderName(request.Provider)} didn't answer within {Timeout.TotalSeconds:0} seconds.");
            }
            catch (HttpRequestException ex)
            {
                throw new AiException(AiErrorKind.Failed, $"Couldn't reach {AiSettings.ProviderName(request.Provider)}: {ex.Message}", ex);
            }
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw Refused(request.Provider, response.StatusCode, body);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await foreach (var sse in ServerSentEvents.ReadAsync(reader, Timeout, cancellationToken).ConfigureAwait(false))
            {
                var piece = request.Provider == AiProvider.Anthropic ? AnthropicPiece(sse) : OpenAIPiece(sse);
                if (piece is null)
                {
                    continue;
                }

                if (piece.Value.Done)
                {
                    yield break;
                }

                if (piece.Value.Text.Length > 0)
                {
                    yield return piece.Value.Text;
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _client?.Dispose();
            _client = null;
        }
    }

    internal static HttpRequestMessage OpenAIRequest(AiRequest request, string apiKey)
    {
        var body = Json(writer =>
        {
            writer.WriteString("model", request.Model);
            writer.WriteString("instructions", request.Instructions);
            if (request.Turns.Count == 0)
            {
                writer.WriteString("input", request.Prompt);
            }
            else
            {
                // Earlier exchanges as messages, then the new question (store is false: nothing is kept server-side).
                writer.WriteStartArray("input");
                foreach (var turn in request.Turns)
                {
                    Message(writer, "user", turn.Question);
                    Message(writer, "assistant", turn.Answer);
                }

                Message(writer, "user", request.Prompt);
                writer.WriteEndArray();
            }

            writer.WriteNumber("max_output_tokens", MaxOutputTokens);
            writer.WriteBoolean("stream", true);
            writer.WriteBoolean("store", false);
        });
        var message = new HttpRequestMessage(HttpMethod.Post, OpenAIEndpoint) { Content = body };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return message;
    }

    internal static HttpRequestMessage AnthropicRequest(AiRequest request, string apiKey)
    {
        var body = Json(writer =>
        {
            writer.WriteString("model", request.Model);
            writer.WriteNumber("max_tokens", MaxOutputTokens);
            writer.WriteString("system", request.Instructions);
            writer.WriteStartArray("messages");
            foreach (var turn in request.Turns)
            {
                Message(writer, "user", turn.Question);
                Message(writer, "assistant", turn.Answer);
            }

            Message(writer, "user", request.Prompt);
            writer.WriteEndArray();
            writer.WriteBoolean("stream", true);
        });
        var message = new HttpRequestMessage(HttpMethod.Post, AnthropicEndpoint) { Content = body };
        message.Headers.Add("x-api-key", apiKey);
        message.Headers.Add("anthropic-version", AnthropicVersion);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return message;
    }

    /// <summary>Text of an OpenAI Responses event; Done at the end; null for events without text.</summary>
    internal static (string Text, bool Done)? OpenAIPiece(ServerSentEvent sse)
    {
        if (sse.Data == "[DONE]")
        {
            return (string.Empty, true);
        }

        using var json = Parse(sse.Data);
        var root = json.RootElement;
        var type = sse.Type ?? Property(root, "type");
        switch (type)
        {
            case "response.output_text.delta":
                return (Property(root, "delta") ?? string.Empty, false);
            case "response.completed":
                return (string.Empty, true);
            case "response.incomplete":
                var reason = root.TryGetProperty("response", out var incomplete) && incomplete.TryGetProperty("incomplete_details", out var details)
                    ? Property(details, "reason")
                    : null;
                return reason == "max_output_tokens" ? ("\n\n(The answer was cut off at its maximum length.)", false) : (string.Empty, true);
            case "response.failed":
                throw new AiException(AiErrorKind.Failed, ErrorMessage(root.TryGetProperty("response", out var failed) ? failed : root) ?? "OpenAI couldn't answer.");
            case "error":
                throw new AiException(AiErrorKind.Failed, ErrorMessage(root) ?? "OpenAI couldn't answer.");
            default:
                return null;
        }
    }

    /// <summary>Text of an Anthropic Messages event; Done at the end; null for events without text.</summary>
    internal static (string Text, bool Done)? AnthropicPiece(ServerSentEvent sse)
    {
        using var json = Parse(sse.Data);
        var root = json.RootElement;
        var type = sse.Type ?? Property(root, "type");
        switch (type)
        {
            case "content_block_delta":
                return root.TryGetProperty("delta", out var delta) && Property(delta, "type") == "text_delta" ? (Property(delta, "text") ?? string.Empty, false) : null;
            case "message_delta":
                return root.TryGetProperty("delta", out var messageDelta) && Property(messageDelta, "stop_reason") == "max_tokens"
                    ? ("\n\n(The answer was cut off at its maximum length.)", false)
                    : null;
            case "message_stop":
                return (string.Empty, true);
            case "error":
                var message = ErrorMessage(root) ?? "Anthropic couldn't answer.";
                throw new AiException(Property(root.TryGetProperty("error", out var error) ? error : root, "type") == "overloaded_error" ? AiErrorKind.RateLimited : AiErrorKind.Failed, message);
            default:
                return null;
        }
    }

    /// <summary>A refused request, with the provider's own explanation where it gives one.</summary>
    internal static AiException Refused(AiProvider provider, HttpStatusCode status, string body)
    {
        var name = AiSettings.ProviderName(provider);
        string? detail = null;
        try
        {
            using var json = JsonDocument.Parse(body);
            detail = ErrorMessage(json.RootElement);
        }
        catch (JsonException)
        {
        }

        var suffix = detail is null ? string.Empty : $" ({Shorten(detail)})";
        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AiException(
                AiErrorKind.Unauthorized, $"{name} rejected the API key{suffix}. Check the key in {ApiKeyResolver.SettingsPlace}."),
            HttpStatusCode.TooManyRequests => new AiException(
                AiErrorKind.RateLimited, $"{name} is limiting requests or the account is out of credit{suffix}."),
            HttpStatusCode.NotFound or HttpStatusCode.BadRequest => new AiException(
                AiErrorKind.Failed, $"{name} refused the request{suffix}. Check the model name in {ApiKeyResolver.SettingsPlace}."),
            _ => new AiException(AiErrorKind.Failed, $"{name} answered {(int)status}{suffix}."),
        };
    }

    private static string? ErrorMessage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (root.TryGetProperty("error", out var error))
        {
            return error.ValueKind == JsonValueKind.Object ? Property(error, "message") : error.ValueKind == JsonValueKind.String ? error.GetString() : null;
        }

        return Property(root, "message");
    }

    private static string? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonDocument Parse(string data)
    {
        try
        {
            return JsonDocument.Parse(data);
        }
        catch (JsonException ex)
        {
            throw new AiException(AiErrorKind.Failed, "The answer couldn't be read (the provider sent something unexpected).", ex);
        }
    }

    private static void Message(Utf8JsonWriter writer, string role, string content)
    {
        writer.WriteStartObject();
        writer.WriteString("role", role);
        writer.WriteString("content", content);
        writer.WriteEndObject();
    }

    private static string Shorten(string text) => text.Length <= 300 ? text : string.Concat(text.AsSpan(0, 299), "…");

    private static ByteArrayContent Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        var content = new ByteArrayContent(buffer.WrittenSpan.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return content;
    }
}
