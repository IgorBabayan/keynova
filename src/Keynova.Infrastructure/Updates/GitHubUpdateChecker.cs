using System.Net;
using System.Net.Http.Headers;
using Keynova.Application.Settings;
using Keynova.Application.Updates;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Infrastructure.Updates;

/// <summary>
/// Finds the latest published release of Keynova from the github.com/IgorBabayan/keynova/releases/latest redirect.
/// One anonymous HEAD request; nothing about the user or the computer is sent beyond what any HTTPS request carries.
/// Unlike api.github.com, that page has no 60 requests/hour limit for anonymous callers, and the redirect already
/// names the tag and its release page, so no API call is needed at all.
/// </summary>
public sealed class GitHubUpdateChecker : IUpdateChecker, IDisposable
{
    public const string LatestReleaseUrl = "https://github.com/IgorBabayan/keynova/releases/latest";
    public const string ReleasesPage = "https://github.com/IgorBabayan/keynova/releases";
    public const string RateLimitedMessage = "GitHub's request limit was reached, please try again later.";

    private const string ReleaseTagPathMarker = "/releases/tag/";

    private readonly HttpMessageHandler? _handler;
    private readonly string _currentVersion;
    private readonly Lock _gate = new();
    private HttpClient? _client;

    public GitHubUpdateChecker()
        : this(null, null)
    {
    }

    public GitHubUpdateChecker(HttpMessageHandler? handler, string? currentVersion)
    {
        _handler = handler;
        _currentVersion = currentVersion ?? AppVersion.Current;
    }

    /// <summary>Created on the first check, so the networking stack isn't loaded unless updates are checked.</summary>
    private HttpClient Client
    {
        get
        {
            lock (_gate)
            {
                if (_client is null)
                {
                    // Redirects are read, not followed: the Location header is the answer
                    _client = _handler is null
                        ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
                        : new HttpClient(_handler, disposeHandler: false);
                    _client.Timeout = TimeSpan.FromSeconds(15);
                    _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Keynova", AppVersion.Parse(_currentVersion)?.ToString() ?? "0"));
                }

                return _client;
            }
        }
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, LatestReleaseUrl);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, RateLimitedMessage);
        }

        var status = (int)response.StatusCode;
        var redirected = status is >= 300 and < 400;
        if (!redirected && !response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, $"Couldn't check for updates (GitHub answered {status}).");
        }

        // Without a published release /releases/latest doesn't redirect to a tag (404, or the plain /releases page)
        var tag = redirected ? ParseReleaseTag(response.Headers.Location) : null;
        if (tag is null)
        {
            return new UpdateCheckResult(UpdateStatus.NoReleases, "No releases have been published yet.", DownloadPage: new Uri(ReleasesPage));
        }

        var latest = AppVersion.Parse(tag);
        var current = AppVersion.Parse(_currentVersion);
        if (latest is null || current is null)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, $"Couldn't read the version of the latest release (\"{tag}\").");
        }

        var page = new Uri($"{ReleasesPage}/tag/{Uri.EscapeDataString(tag)}");
        return latest > current
            ? new UpdateCheckResult(UpdateStatus.Available, $"Keynova {latest} is available (you have {current}).", latest.ToString(), page)
            : new UpdateCheckResult(UpdateStatus.UpToDate, $"Keynova {current} is the latest version.", latest.ToString(), page);
    }

    /// <summary>"https://github.com/o/r/releases/tag/v1.2.3" → "v1.2.3"; anything else (e.g. ".../releases") → null.</summary>
    internal static string? ParseReleaseTag(Uri? location)
    {
        if (location is null)
        {
            return null;
        }

        var path = location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
        var index = path.LastIndexOf(ReleaseTagPathMarker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        var tag = Uri.UnescapeDataString(path[(index + ReleaseTagPathMarker.Length)..].TrimEnd('/'));
        return tag.Length == 0 || tag.Contains('/') ? null : tag;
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

/// <summary>When automatic checks are on: one check shortly after start, then at most once a day.</summary>
public sealed class UpdateScheduler(UpdateService updates, ISettingsService settings, TimeProvider? time = null, ILogger<UpdateScheduler>? logger = null) : BackgroundService
{
    public static TimeSpan FirstCheckDelay { get; set; } = TimeSpan.FromSeconds(30);

    public static TimeSpan Interval { get; } = TimeSpan.FromDays(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<UpdateScheduler>.Instance;

    /// <summary>Checks if automatic checks are on and the last one is a day old (or there was none).</summary>
    public async Task<bool> TickAsync(CancellationToken cancellationToken)
    {
        if (!settings.Current.Updates.CheckAutomatically)
        {
            return false;
        }

        if (updates.Last is { } last && _time.GetUtcNow() - last.CheckedAt < Interval)
        {
            return false;
        }

        var result = await updates.CheckNowAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Update check: {Status}", result.Status);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstCheckDelay, _time, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                await TickAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromHours(1), _time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
