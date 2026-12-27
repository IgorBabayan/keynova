using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Application.Translation;

/// <summary>What to translate. Languages are the translation service's codes ("uk", "zh-CN").</summary>
/// <param name="From">The text's language, or null to let the service detect it.</param>
public readonly record struct TranslationRequest(string Text, string? From, string To);

/// <param name="From">The code of the language the text was in: the one asked for, or the one detected.</param>
public sealed record Translation(string Text, string From);

/// <summary>Where a request stands: translated, failed, or (both null) on its way.</summary>
public readonly record struct TranslationState(Translation? Result, string? Error);

public interface ITranslationSource
{
    string Name { get; }

    /// <summary>The service's own page for a request, to continue in the browser.</summary>
    Uri PageFor(TranslationRequest request);

    /// <summary>Translates the text. Throws when it can't be had.</summary>
    Task<Translation> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Translations for the search box. Typing never waits for the network: a request is sent once the text has stayed the
/// same for <see cref="TypingPause"/>, typing on cancels it, and <see cref="Changed"/> tells the launcher when the
/// answer is there. The last few translations are kept in memory, so going back to one sends nothing.
/// </summary>
public sealed class Translator(ITranslationSource source, TimeProvider? time = null, ILogger<Translator>? logger = null)
{
    /// <summary>Long enough that a language's name is sent once, not letter by letter.</summary>
    public static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(400);

    public const int CacheSize = 32;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<Translator>.Instance;
    private readonly Lock _gate = new();
    private readonly Dictionary<TranslationRequest, Translation> _cache = [];
    private readonly Queue<TranslationRequest> _cacheOrder = [];

    /// <summary>The request last asked for and not in the cache: on its way, or failed when <see cref="_error"/> is set.</summary>
    private TranslationRequest _request;
    private CancellationTokenSource? _running;
    private string? _error;
    private volatile bool _hasRequest;

    /// <summary>Raised on a background thread when the state of the current request changes.</summary>
    public event EventHandler? Changed;

    public string SourceName => source.Name;

    public Uri PageFor(TranslationRequest request) => source.PageFor(request);

    /// <summary>The translation if it is known; otherwise puts it on its way in place of any earlier request. Returns at once.</summary>
    public TranslationState Get(TranslationRequest request)
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(request, out var known))
            {
                Clear();
                return new TranslationState(known, null);
            }

            if (_hasRequest && _request == request)
            {
                return new TranslationState(null, _error);
            }

            Start(request, TypingPause);
            return default;
        }
    }

    /// <summary>Sends the failed request again, now.</summary>
    public void Retry()
    {
        lock (_gate)
        {
            if (!_hasRequest || _error is null)
            {
                return;
            }

            Start(_request, TimeSpan.Zero);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The search text is no translation any more. Called on every keystroke, so it costs one read when there is nothing to cancel.</summary>
    public void Cancel()
    {
        if (!_hasRequest)
        {
            return;
        }

        lock (_gate)
        {
            Clear();
        }
    }

    private void Clear()
    {
        _running?.Cancel();
        _running = null;
        _error = null;
        _request = default;
        _hasRequest = false;
    }

    private void Start(TranslationRequest request, TimeSpan delay)
    {
        Clear();
        var running = new CancellationTokenSource();
        _request = request;
        _running = running;
        _hasRequest = true;
        _ = Task.Run(() => RunAsync(request, delay, running));
    }

    private async Task RunAsync(TranslationRequest request, TimeSpan delay, CancellationTokenSource running)
    {
        Translation? result = null;
        string? error = null;
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, _time, running.Token).ConfigureAwait(false);
            }

            result = await source.TranslateAsync(request, running.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Never the text itself: it is the user's.
            _logger.LogWarning(ex, "Couldn't translate with {Source}", source.Name);
            error = Describe(ex);
        }

        lock (_gate)
        {
            if (result is not null && _cache.TryAdd(request, result))
            {
                _cacheOrder.Enqueue(request);
                if (_cacheOrder.Count > CacheSize)
                {
                    _cache.Remove(_cacheOrder.Dequeue());
                }
            }

            if (!ReferenceEquals(_running, running))
            {
                return;
            }

            _running = null;
            _error = error;
            _hasRequest = error is not null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private string Describe(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => $"{source.Name} is refusing requests for now. Try again later, or open it in the browser.",
        HttpRequestException { StatusCode: { } status } => $"The translation service answered {(int)status}.",
        HttpRequestException => "Keynova couldn't reach the translation service. Check the internet connection.",
        OperationCanceledException or TimeoutException => "The translation service took too long to answer.",
        _ => "The translation couldn't be read.",
    };
}
