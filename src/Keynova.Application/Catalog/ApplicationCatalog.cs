using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Domain.Applications;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;

namespace Keynova.Application.Catalog;

/// <summary>
/// Owns the discovered applications and the in-memory search index built from them and the commands.
/// The index is swapped atomically, so searches never block on (re)indexing.
/// </summary>
public sealed class ApplicationCatalog : IDisposable
{
    public const string ApplicationIdPrefix = "app:";
    public const string CommandIdPrefix = "cmd:";

    private readonly IApplicationDiscoveryService _discovery;
    private readonly ICommandRegistry _commands;
    private readonly ISettingsService _settings;
    private readonly ILogger<ApplicationCatalog> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private IReadOnlyList<AppEntry> _applications = [];
    private Dictionary<string, SearchItem> _itemsById = new(StringComparer.Ordinal);
    private Dictionary<string, AppEntry> _applicationsById = new(StringComparer.Ordinal);
    private volatile SearchIndex _index = SearchIndex.Empty;
    private readonly TaskCompletionSource _firstIndex = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _refreshing;
    private bool _hasIndexedOnce;

    public ApplicationCatalog(
        IApplicationDiscoveryService discovery,
        ICommandRegistry commands,
        ISettingsService settings,
        CatalogRefresher refresher,
        ILogger<ApplicationCatalog> logger)
    {
        _discovery = discovery;
        _commands = commands;
        _settings = settings;
        _logger = logger;
        _discovery.ApplicationsChanged += OnApplicationsChanged;
        _settings.Changed += OnSettingsChanged;
        refresher.Attach(RefreshAsync);
        RebuildIndex();
    }

    /// <summary>Raised on a background thread whenever <see cref="Index"/> or <see cref="IsIndexing"/> changes.</summary>
    public event EventHandler? IndexChanged;

    public SearchIndex Index => _index;

    public IReadOnlyList<AppEntry> Applications => _applications;

    public bool IsIndexing => Volatile.Read(ref _refreshing) > 0;

    /// <summary>True once the first discovery pass has finished, successfully or not.</summary>
    public bool HasIndexedOnce => Volatile.Read(ref _hasIndexedOnce);

    /// <summary>Completes when the first discovery pass has finished.</summary>
    public Task WhenIndexedAsync(CancellationToken cancellationToken = default) => _firstIndex.Task.WaitAsync(cancellationToken);

    public static string ItemIdFor(AppEntry entry) => ApplicationIdPrefix + entry.Id;

    public static string ItemIdFor(IKeynovaCommand command) => CommandIdPrefix + command.Id;

    public SearchItem? FindItem(string itemId) => _itemsById.GetValueOrDefault(itemId);

    /// <summary>Looks up an application by <see cref="AppEntry.Id"/>.</summary>
    public AppEntry? FindApplication(string applicationId) => _applicationsById.GetValueOrDefault(applicationId);

    public async Task<int> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _refreshing);
        IndexChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var directories = _settings.Current.AdditionalApplicationDirectories;
            var applications = await Task.Run(() => _discovery.DiscoverAsync(directories, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            _applications = applications;
            var byId = new Dictionary<string, AppEntry>(applications.Count, StringComparer.Ordinal);
            foreach (var app in applications)
            {
                byId.TryAdd(app.Id, app);
            }

            _applicationsById = byId;
            RebuildIndex();
            _logger.LogInformation(
                "Indexed {Count} applications in {Elapsed:F0} ms",
                applications.Count,
                System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return applications.Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Application discovery failed");
            throw;
        }
        finally
        {
            Volatile.Write(ref _hasIndexedOnce, true);
            _firstIndex.TrySetResult();
            Interlocked.Decrement(ref _refreshing);
            _refreshLock.Release();
            IndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        _discovery.ApplicationsChanged -= OnApplicationsChanged;
        _settings.Changed -= OnSettingsChanged;
        _refreshLock.Dispose();
    }

    private void RebuildIndex()
    {
        var settings = _settings.Current;
        var favorites = new HashSet<string>(settings.Favorites, StringComparer.Ordinal);
        var items = new List<SearchItem>(_applications.Count + _commands.Commands.Count);
        foreach (var app in _applications)
        {
            var id = ItemIdFor(app);
            items.Add(new SearchItem
            {
                Id = id,
                Title = app.DisplayName,
                Kind = SearchItemKind.Application,
                Payload = app,
                ExecutableName = app.ExecutablePath is null ? null : PathNames.GetFileNameWithoutExtension(app.ExecutablePath),
                Description = app.Description,
                Keywords = app.Keywords,
                Boost = favorites.Contains(id) ? 40 : 0,
                IconKey = "app",
            });
        }

        foreach (var command in _commands.Commands)
        {
            var id = ItemIdFor(command);
            items.Add(new SearchItem
            {
                Id = id,
                Title = command.Title,
                Subtitle = command.Subtitle,
                Kind = SearchItemKind.Command,
                Payload = command,
                Keywords = command.Keywords,
                Boost = favorites.Contains(id) ? 40 : 0,
                IconKey = command.IconKey,
            });
        }

        var byId = new Dictionary<string, SearchItem>(items.Count, StringComparer.Ordinal);
        foreach (var item in items)
        {
            byId.TryAdd(item.Id, item);
        }

        _itemsById = byId;
        _index = new SearchIndex(items);
    }

    private void OnSettingsChanged(object? sender, KeynovaSettings settings)
    {
        RebuildIndex();
        IndexChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnApplicationsChanged(object? sender, EventArgs e) =>
        _ = RefreshInBackgroundAsync();

    private async Task RefreshInBackgroundAsync()
    {
        try
        {
            await RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Background reindex failed");
        }
    }
}
