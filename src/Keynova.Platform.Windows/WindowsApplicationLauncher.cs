using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.Logging;

namespace Keynova.Platform.Windows;

/// <summary>
/// Starts applications with ShellExecute, which honours shortcuts, app associations and UAC.
/// Paths and arguments are passed separately; nothing goes through a command interpreter.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsApplicationLauncher(ILogger<WindowsApplicationLauncher> logger) : IApplicationLauncher
{
    private static readonly HashSet<string> ElevatableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".msc",
    };

    public bool CanElevate(AppEntry entry)
    {
        if (IsPackaged(entry))
        {
            // Packaged apps run in their own container and are never started as administrator.
            return false;
        }

        var launchExtension = Path.GetExtension(entry.LaunchTarget);
        if (launchExtension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            // Advertised (MSI) shortcuts have no readable target but run as normal executables.
            return entry.ExecutablePath is null || ElevatableExtensions.Contains(Path.GetExtension(entry.ExecutablePath));
        }

        return ElevatableExtensions.Contains(launchExtension);
    }

    public bool CanRevealLocation(AppEntry entry) => Path.IsPathFullyQualified(entry.ExecutablePath ?? entry.LaunchTarget);

    public Task<LaunchResult> LaunchAsync(AppEntry entry, bool elevated, CancellationToken cancellationToken)
    {
        if (elevated && !CanElevate(entry))
        {
            return Task.FromResult(LaunchResult.Failed($"{entry.DisplayName} cannot be started as administrator."));
        }

        var startInfo = new ProcessStartInfo(entry.LaunchTarget)
        {
            UseShellExecute = true,
            Verb = elevated ? "runas" : string.Empty,
        };

        if (!string.IsNullOrEmpty(entry.Arguments) && !IsPackaged(entry))
        {
            startInfo.Arguments = entry.Arguments;
        }

        if (!string.IsNullOrEmpty(entry.WorkingDirectory) && Directory.Exists(entry.WorkingDirectory))
        {
            startInfo.WorkingDirectory = entry.WorkingDirectory;
        }

        // ShellExecute can block (UAC prompt, slow network shares): keep it off the UI thread.
        return Task.Run(() => Start(startInfo, entry.DisplayName), cancellationToken);
    }

    private static bool IsPackaged(AppEntry entry) =>
        entry.Source == ApplicationSource.Store && entry.LaunchTarget.StartsWith(Discovery.PackagedApps.LaunchPrefix, StringComparison.OrdinalIgnoreCase);

    public Task<LaunchResult> RevealLocationAsync(AppEntry entry, CancellationToken cancellationToken)
    {
        var path = entry.ExecutablePath is { } executable && File.Exists(executable) ? executable : entry.LaunchTarget;
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return Task.FromResult(LaunchResult.Failed($"{path} no longer exists."));
        }

        // Windows paths cannot contain quotes, so quoting the path is safe.
        var startInfo = new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true };
        return Task.Run(() => Start(startInfo, "File Explorer"), cancellationToken);
    }

    private LaunchResult Start(ProcessStartInfo startInfo, string displayName)
    {
        try
        {
            using var process = Process.Start(startInfo);
            return LaunchResult.Success;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == NativeMethods.ERROR_CANCELLED)
        {
            logger.LogInformation("Elevation was cancelled for {App}", displayName);
            return LaunchResult.Cancelled;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            logger.LogWarning(ex, "Failed to launch {App}", displayName);
            return LaunchResult.Failed($"Couldn't open {displayName}: {ex.Message}");
        }
    }
}
