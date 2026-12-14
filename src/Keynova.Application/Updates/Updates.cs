using System.Reflection;
using Keynova.Application.Launcher;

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

public sealed record UpdateInstallResult(bool Succeeded, string Message);

/// <summary>Downloads a published release and hands it to the installer it came with.</summary>
public interface IUpdateInstaller
{
    /// <summary>Whether this copy can replace itself: installed with the setup, a package, the disk image or run as an AppImage.</summary>
    bool CanInstall { get; }

    /// <summary>Downloads and verifies the release, then starts installing it. On success Keynova has to quit so the update can finish.</summary>
    /// <param name="progress">The download in whole percent, reported only when the number changes.</param>
    Task<UpdateInstallResult> InstallAsync(string version, IProgress<int>? progress, CancellationToken cancellationToken);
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

/// <summary>Holds the latest check result and makes sure only one check, and one install, runs at a time.</summary>
public sealed class UpdateService(IUpdateChecker checker, TimeProvider? time = null, IUpdateInstaller? installer = null, IAppLifetime? lifetime = null)
{
    public const string CanNotInstallMessage = "This copy of Keynova can't update itself; download the new version from the release page.";
    public const string NothingToInstallMessage = "There is no update to install.";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private Task<UpdateCheckResult>? _running;
    private int _installing;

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

    /// <summary>Whether "Download and install" can be offered instead of the release page.</summary>
    public bool CanInstall => installer?.CanInstall == true;

    public bool IsInstalling => Volatile.Read(ref _installing) != 0;

    /// <summary>Installs the version the last check found; Keynova quits when the installer has taken over.</summary>
    public async Task<UpdateInstallResult> InstallAsync(IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (installer is null || !installer.CanInstall)
        {
            return new UpdateInstallResult(false, CanNotInstallMessage);
        }

        if (Last is not { Status: UpdateStatus.Available, LatestVersion: { } version })
        {
            return new UpdateInstallResult(false, NothingToInstallMessage);
        }

        if (Interlocked.Exchange(ref _installing, 1) != 0)
        {
            return new UpdateInstallResult(false, "The update is already being installed.");
        }

        try
        {
            UpdateInstallResult result;
            try
            {
                result = await installer.InstallAsync(version, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = new UpdateInstallResult(false, $"Couldn't install the update: {ex.Message}");
            }

            if (result.Succeeded)
            {
                lifetime?.Shutdown();
            }

            return result;
        }
        finally
        {
            Volatile.Write(ref _installing, 0);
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
