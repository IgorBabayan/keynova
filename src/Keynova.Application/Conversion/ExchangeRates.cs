using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Application.Conversion;

/// <summary>Exchange rates against one base currency: 1 <see cref="BaseCurrency"/> buys <c>Rates[code]</c> of each currency.</summary>
/// <param name="NextUpdateAt">When the source publishes new rates, if it says.</param>
public sealed record ExchangeRateTable(string BaseCurrency, DateTimeOffset UpdatedAt, DateTimeOffset? NextUpdateAt, FrozenDictionary<string, double> Rates)
{
    /// <summary>How long rates are used when the source doesn't say when it updates.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);

    public bool Contains(string code) => Rates.ContainsKey(code);

    /// <summary>Converts through the base currency; false when either currency is missing.</summary>
    public bool TryConvert(double amount, string from, string to, out double result)
    {
        result = 0;
        if (!Rates.TryGetValue(from, out var fromRate) || !Rates.TryGetValue(to, out var toRate))
        {
            return false;
        }

        result = amount / fromRate * toRate;
        return double.IsFinite(result);
    }

    /// <summary>Newer rates should be available by now.</summary>
    public bool IsStale(DateTimeOffset now) => now >= (NextUpdateAt ?? UpdatedAt + DefaultLifetime);
}

/// <summary>Where exchange rates come from, and where the last ones are kept between runs.</summary>
public interface IExchangeRateSource
{
    /// <summary>Shown with the rates, as the source asks to be credited.</summary>
    string Name { get; }

    Uri Website { get; }

    /// <summary>The rates saved by the last download, or null.</summary>
    Task<ExchangeRateTable?> LoadSavedAsync(CancellationToken cancellationToken);

    /// <summary>Downloads the current rates and saves them for next time. Throws when they can't be had.</summary>
    Task<ExchangeRateTable> DownloadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Exchange rates for the currency converter. Nothing is read or downloaded until a currency conversion is typed;
/// then the saved rates are used at once and replaced in the background once the source has newer ones. Typing
/// never waits for the network: <see cref="Changed"/> tells the launcher to show the answer when it arrives.
/// </summary>
public sealed class ExchangeRates(IExchangeRateSource source, TimeProvider? time = null, ILogger<ExchangeRates>? logger = null)
{
    /// <summary>After a failed download, the next automatic attempt waits this long (Try Again doesn't).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(15);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<ExchangeRates>.Instance;
    private readonly Lock _gate = new();
    private ExchangeRateTable? _current;
    private Task _work = Task.CompletedTask;
    private bool _loading;
    private bool _savedLoaded;
    private DateTimeOffset? _failedAt;
    private string? _error;

    /// <summary>Raised on a background thread when <see cref="Current"/>, <see cref="IsLoading"/> or <see cref="Error"/> changes.</summary>
    public event EventHandler? Changed;

    public string SourceName => source.Name;

    public Uri SourceWebsite => source.Website;

    public ExchangeRateTable? Current => Volatile.Read(ref _current);

    public bool IsLoading
    {
        get
        {
            lock (_gate)
            {
                return _loading;
            }
        }
    }

    /// <summary>Why the last download failed, until one succeeds.</summary>
    public string? Error => Volatile.Read(ref _error);

    /// <summary>
    /// Makes sure rates are on their way: loads the saved ones the first time and downloads when they are missing or
    /// stale. Returns at once; safe to call on every keystroke.
    /// </summary>
    /// <param name="retryNow">Download now even if one failed a moment ago (the user asked to try again).</param>
    public void EnsureCurrent(bool retryNow = false)
    {
        // No event here: the caller is answering the search text right now and reads IsLoading itself.
        lock (_gate)
        {
            if (_loading)
            {
                return;
            }

            if (!_savedLoaded)
            {
                _savedLoaded = true;
                _loading = true;
                _work = Task.Run(() => LoadAsync(useSaved: true));
                return;
            }

            var now = _time.GetUtcNow();
            var needed = _current is null || _current.IsStale(now);
            var mayTry = retryNow || _failedAt is not { } failed || now - failed >= RetryAfter;
            if (needed && mayTry)
            {
                _loading = true;
                _work = Task.Run(() => LoadAsync(useSaved: false));
            }
        }
    }

    /// <summary>Completes when the current load or download has finished (for tests and shutdown).</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate)
        {
            return _work;
        }
    }

    private async Task LoadAsync(bool useSaved)
    {
        if (useSaved)
        {
            try
            {
                if (await source.LoadSavedAsync(CancellationToken.None).ConfigureAwait(false) is { } saved)
                {
                    Volatile.Write(ref _current, saved);
                    Changed?.Invoke(this, EventArgs.Empty);
                    if (!saved.IsStale(_time.GetUtcNow()))
                    {
                        Finish();
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                // A damaged file only costs a download.
                _logger.LogDebug(ex, "Couldn't read the saved exchange rates");
            }
        }

        try
        {
            var table = await source.DownloadAsync(CancellationToken.None).ConfigureAwait(false);
            Volatile.Write(ref _current, table);
            Volatile.Write(ref _error, null);
            lock (_gate)
            {
                _failedAt = null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't download exchange rates from {Source}", source.Name);
            Volatile.Write(ref _error, Describe(ex));
            lock (_gate)
            {
                _failedAt = _time.GetUtcNow();
            }
        }

        Finish();
    }

    /// <summary>Ends the load before telling listeners, so they see <see cref="IsLoading"/> false.</summary>
    private void Finish()
    {
        lock (_gate)
        {
            _loading = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string Describe(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } status } => $"The rates service answered {(int)status}.",
        HttpRequestException => "Keynova couldn't reach the rates service. Check the internet connection.",
        TaskCanceledException or TimeoutException => "The rates service took too long to answer.",
        _ => "The rates couldn't be read.",
    };
}
