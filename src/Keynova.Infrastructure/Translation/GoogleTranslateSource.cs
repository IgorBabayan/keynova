using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Keynova.Application.Translation;
using Keynova.Application.Updates;

namespace Keynova.Infrastructure.Translation;

/// <summary>
/// Google Translate's public web endpoint, the one browser extensions use: no account or key, but no promises either, and
/// too many requests are refused for a while (429). One GET request per translation; nothing is saved.
/// </summary>
public sealed class GoogleTranslateSource(HttpMessageHandler? handler = null) : ITranslationSource, IDisposable
{
    private const string Endpoint = "https://translate.googleapis.com/translate_a/single?client=gtx&dt=t";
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

    /// <summary>
    /// Reads <c>[[["translated","original",…],…],null,"detected language",…]</c>: the text comes in pieces, about one per
    /// sentence, that already hold the spaces between them.
    /// </summary>
    /// <exception cref="FormatException">The text is not a translation.</exception>
    public static (string Text, string? Detected) Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 || root[0].ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("Not a translation.");
            }

            var text = new StringBuilder();
            foreach (var piece in root[0].EnumerateArray())
            {
                // Pieces without a translation carry other things, such as the pronunciation.
                if (piece.ValueKind == JsonValueKind.Array && piece.GetArrayLength() > 0 && piece[0].ValueKind == JsonValueKind.String)
                {
                    text.Append(piece[0].GetString());
                }
            }

            var translated = text.ToString().Trim();
            if (translated.Length == 0)
            {
                throw new FormatException("The translation is empty.");
            }

            var detected = root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String ? root[2].GetString() : null;
            return (translated, string.IsNullOrEmpty(detected) ? null : detected);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new FormatException("The translation couldn't be read.", ex);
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
}
