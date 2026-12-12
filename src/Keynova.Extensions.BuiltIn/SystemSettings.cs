using Keynova.Application.Catalog;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>
/// The pages of the system settings app as launcher rows, loaded once on first use. Built-in tables (Windows, macOS)
/// are ready at once; discovered panels (Linux) arrive from the thread pool and <see cref="Loaded"/> is raised.
/// </summary>
public sealed class SystemSettingsLibrary
{
    private readonly ISystemSettingsService _service;
    private readonly ILogger _logger;
    private readonly TaskCompletionSource<Snapshot> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile Snapshot? _snapshot;
    private int _started;

    public SystemSettingsLibrary(ISystemSettingsService service, ILogger<SystemSettingsLibrary>? logger = null)
    {
        _service = service;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>The rows and an index over them (with keywords) for the list command.</summary>
    public sealed record Snapshot(IReadOnlyList<ListItem> Items, SearchIndex Index);

    /// <summary>Raised (on a thread-pool thread) when pages that had to be read from disk have arrived.</summary>
    public event EventHandler? Loaded;

    public bool IsSupported => _service.IsSupported;

    public string? UnavailableReason => _service.UnavailableReason;

    /// <summary>The pages when they are loaded; otherwise starts loading them and returns null.</summary>
    public Snapshot? TryGet()
    {
        if (_snapshot is { } snapshot)
        {
            return snapshot;
        }

        Start();
        return _snapshot;
    }

    public Task<Snapshot> GetAsync()
    {
        Start();
        return _done.Task;
    }

    private void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        ValueTask<IReadOnlyList<SystemSettingsPage>> pending;
        try
        {
            pending = _service.LoadPagesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            Finish([], ex, raise: false);
            return;
        }

        if (pending.IsCompletedSuccessfully)
        {
            // Already there: the caller reads the snapshot straight away, nothing needs to be told.
            Finish(pending.Result, null, raise: false);
            return;
        }

        _ = FinishAsync(pending.AsTask());
    }

    private async Task FinishAsync(Task<IReadOnlyList<SystemSettingsPage>> loading)
    {
        IReadOnlyList<SystemSettingsPage> pages = [];
        Exception? error = null;
        try
        {
            pages = await loading.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        Finish(pages, error, raise: true);
    }

    private void Finish(IReadOnlyList<SystemSettingsPage> pages, Exception? error, bool raise)
    {
        if (error is not null)
        {
            _logger.LogWarning(error, "Couldn't list the system settings pages");
        }

        var items = new ListItem[pages.Count];
        var searchItems = new SearchItem[pages.Count];
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var item = new ListItem
            {
                Id = page.Id,
                Title = page.Title,
                Subtitle = page.Location,
                IconKey = "settings",
                Keywords = page.Keywords,
                Actions = [new ItemAction("open-setting", "Open Setting", "settings", ct => Results.FromLaunch(_service.OpenAsync(page, ct)))],
            };
            items[i] = item;
            searchItems[i] = new SearchItem
            {
                Id = SearchItems.ResultIdPrefix + page.Id,
                Title = page.Title,
                Subtitle = page.Location,
                Kind = SearchItemKind.Result,
                Payload = item,
                Keywords = page.Keywords,
                IconKey = item.IconKey,
            };
        }

        var snapshot = new Snapshot(items, new SearchIndex(searchItems));
        _snapshot = snapshot;
        _done.TrySetResult(snapshot);
        if (raise)
        {
            Loaded?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>
/// Puts the system settings pages into the main search ("wifi" finds Wi‑Fi settings). Nothing is loaded while
/// "Search System Settings" is turned off in Settings → Extensions.
/// </summary>
public sealed class SystemSettingsSource : IItemSource, IDisposable
{
    private readonly SystemSettingsLibrary _library;
    private readonly ISettingsService _settings;

    public SystemSettingsSource(SystemSettingsLibrary library, ISettingsService settings)
    {
        _library = library;
        _settings = settings;
        library.Loaded += OnLoaded;
    }

    public event EventHandler? Changed;

    public SearchItemKind Kind => SearchItemKind.Setting;

    public IReadOnlyList<ListItem> GetItems() =>
        !_library.IsSupported || _settings.Current.DisabledCommands.Contains(SearchSystemSettingsCommand.CommandId, StringComparer.Ordinal)
            ? []
            : _library.TryGet()?.Items ?? [];

    public void Dispose() => _library.Loaded -= OnLoaded;

    private void OnLoaded(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>Lists every page of the system settings app, by section, to browse or search.</summary>
public sealed class SearchSystemSettingsCommand(SystemSettingsLibrary library) : IListCommand
{
    public const string CommandId = "keynova.system-settings";
    public const int ResultLimit = 50;

    public string Id => CommandId;

    public string Title => "Search System Settings";

    public string? Subtitle => "Pages of your system's settings app";

    public IReadOnlyList<string> Keywords { get; } = ["preferences", "control panel", "system preferences", "os settings", "configure"];

    public string IconKey => "settings";

    public bool HidesLauncher => false;

    public bool IsAvailable => library.IsSupported;

    public string? UnavailableReason => library.UnavailableReason;

    public string Placeholder => "Search system settings…";

    public string EmptyMessage => "No settings page with that name.";

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Search System Settings opens in the launcher."));

    public ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var loading = library.GetAsync();
        return loading.IsCompletedSuccessfully
            ? ValueTask.FromResult(Sections(loading.Result, query, cancellationToken))
            : new ValueTask<IReadOnlyList<ListSection>>(SearchLaterAsync(loading, query, cancellationToken));
    }

    private static async Task<IReadOnlyList<ListSection>> SearchLaterAsync(Task<SystemSettingsLibrary.Snapshot> loading, string query, CancellationToken cancellationToken) =>
        Sections(await loading.WaitAsync(cancellationToken).ConfigureAwait(false), query, cancellationToken);

    private static IReadOnlyList<ListSection> Sections(SystemSettingsLibrary.Snapshot snapshot, string query, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            // Browsing: the app's own sections, in its order.
            var sections = new List<ListSection>();
            foreach (var group in snapshot.Items.GroupBy(i => i.Subtitle ?? string.Empty, StringComparer.Ordinal))
            {
                sections.Add(new ListSection(group.Key.Length == 0 ? null : group.Key, group.ToArray()));
            }

            return sections;
        }

        var hits = snapshot.Index.Search(query, ResultLimit, cancellationToken);
        if (hits.Count == 0)
        {
            return [];
        }

        var items = new ListItem[hits.Count];
        for (var i = 0; i < hits.Count; i++)
        {
            items[i] = (ListItem)hits[i].Item.Payload;
        }

        return [new ListSection(null, items)];
    }
}
