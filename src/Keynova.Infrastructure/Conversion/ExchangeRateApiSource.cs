using System.Collections.Frozen;
using System.Net.Http.Headers;
using System.Text.Json;
using Keynova.Application.Conversion;
using Keynova.Application.Updates;

namespace Keynova.Infrastructure.Conversion;

/// <summary>
/// Daily exchange rates from ExchangeRate-API's open endpoint (no account or key; about 160 currencies, updated once a
/// day; the service asks to be credited where its rates are shown). One anonymous GET request, made only when a
/// currency conversion is typed and the saved rates are out of date; the answer is saved as received.
/// </summary>
public sealed class ExchangeRateApiSource : IExchangeRateSource, IDisposable
{
    public const string LatestUrl = "https://open.er-api.com/v6/latest/USD";
    public const string SavedFileName = "exchange-rates.json";

    /// <summary>Answers bigger than this are not exchange rates.</summary>
    internal const int MaxResponseBytes = 256 * 1024;

    private readonly string _savedFile;
    private readonly HttpMessageHandler? _handler;
    private readonly Lock _gate = new();
    private HttpClient? _client;

    public ExchangeRateApiSource(AppPaths paths)
        : this(Path.Combine(paths.DataDirectory, SavedFileName))
    {
    }

    public ExchangeRateApiSource(string savedFile, HttpMessageHandler? handler = null)
    {
        _savedFile = savedFile;
        _handler = handler;
    }

    public string Name => "ExchangeRate-API";

    public Uri Website { get; } = new("https://www.exchangerate-api.com");

    /// <summary>Created on the first download, so the networking stack isn't loaded for people who never convert currency.</summary>
    private HttpClient Client
    {
        get
        {
            lock (_gate)
            {
                if (_client is null)
                {
                    _client = _handler is null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);
                    _client.Timeout = TimeSpan.FromSeconds(15);
                    _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Keynova", AppVersion.Parse(AppVersion.Current)?.ToString() ?? "0"));
                }

                return _client;
            }
        }
    }

    public async Task<ExchangeRateTable?> LoadSavedAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_savedFile))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(_savedFile, cancellationToken).ConfigureAwait(false);
        return Parse(bytes);
    }

    public async Task<ExchangeRateTable> DownloadAsync(CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync(LatestUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"ExchangeRate-API answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        if (response.Content.Headers.ContentLength > MaxResponseBytes)
        {
            throw new FormatException("The exchange rates answer is too large.");
        }

        var bytes = await ReadLimitedAsync(response.Content, cancellationToken).ConfigureAwait(false);
        var table = Parse(bytes);
        try
        {
            await SaveAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The rates are still good for this run; only the next start downloads again.
        }

        return table;
    }

    /// <summary>
    /// Reads ExchangeRate-API's JSON (<c>result</c>, <c>base_code</c>, <c>time_last_update_unix</c>,
    /// <c>time_next_update_unix</c>, <c>rates</c>). Only three-letter codes with positive finite rates are kept.
    /// </summary>
    /// <exception cref="FormatException">The text is not a successful rates answer.</exception>
    public static ExchangeRateTable Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.String || result.GetString() != "success"
                || !root.TryGetProperty("base_code", out var baseElement) || baseElement.GetString() is not { } baseCode || !IsCode(baseCode)
                || !root.TryGetProperty("time_last_update_unix", out var updated) || !updated.TryGetInt64(out var updatedUnix)
                || !root.TryGetProperty("rates", out var ratesElement) || ratesElement.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("Not a successful exchange rates answer.");
            }

            var rates = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var property in ratesElement.EnumerateObject())
            {
                if (IsCode(property.Name) && property.Value.ValueKind == JsonValueKind.Number
                    && property.Value.TryGetDouble(out var rate) && double.IsFinite(rate) && rate > 0)
                {
                    rates[property.Name] = rate;
                }
            }

            if (!rates.ContainsKey(baseCode) || rates.Count < 2)
            {
                throw new FormatException("The exchange rates answer has no usable rates.");
            }

            DateTimeOffset? next = root.TryGetProperty("time_next_update_unix", out var nextElement) && nextElement.TryGetInt64(out var nextUnix) && nextUnix > updatedUnix
                ? DateTimeOffset.FromUnixTimeSeconds(nextUnix)
                : null;
            return new ExchangeRateTable(baseCode, DateTimeOffset.FromUnixTimeSeconds(updatedUnix), next, rates.ToFrozenDictionary(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            throw new FormatException("The exchange rates answer couldn't be read.", ex);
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

    private static bool IsCode(string code) => code.Length == 3 && char.IsAsciiLetterUpper(code[0]) && char.IsAsciiLetterUpper(code[1]) && char.IsAsciiLetterUpper(code[2]);

    private static async Task<byte[]> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw new FormatException("The exchange rates answer is too large.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Written next to the old file and moved over it, so a crash never leaves half a file.</summary>
    private async Task SaveAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_savedFile);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = _savedFile + ".tmp";
        await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, _savedFile, overwrite: true);
    }
}
