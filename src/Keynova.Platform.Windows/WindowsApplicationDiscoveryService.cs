using System.Runtime.Versioning;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows.Discovery;
using Microsoft.Extensions.Logging;

namespace Keynova.Platform.Windows;

/// <summary>
/// Discovers applications from the per-user and all-users Start Menu, configured folders and the shell's
/// Applications folder (Microsoft Store and other packaged apps). Watches the Start Menu and the per-user
/// package folders so installs and uninstalls are picked up without polling.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsApplicationDiscoveryService : IApplicationDiscoveryService, IDisposable
{
    private static readonly TimeSpan ChangeDebounce = TimeSpan.FromSeconds(2);

    private readonly ILogger<WindowsApplicationDiscoveryService> _logger;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer _debounce;
    private readonly Lock _gate = new();
    private bool _watching;

    public WindowsApplicationDiscoveryService(ILogger<WindowsApplicationDiscoveryService> logger)
    {
        _logger = logger;
        _debounce = new Timer(_ => ApplicationsChanged?.Invoke(this, EventArgs.Empty));
    }

    public event EventHandler? ApplicationsChanged;

    public static IReadOnlyList<string> StartMenuRoots =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
    ];

    public Task<IReadOnlyList<AppEntry>> DiscoverAsync(IReadOnlyList<string> additionalDirectories, CancellationToken cancellationToken)
    {
        EnsureWatching();
        return DiscoverCoreAsync(additionalDirectories, cancellationToken);
    }

    /// <summary>One folder per installed package for the current user.</summary>
    public static string PackagesFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");

    private async Task<IReadOnlyList<AppEntry>> DiscoverCoreAsync(IReadOnlyList<string> additionalDirectories, CancellationToken cancellationToken)
    {
        // Both scans run at the same time; a failing Store scan never hides the Start Menu apps.
        var packaged = PackagedAppScanner.ScanAsync(_logger, cancellationToken);
        var startMenu = await Task.Run(() => StartMenuScanner.Scan(StartMenuRoots, additionalDirectories, cancellationToken, Native.ShellNative.LoadIndirectString), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<AppEntry> store;
        try
        {
            store = await packaged.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Listing Microsoft Store apps took too long; they are left out this time");
            store = [];
        }

        return PackagedApps.Merge(startMenu, store);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var watcher in _watchers)
            {
                watcher.Dispose();
            }

            _watchers.Clear();
        }

        _debounce.Dispose();
    }

    private void EnsureWatching()
    {
        lock (_gate)
        {
            if (_watching)
            {
                return;
            }

            _watching = true;
            foreach (var (root, recursive) in StartMenuRoots.Select(r => (r, true)).Append((PackagesFolder, false)).Where(r => Directory.Exists(r.Item1)))
            {
                try
                {
                    var watcher = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = recursive,
                        NotifyFilter = recursive ? NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite : NotifyFilters.DirectoryName,
                    };
                    watcher.Created += OnChanged;
                    watcher.Deleted += OnChanged;
                    watcher.Renamed += OnChanged;
                    watcher.Changed += OnChanged;
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Cannot watch {Folder} for application changes", root);
                }
            }
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => _debounce.Change(ChangeDebounce, Timeout.InfiniteTimeSpan);
}
