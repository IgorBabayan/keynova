using System.Reflection;

namespace Keynova.Application.Updates;

public enum UpdateStatus
{
    UpToDate,
    Available,
    NoReleases,
    Failed,
}

public sealed record UpdateCheckResult(UpdateStatus Status, string Message, string? LatestVersion = null, Uri? DownloadPage = null)
{
    public DateTimeOffset CheckedAt { get; init; }
}

/// <summary>Looks up the newest published release. Called only when the user asks or turned automatic checks on.</summary>
public interface IUpdateChecker
{
    Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken);
}

public static class AppVersion
{
    /// <summary>This build's version without the source revision ("0.1.0+abc" → "0.1.0").</summary>
    public static string Current { get; } =
        (Assembly.GetEntryAssembly() ?? typeof(AppVersion).Assembly)
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>Parses "v1.2.3", "1.2" or "1.2.3-beta.1" (the pre-release part is ignored); null for anything else.</summary>
    public static Version? Parse(string? text)
    {
        var trimmed = text?.Trim().TrimStart('v', 'V');
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var end = trimmed.IndexOfAny(['-', '+', ' ']);
        if (end >= 0)
        {
            trimmed = trimmed[..end];
        }

        return Version.TryParse(trimmed, out var version) ? new Version(version.Major, version.Minor, Math.Max(0, version.Build)) : null;
    }
}

/// <summary>Holds the latest check result and makes sure only one check runs at a time.</summary>
public sealed class UpdateService(IUpdateChecker checker, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private Task<UpdateCheckResult>? _running;

    public event EventHandler<UpdateCheckResult>? Changed;

    public UpdateCheckResult? Last { get; private set; }

    public bool IsChecking
    {
        get
        {
            lock (_gate)
            {
                return _running is not null;
            }
        }
    }

    public Task<UpdateCheckResult> CheckNowAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return _running ??= RunAsync(cancellationToken);
        }
    }

    private async Task<UpdateCheckResult> RunAsync(CancellationToken cancellationToken)
    {
        UpdateCheckResult result;
        try
        {
            result = await checker.CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new UpdateCheckResult(UpdateStatus.Failed, $"Couldn't check for updates: {ex.Message}");
        }
        finally
        {
            lock (_gate)
            {
                _running = null;
            }
        }

        result = result with { CheckedAt = _time.GetUtcNow() };
        Last = result;
        Changed?.Invoke(this, result);
        return result;
    }
}
