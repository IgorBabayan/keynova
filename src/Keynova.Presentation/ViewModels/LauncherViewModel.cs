using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Application.Actions;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Application.Storage;
using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace Keynova.Presentation.ViewModels;

/// <summary>
/// State of the launcher window. Searching is synchronous on the UI thread against the in-memory index
/// (well under a frame for thousands of items), so results can never arrive out of order or stale.
/// </summary>
public sealed partial class LauncherViewModel : ObservableObject, IDisposable
{
    public const int ResultLimit = 60;
    public const int PageSize = 8;

    private readonly ISearchService _search;
    private readonly ApplicationCatalog _catalog;
    private readonly IActionService _actions;
    private readonly ISettingsService _settings;
    private readonly IIconCache _icons;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<LauncherViewModel> _logger;
    public const int RecentCount = 5;

    private readonly IUsageStore _usage;
    private IReadOnlyList<ResultRow> _results = [];
    private string? _hotkeyWarning;
    private CancellationTokenSource? _searchCts;

    public LauncherViewModel(
        ISearchService search,
        ApplicationCatalog catalog,
        IActionService actions,
        ISettingsService settings,
        IIconCache icons,
        IUiDispatcher ui,
        ShortcutRecorderViewModel recorder,
        ILogger<LauncherViewModel> logger,
        IUsageStore? usage = null,
        IAliasStore? aliases = null)
    {
        Recorder = recorder;
        _usage = usage ?? new InMemoryUsageStore();
        AliasEditor = new AliasEditorViewModel(aliases ?? new InMemoryAliasStore());
        _search = search;
        _catalog = catalog;
        _actions = actions;
        _settings = settings;
        _icons = icons;
        _ui = ui;
        _logger = logger;
        Rows = [];
        SelectedIndex = -1;
        PrimaryActionTitle = string.Empty;
        ActionShortcutParts = KeyCaps.From(new Shortcut(ModKey, "K").ToDisplayParts(Shortcut.CurrentPlatform));
        PrimaryShortcutParts = KeyCaps.From(ActionService.PrimaryShortcut.ToDisplayParts(Shortcut.CurrentPlatform));
        _catalog.IndexChanged += OnIndexChanged;

        // Setting the query builds the initial rows (OnQueryChanged → Refresh).
        Query = string.Empty;
    }

    /// <summary>Raised when the launcher should hide (after an action, Escape, focus loss).</summary>
    public event EventHandler? HideRequested;

    /// <summary>Raised when the user asks for the settings window (gear button, Ctrl/Cmd + comma).</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>Raised when the launcher must become visible again, e.g. to show a launch error.</summary>
    public event EventHandler? ShowRequested;

    /// <summary>Raised after <see cref="SelectedRow"/> changes so the view can scroll it into view.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>The platform's primary shortcut modifier: Command on macOS, Control elsewhere.</summary>
    public static ShortcutModifiers ModKey =>
        Shortcut.CurrentPlatform == KeyLabelPlatform.MacOS ? ShortcutModifiers.Meta : ShortcutModifiers.Control;

    public ActionPanelViewModel ActionPanel { get; } = new();

    public ShortcutRecorderViewModel Recorder { get; }

    public AliasEditorViewModel AliasEditor { get; }

    public IReadOnlyList<string> ActionShortcutParts { get; }

    public IReadOnlyList<string> PrimaryShortcutParts { get; }

