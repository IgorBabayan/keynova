using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Application.Storage;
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
    public const string LinkIdPrefix = "link:";
    public const string SettingIdPrefix = "setting:";

    private readonly IApplicationDiscoveryService _discovery;
    private readonly ICommandRegistry _commands;
    private readonly ISettingsService _settings;
    private readonly IUsageStore _usage;
    private readonly IAliasStore _aliases;
    private readonly IApplicationCache _cache;
    private readonly TimeProvider _time;
    private readonly ILogger<ApplicationCatalog> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly IItemSource[] _sources;

    // Guards applying a result (cache or discovery). Held briefly, never across discovery itself, so the
    // cache can fill the index while the first discovery is still running.
    private readonly Lock _applyGate = new();
    private IReadOnlyList<AppEntry> _applications = [];
    private Dictionary<string, SearchItem> _itemsById = new(StringComparer.Ordinal);
    private Dictionary<string, AppEntry> _applicationsById = new(StringComparer.Ordinal);
    private volatile SearchIndex _index = SearchIndex.Empty;
    private readonly TaskCompletionSource _firstIndex = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _refreshing;
    private bool _hasIndexedOnce;
    private bool _hasDiscoveredOnce;

    public ApplicationCatalog(
        IApplicationDiscoveryService discovery,
        ICommandRegistry commands,
        ISettingsService settings,
        CatalogRefresher refresher,
        ILogger<ApplicationCatalog> logger,
        IUsageStore? usage = null,
        IAliasStore? aliases = null,
        IApplicationCache? cache = null,
        TimeProvider? time = null,
        IEnumerable<IItemSource>? sources = null)
    {
        _sources = sources?.ToArray() ?? [];
        _discovery = discovery;
        _commands = commands;
        _settings = settings;
        _usage = usage ?? new InMemoryUsageStore();
        _aliases = aliases ?? new InMemoryAliasStore();
        _cache = cache ?? new NullApplicationCache();
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _discovery.ApplicationsChanged += OnApplicationsChanged;
        _settings.Changed += OnSettingsChanged;
        _usage.Changed += OnStoreChanged;
        _aliases.Changed += OnStoreChanged;
        _commands.Changed += OnStoreChanged;
        foreach (var source in _sources)
        {
            source.Changed += OnStoreChanged;
        }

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

    /// <summary>
    /// The line shown under an application's name: the Comment of a Linux .desktop file or a Windows shortcut.
    /// Null when there is none, when it just repeats the name or the program, or when it is an unresolved
    /// resource reference (a shortcut cached before references were resolved).
    /// </summary>
    public static string? CaptionFor(AppEntry app)
    {
        if (app.Description is not { Length: > 0 } description
            || (description.Length > 1 && description[0] == '@' && (description[1] == '{' || description.Contains(",-", StringComparison.Ordinal))))
        {
            return null;
        }

        // A Comment is one line in practice; an escaped \n would make the fixed-height row grow.
        if (description.AsSpan().IndexOfAny('\n', '\r', '\t') >= 0)
        {
            description = string.Join(' ', description.Split(['\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        else
        {
            description = description.Trim();
        }

        return description.Length == 0
            || description.Equals(app.DisplayName, StringComparison.OrdinalIgnoreCase)
            || (app.ExecutablePath is { } program && (description.Equals(program, StringComparison.OrdinalIgnoreCase) || description.Equals(PathNames.GetFileName(program), StringComparison.OrdinalIgnoreCase)))
            ? null
            : description;
    }

    public SearchItem? FindItem(string itemId) => _itemsById.GetValueOrDefault(itemId);

    /// <summary>Looks up an application by <see cref="AppEntry.Id"/>.</summary>
    public AppEntry? FindApplication(string applicationId) => _applicationsById.GetValueOrDefault(applicationId);

    /// <summary>
    /// Shows the applications found last time until discovery finishes, so the first search after a cold
    /// start already has results. Does nothing once discovery has completed.
    /// </summary>
    public async Task<int> LoadCachedAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<AppEntry> cached;
        try
        {
            cached = await _cache.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not read the application cache");
            return 0;
        }

        lock (_applyGate)
        {
            // A cache is only useful before the first discovery result; afterwards it is older than the index.
            if (_hasDiscoveredOnce || HasIndexedOnce || cached.Count == 0)
            {
                return 0;
            }

            SetApplications(cached);
            RebuildIndex();
            Volatile.Write(ref _hasIndexedOnce, true);
        }

        _firstIndex.TrySetResult();
        IndexChanged?.Invoke(this, EventArgs.Empty);
        _logger.LogInformation("Loaded {Count} cached applications", cached.Count);

        IndexChanged?.Invoke(this, EventArgs.Empty);
        return cached.Count;
    }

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
            lock (_applyGate)
            {
                SetApplications(applications);
                RebuildIndex();
                _hasDiscoveredOnce = true;
            }

            _ = SaveCacheAsync(applications);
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
        _usage.Changed -= OnStoreChanged;
        _aliases.Changed -= OnStoreChanged;
        _commands.Changed -= OnStoreChanged;
        foreach (var source in _sources)
        {
            source.Changed -= OnStoreChanged;
        }

        _refreshLock.Dispose();
    }

    private void SetApplications(IReadOnlyList<AppEntry> applications)
    {
        _applications = applications;
        var byId = new Dictionary<string, AppEntry>(applications.Count, StringComparer.Ordinal);
        foreach (var app in applications)
        {
            byId.TryAdd(app.Id, app);
        }

        _applicationsById = byId;
    }

    private async Task SaveCacheAsync(IReadOnlyList<AppEntry> applications)
    {
        try
        {
            await _cache.SaveAsync(applications).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not update the application cache");
        }
    }

    private int Boost(string itemId, HashSet<string> favorites, IReadOnlyDictionary<string, UsageStats> usage, bool trackUsage, DateTimeOffset now) =>
        (favorites.Contains(itemId) ? 40 : 0)
        + (trackUsage && usage.TryGetValue(itemId, out var stats) ? UsageRanking.Boost(stats, now) : 0);

    private void RebuildIndex()
    {
        // Re-entrant: callers that swap the application list already hold the gate.
        lock (_applyGate)
        {
            RebuildIndexCore();
        }
    }

    private void RebuildIndexCore()
    {
        var settings = _settings.Current;
        var favorites = new HashSet<string>(settings.Favorites, StringComparer.Ordinal);
        var disabled = new HashSet<string>(settings.DisabledCommands, StringComparer.Ordinal);
        var usage = _usage.Snapshot;
        var aliases = _aliases.Snapshot;
        var now = _time.GetUtcNow();
        var items = new List<SearchItem>(_applications.Count + _commands.Commands.Count);
        foreach (var app in _applications)
        {
            var id = ItemIdFor(app);
            items.Add(new SearchItem
            {
                Id = id,
                Title = app.DisplayName,
                Subtitle = aliases.GetValueOrDefault(id),
                Caption = CaptionFor(app),
                Alias = aliases.GetValueOrDefault(id),
                Kind = SearchItemKind.Application,
                Payload = app,
                ExecutableName = app.ExecutablePath is null ? null : PathNames.GetFileNameWithoutExtension(app.ExecutablePath),
                Description = app.Description,
                Keywords = app.Keywords,
                Boost = Boost(id, favorites, usage, settings.General.TrackUsage, now),
                IconKey = "app",
            });
        }

        foreach (var command in _commands.Commands)
        {
            if (disabled.Contains(command.Id) || !command.IsAvailable)
            {
                continue;
            }

            var id = ItemIdFor(command);
            items.Add(new SearchItem
            {
                Id = id,
                Title = command.Title,
                Subtitle = command.Subtitle,
                Kind = SearchItemKind.Command,
                Payload = command,
                Alias = aliases.GetValueOrDefault(id),
                Keywords = command.Keywords,
                Boost = Boost(id, favorites, usage, settings.General.TrackUsage, now),
                IconKey = command.IconKey,
            });
        }

        foreach (var source in _sources)
        {
            IReadOnlyList<ListItem> sourceItems;
            try
            {
                sourceItems = source.GetItems();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "An item source failed");
                continue;
            }

            var kind = source.Kind == SearchItemKind.Setting ? SearchItemKind.Setting : SearchItemKind.Link;
            var prefix = kind == SearchItemKind.Setting ? SettingIdPrefix : LinkIdPrefix;
            foreach (var listItem in sourceItems)
            {
                var id = prefix + listItem.Id;
                items.Add(new SearchItem
                {
                    Id = id,
                    Title = listItem.Title,
                    Subtitle = listItem.Subtitle,
                    Kind = kind,
                    Payload = listItem,
                    Alias = aliases.GetValueOrDefault(id),
                    Keywords = listItem.Keywords,
                    Boost = Boost(id, favorites, usage, settings.General.TrackUsage, now),
                    IconKey = listItem.IconKey,
                });
            }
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

    private void OnStoreChanged(object? sender, EventArgs e)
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
