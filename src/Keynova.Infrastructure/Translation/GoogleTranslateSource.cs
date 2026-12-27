using System.Net.Http.Headers;
using System.Text.Json;
using Keynova.Application.Translation;
using Keynova.Application.Updates;

namespace Keynova.Infrastructure.Translation;

/// <summary>
/// Google Translate's web endpoint for its Chrome extension: no account or key, but no promises either. Google decides by
/// the <c>client</c> name who is served: since September 2026 "gtx", which most programs used, gets 429 on the first
/// request. One GET request per translation, never repeated under another name; nothing is saved.
/// </summary>
public sealed class GoogleTranslateSource(HttpMessageHandler? handler = null) : ITranslationSource, IDisposable
{
    private const string Endpoint = "https://translate.googleapis.com/translate_a/t?client=dict-chrome-ex";
    private const string Detect = "auto";

    /// <summary>Answers bigger than this are not translations of a search text.</summary>
    internal const int MaxResponseBytes = 256 * 1024;

    private readonly Lock _gate = new();
    private HttpClient? _client;

    public string Name => "Google Translate";

    /// <summary>Created on the first translation, so the networking stack isn't loaded for people who never translate.</summary>
    private HttpClient Client
    {
        get
        {
            lock (_gate)
            {
                if (_client is null)
                {
                    _client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
                    _client.Timeout = TimeSpan.FromSeconds(10);
                    _client.MaxResponseContentBufferSize = MaxResponseBytes;
                    _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Keynova", AppVersion.Parse(AppVersion.Current)?.ToString() ?? "0"));
                }

                return _client;
            }
        }
    }

    public Uri PageFor(TranslationRequest request) =>
        new($"https://translate.google.com/?sl={request.From ?? Detect}&tl={request.To}&text={Uri.EscapeDataString(request.Text)}&op=translate");

    public async Task<Application.Translation.Translation> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken)
    {
        var url = $"{Endpoint}&sl={request.From ?? Detect}&tl={request.To}&q={Uri.EscapeDataString(request.Text)}";
        using var response = await Client.GetAsync(new Uri(url), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Google Translate answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        var (text, detected) = Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        return new Application.Translation.Translation(text, request.From ?? detected ?? Detect);
    }

    /// <summary>Reads <c>[["translated","detected language"]]</c>, or <c>["translated"]</c> when the request named the language.</summary>
    /// <exception cref="FormatException">The text is not a translation.</exception>
    public static (string Text, string? Detected) Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            using var document = JsonDocument.ParseValue(ref reader);
            var answer = document.RootElement;
            if (IsFilledArray(answer) && answer[0].ValueKind == JsonValueKind.Array)
            {
                answer = answer[0];
            }

            if (!IsFilledArray(answer) || answer[0].ValueKind != JsonValueKind.String)
            {
                throw new FormatException("Not a translation.");
            }

            var translated = answer[0].GetString()!.Trim();
            if (translated.Length == 0)
            {
                throw new FormatException("The translation is empty.");
            }

            var detected = answer.GetArrayLength() > 1 && answer[1].ValueKind == JsonValueKind.String ? answer[1].GetString() : null;
            return (translated, string.IsNullOrEmpty(detected) ? null : detected);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new FormatException("The translation couldn't be read.", ex);
        }
    }

    private static bool IsFilledArray(JsonElement element) => element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0;

    public void Dispose()
    {
        lock (_gate)
        {
            _client?.Dispose();
            _client = null;
        }
    }
}
