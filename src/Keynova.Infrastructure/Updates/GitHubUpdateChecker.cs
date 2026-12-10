using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Keynova.Application.Settings;
using Keynova.Application.Updates;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Infrastructure.Updates;

/// <summary>
/// Asks GitHub for the latest published release of Keynova. One anonymous GET request; nothing about the user
/// or the computer is sent beyond what any HTTPS request carries.
/// </summary>
public sealed class GitHubUpdateChecker : IUpdateChecker, IDisposable
{
    public const string LatestReleaseUrl = "https://api.github.com/repos/IgorBabayan/keynova/releases/latest";
    public const string ReleasesPage = "https://github.com/IgorBabayan/keynova/releases";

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
                    _client = _handler is null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);
                    _client.Timeout = TimeSpan.FromSeconds(15);
                    _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Keynova", AppVersion.Parse(_currentVersion)?.ToString() ?? "0"));
                    _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                }

                return _client;
            }
        }
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync(LatestReleaseUrl, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new UpdateCheckResult(UpdateStatus.NoReleases, "No releases have been published yet.", DownloadPage: new Uri(ReleasesPage));
        }

        if (!response.IsSuccessStatusCode)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, $"Couldn't check for updates (GitHub answered {(int)response.StatusCode}).");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = json.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        var latest = AppVersion.Parse(tag);
        var current = AppVersion.Parse(_currentVersion);
        if (latest is null || current is null)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, $"Couldn't read the version of the latest release (\"{tag}\").");
        }

        var page = root.TryGetProperty("html_url", out var urlElement) && Uri.TryCreate(urlElement.GetString(), UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
            ? url
            : new Uri(ReleasesPage);
        return latest > current
            ? new UpdateCheckResult(UpdateStatus.Available, $"Keynova {latest} is available (you have {current}).", latest.ToString(), page)
            : new UpdateCheckResult(UpdateStatus.UpToDate, $"Keynova {current} is the latest version.", latest.ToString(), page);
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
