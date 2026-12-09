using System.Runtime.Versioning;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows.Discovery;
using Microsoft.Extensions.Logging;

namespace Keynova.Platform.Windows;

/// <summary>
/// Discovers applications from the per-user and all-users Start Menu plus configured folders,
/// and watches the Start Menu so installs and uninstalls are picked up without polling.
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
        return Task.Run(() => StartMenuScanner.Scan(StartMenuRoots, additionalDirectories, cancellationToken), cancellationToken);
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
            foreach (var root in StartMenuRoots.Where(Directory.Exists))
            {
                try
                {
                    var watcher = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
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