    [ObservableProperty]
    public partial string Query { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(IsLoading), nameof(EmptyTitle))]
    public partial IReadOnlyList<LauncherRow> Rows { get; private set; }

    /// <summary>Index into the selectable results (not into <see cref="Rows"/>), or -1.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedRow), nameof(HasSelection))]
    public partial int SelectedIndex { get; private set; }

    [ObservableProperty]
    public partial bool IsActionPanelOpen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; private set; }

    [ObservableProperty]
    public partial NoticeKind NoticeKind { get; private set; }

    [ObservableProperty]
    public partial string PrimaryActionTitle { get; private set; }

    [ObservableProperty]
    public partial bool AnimationsEnabled { get; private set; }

    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    public ResultRow? SelectedRow => SelectedIndex >= 0 && SelectedIndex < _results.Count ? _results[SelectedIndex] : null;

    public bool HasSelection => SelectedRow is not null;

    public IReadOnlyList<ResultRow> Results => _results;

    public bool IsLoading => _results.Count == 0 && !_catalog.HasIndexedOnce;

    public bool IsEmpty => _results.Count == 0 && !IsLoading;

    public string EmptyTitle => string.IsNullOrWhiteSpace(Query) ? "Nothing to show yet" : $"No results for “{Query.Trim()}”";

    /// <summary>Called by the window each time it is about to be shown.</summary>
    public void OnOpening()
    {
        AnimationsEnabled = _settings.Current.Appearance.EnableAnimations;
        CloseActionPanel();
        Recorder.Cancel();
        if (_settings.Current.General.ClearSearchOnOpen && Query.Length > 0)
        {
            Query = string.Empty;
        }
        else
        {
            Refresh();
        }

        if (NoticeKind is not NoticeKind.Warning and not NoticeKind.Error)
        {
            ClearNotice();
        }
    }

    /// <summary>Called when the window has been hidden by any means.</summary>
    public void OnHidden()
    {
        // Never leave global shortcuts suspended behind a hidden recorder.
        Recorder.Cancel();
        AliasEditor.Cancel();
        CloseActionPanel();
    }

    public void OnDeactivated()
    {
        if (_settings.Current.General.HideOnFocusLoss)
        {
            RequestHide();
        }
    }

    public void RequestHide()
    {
        CloseActionPanel();
        Recorder.Cancel();
        HideRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Escape: closes the action panel first, otherwise hides the launcher.</summary>
    public void Escape()
    {
        if (AliasEditor.IsOpen)
        {
            AliasEditor.Cancel();
            return;
        }

        if (Recorder.IsOpen)
        {
            Recorder.Cancel();
            return;
        }

        if (IsActionPanelOpen)
        {
            CloseActionPanel();
            return;
        }

        RequestHide();
    }

    public void OpenSettings()
    {
        RequestHide();
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Shows an error that did not come from the launcher itself (e.g. a command-line request).</summary>
    public void ReportError(string message) => RunOnUi(() => ShowNotice(message, NoticeKind.Error));

    public void SetHotkeyStatus(HotkeyRegistration? status)
    {
        _hotkeyWarning = status is { IsRegistered: false } ? status.Error ?? "The launcher shortcut could not be registered." : null;
        if (_hotkeyWarning is not null)
        {
            ShowNotice(_hotkeyWarning, NoticeKind.Warning);
        }
        else if (NoticeKind == NoticeKind.Warning)
        {
            ClearNotice();
        }
    }

    public void MoveSelection(int delta)
    {
        if (_results.Count == 0)
        {
            return;
        }

        var target = SelectedIndex < 0 ? 0 : Math.Clamp(SelectedIndex + delta, 0, _results.Count - 1);
        Select(target);
    }

    public void MovePage(int direction) => MoveSelection(direction * PageSize);

    public void Select(int resultIndex)
    {
        if (resultIndex == SelectedIndex && SelectedRow is { IsSelected: true })
        {
            return;
        }

        if (SelectedRow is { } previous)
        {
            previous.IsSelected = false;
        }

        SelectedIndex = resultIndex >= 0 && resultIndex < _results.Count ? resultIndex : -1;
        if (SelectedRow is { } current)
        {
            current.IsSelected = true;
            PrimaryActionTitle = current.Item.Kind == SearchItemKind.Command ? "Run Command" : "Open Application";
        }
        else
        {
            PrimaryActionTitle = string.Empty;
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Select(ResultRow row)
    {
        var index = IndexOf(row);
        if (index >= 0)
        {
            Select(index);
        }
    }

    /// <summary>Enter runs the primary action; Ctrl/Cmd + Enter the secondary one.</summary>
    public Task ExecuteSelectedAsync(bool secondary = false)
    {
        if (SelectedRow is not { } row)
        {
            return Task.CompletedTask;
        }

        var actions = GetActions(row.Item);
        var action = secondary && actions.Count > 1 ? actions[1] : actions.FirstOrDefault();
        return action is null ? Task.CompletedTask : ExecuteAsync(action);
    }

    /// <summary>Alt/Option + 1…9 runs the n-th visible result.</summary>
    public Task ExecuteNumberedAsync(int number)
    {
        if (number < 1 || number > _results.Count)
        {
            return Task.CompletedTask;
        }

        Select(number - 1);
        return ExecuteSelectedAsync();
    }

    public void OpenActionPanel()
    {
        if (SelectedRow is not { } row)
        {
            return;
        }

        ActionPanel.Load(row.Title, GetActions(row.Item));
        IsActionPanelOpen = true;
    }

    public void CloseActionPanel() => IsActionPanelOpen = false;

    public void ToggleActionPanel()
    {
        if (IsActionPanelOpen)
        {
            CloseActionPanel();
        }
        else
        {
            OpenActionPanel();
        }
    }

    /// <summary>Saves the recorded shortcut and reports the operating system's answer in the launcher.</summary>
    public async Task SaveRecordingAsync()
    {
        var result = await Recorder.SaveAsync();
        if (result is { } outcome)
        {
            RunOnUi(() => ShowNotice(outcome.Message, outcome.IsError ? NoticeKind.Error : NoticeKind.Success));
        }
    }

    public async Task SaveAliasAsync()
    {
        if (await AliasEditor.SaveAsync() is { } message)
        {
            RunOnUi(() => ShowNotice(message, NoticeKind.Success));
        }
    }

    /// <summary>Platform actions plus the launcher's own "Assign Global Shortcut…" and "Set Alias…".</summary>
    public IReadOnlyList<ResultAction> GetActions(SearchItem item)
    {
        var actions = _actions.GetActions(item).ToList();
        if (item.Payload is AppEntry app)
        {
            var assigned = _settings.Current.Shortcuts.Applications.Any(a => a.ApplicationId == app.Id);
            var assign = new ResultAction(
                ActionIds.AssignShortcut,
                assigned ? "Change Global Shortcut…" : "Assign Global Shortcut…",
                "keyboard",
                _ =>
                {
                    RunOnUi(() => Recorder.Begin(app));
                    return Task.FromResult(ActionOutcome.Done);
                },
                HidesLauncher: false);
            var index = actions.FindIndex(a => a.Id is ActionIds.RemoveShortcut or ActionIds.AddFavorite or ActionIds.RemoveFavorite);
            actions.Insert(index < 0 ? actions.Count : index, assign);
        }

        var hasAlias = !string.IsNullOrEmpty(item.Alias);
        var aliasAction = new ResultAction(
            ActionIds.SetAlias,
            hasAlias ? "Change Alias…" : "Set Alias…",
            "tag",
            _ =>
            {
                RunOnUi(() => AliasEditor.Begin(item));
                return Task.FromResult(ActionOutcome.Done);
            },
            HidesLauncher: false);
        var favoriteIndex = actions.FindIndex(a => a.Id is ActionIds.AddFavorite or ActionIds.RemoveFavorite);
        actions.Insert(favoriteIndex < 0 ? actions.Count : favoriteIndex, aliasAction);
        return actions;
    }

    public Task ExecuteSelectedPanelActionAsync() =>
        ActionPanel.SelectedAction is { } action ? ExecuteAsync(action) : Task.CompletedTask;

    public async Task ExecuteAsync(ResultAction action)
    {
        var hideFirst = action.HidesLauncher && _settings.Current.General.HideAfterExecute;
        CloseActionPanel();
        if (hideFirst)
        {
            // Hide immediately so the launched app gets the screen without waiting for the OS.
            HideRequested?.Invoke(this, EventArgs.Empty);
        }

        ActionOutcome outcome;
        try
        {
            outcome = await action.Execute(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Action {Action} failed", action.Id);
            outcome = ActionOutcome.Failed(ex.Message);
        }

        RunOnUi(() =>
        {
            switch (outcome.Status)
            {
                case ActionStatus.Failed:
                    ShowNotice(outcome.Message ?? "Something went wrong.", NoticeKind.Error);
                    if (hideFirst)
                    {
                        ShowRequested?.Invoke(this, EventArgs.Empty);
                    }

                    break;
                case ActionStatus.Success when !string.IsNullOrEmpty(outcome.Message):
                    ShowNotice(outcome.Message, NoticeKind.Success);
                    break;
            }
        });
    }

    public void Dispose()
    {
        _catalog.IndexChanged -= OnIndexChanged;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
    }

    partial void OnQueryChanged(string value)
    {
        if (NoticeKind != NoticeKind.Warning)
        {
            ClearNotice();
        }

        Refresh();
    }

    /// <summary>Rebuilds the rows for the current query against the current index.</summary>
    public void Refresh()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        IReadOnlyList<LauncherRow> rows;
        List<ResultRow> results;
        try
        {
            (rows, results) = string.IsNullOrWhiteSpace(Query)
                ? BuildEmptyState()
                : BuildSearchResults(_search.Search(Query, ResultLimit, token));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is ResultRow row)
            {
                row.RowIndex = i;
                AttachIcon(row);
            }
        }

        _results = results;
        SelectedIndex = -1;
        Rows = rows;
        Select(results.Count > 0 ? 0 : -1);
    }

    /// <summary>Display labels of assigned application shortcuts, keyed by search item id.</summary>
    private Dictionary<string, string> ShortcutLabels()
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in _settings.Current.Shortcuts.Applications)
        {
            if (entry.Enabled && Shortcut.TryParse(entry.Shortcut, out var shortcut))
            {
                labels[ApplicationCatalog.ApplicationIdPrefix + entry.ApplicationId] = CompactLabel(shortcut);
            }
        }

        return labels;
    }

    private static string CompactLabel(Shortcut shortcut) =>
        string.Join(' ', KeyCaps.From(shortcut.ToDisplayParts(Shortcut.CurrentPlatform)));

    private (IReadOnlyList<LauncherRow>, List<ResultRow>) BuildEmptyState()
    {
        var settings = _settings.Current;
        var shortcutLabels = ShortcutLabels();
        var platform = Shortcut.CurrentPlatform;
        var rows = new List<LauncherRow>();
        var results = new List<ResultRow>();
        var favoriteIds = new HashSet<string>(StringComparer.Ordinal);

        var favorites = settings.Favorites.Select(_catalog.FindItem).OfType<SearchItem>().ToList();
        if (favorites.Count > 0)
        {
            rows.Add(new GroupHeaderRow("Favorites"));
            for (var i = 0; i < favorites.Count; i++)
            {
                favoriteIds.Add(favorites[i].Id);
                var accessory = i < 9
                    ? new Shortcut(ShortcutModifiers.Alt, (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToDisplayString(platform).Replace(" + ", " ", StringComparison.Ordinal)
                    : KindLabel(favorites[i].Kind);
                Add(new ResultRow(favorites[i], [], accessory, i < 9));
            }
        }

        // Frequently and recently opened items, ranked by frecency.
        if (settings.General.TrackUsage)
        {
            var now = DateTimeOffset.UtcNow;
            var recent = _usage.Snapshot
                .Where(p => !favoriteIds.Contains(p.Key))
                .Select(p => (Item: _catalog.FindItem(p.Key), Stats: p.Value))
                .Where(r => r.Item is not null)
                .OrderByDescending(r => UsageRanking.Boost(r.Stats, now))
                .ThenByDescending(r => r.Stats.LastUsed)
                .Take(RecentCount)
                .ToList();
            if (recent.Count > 0)
            {
                rows.Add(new GroupHeaderRow("Recent"));
                foreach (var (item, _) in recent)
                {
                    favoriteIds.Add(item!.Id);
                    Add(shortcutLabels.TryGetValue(item.Id, out var label)
                        ? new ResultRow(item, [], label, true)
                        : new ResultRow(item, [], KindLabel(item.Kind), false));
                }
            }
        }

        AddGroup("Applications", SearchItemKind.Application);
        AddGroup("Commands", SearchItemKind.Command);
        return (rows, results);

        void AddGroup(string title, SearchItemKind kind)
        {
            var items = _search.Index.Items.Where(i => i.Kind == kind && !favoriteIds.Contains(i.Id)).ToList();
            if (items.Count == 0)
            {
                return;
            }

            rows.Add(new GroupHeaderRow(title));
            foreach (var item in items)
            {
                Add(shortcutLabels.TryGetValue(item.Id, out var label)
                    ? new ResultRow(item, [], label, true)
                    : new ResultRow(item, [], KindLabel(kind), false));
            }
        }

        void Add(ResultRow row)
        {
            rows.Add(row);
            results.Add(row);
        }
    }

    private (IReadOnlyList<LauncherRow>, List<ResultRow>) BuildSearchResults(IReadOnlyList<SearchHit> hits)
    {
        var shortcutLabels = ShortcutLabels();
        var rows = new List<LauncherRow>(hits.Count + 2);
        var results = new List<ResultRow>(hits.Count);

        // Groups appear in the order of their best match, so the top hit is always first.
        foreach (var group in hits.GroupBy(h => h.Item.Kind))
        {
            rows.Add(new GroupHeaderRow(group.Key == SearchItemKind.Application ? "Applications" : "Commands"));
            foreach (var hit in group)
            {
                var row = shortcutLabels.TryGetValue(hit.Item.Id, out var label)
                    ? new ResultRow(hit.Item, hit.Highlights, label, true)
                    : new ResultRow(hit.Item, hit.Highlights, KindLabel(hit.Item.Kind), false);
                rows.Add(row);
                results.Add(row);
            }
        }

        return (rows, results);
    }

    private static string KindLabel(SearchItemKind kind) => kind == SearchItemKind.Application ? "Application" : "Command";

    private void AttachIcon(ResultRow row)
    {
        if (row.Item.Payload is not AppEntry app)
        {
            return;
        }

        var cached = _icons.TryGet(app);
        if (cached is not null)
        {
            row.Icon = cached;
            return;
        }

        _icons.Request(app, image => row.Icon = image);
    }

    private int IndexOf(ResultRow row)
    {
        for (var i = 0; i < _results.Count; i++)
        {
            if (ReferenceEquals(_results[i], row))
            {
                return i;
            }
        }

        return -1;
    }

    private void ShowNotice(string message, NoticeKind kind)
    {
        Notice = message;
        NoticeKind = kind;
    }

    private void ClearNotice()
    {
        if (_hotkeyWarning is not null)
        {
            ShowNotice(_hotkeyWarning, NoticeKind.Warning);
            return;
        }

        Notice = null;
        NoticeKind = NoticeKind.None;
    }

    private void OnIndexChanged(object? sender, EventArgs e) => RunOnUi(() =>
    {
        var selectedId = SelectedRow?.Item.Id;
        Refresh();
        if (selectedId is not null && string.IsNullOrWhiteSpace(Query) is false)
        {
            var index = _results.ToList().FindIndex(r => r.Item.Id == selectedId);
            if (index >= 0)
            {
                Select(index);
            }
        }
    });

    private void RunOnUi(Action action)
    {
        if (_ui.CheckAccess())
        {
            action();
        }
        else
        {
            _ui.Post(action);
        }
    }
}

public enum NoticeKind
{
    None,
    Success,
    Warning,
    Error,
}
