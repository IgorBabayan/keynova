using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Application.Actions;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Application.Storage;
using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Extensions.Abstractions;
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
    private readonly InlineResultService? _inline;
    private readonly DeferredResultService? _deferred;

    /// <summary>Where a group that arrives later goes: after the instant results, before "Use … with…".</summary>
    private int _deferredRowAt;
    private int _deferredResultAt;

    /// <summary>Hidden launchers read no files: neither for a preview nor to search their names.</summary>
    private bool _hidden;
    private readonly ISystemPreferences _systemPreferences;
    private string? _announcedUpdate;
    private bool _explainedUnsupportedHotkey;

    /// <summary>The current warning is an explanation, not a problem to keep showing.</summary>
    private bool _warningClearsOnTyping;
    private IReadOnlyList<ResultRow> _results = [];
    private string? _hotkeyWarning;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _listCts;

    /// <summary>The streaming page's text, if one is arriving. Only touched on the UI thread.</summary>
    private CancellationTokenSource? _streamCts;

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
        IAliasStore? aliases = null,
        InlineResultService? inline = null,
        ISystemPreferences? systemPreferences = null,
        Keynova.Application.Updates.UpdateService? updates = null,
        DeferredResultService? deferred = null)
    {
        _inline = inline;
        _deferred = deferred;
        Preview = new PreviewViewModel(ui, logger);
        _systemPreferences = systemPreferences ?? new NoSystemPreferences();
        if (updates is not null)
        {
            updates.Changed += OnUpdateChecked;
        }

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
        ActionShortcutParts = KeyCaps.From(new Shortcut(ShortcutModifiers.Control, "K").ToDisplayParts(Shortcut.CurrentPlatform));
        PrimaryShortcutParts = KeyCaps.From(ActionService.PrimaryShortcut.ToDisplayParts(Shortcut.CurrentPlatform));
        _catalog.IndexChanged += OnIndexChanged;
        if (_inline is not null)
        {
            _inline.Changed += OnInlineChanged;
        }
        ActionPanel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ActionPanelViewModel.SelectedIndex))
            {
                UpdateAnnouncement();
            }
        };

        // Setting the query builds the initial rows (OnQueryChanged → Refresh).
        Query = string.Empty;
    }

    /// <summary>Raised when the launcher should hide (after an action, Escape, focus loss).</summary>
    public event EventHandler? HideRequested;

    /// <summary>Raised when the user asks for the settings window (gear button, Ctrl + comma).</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>Raised when the launcher must become visible again, e.g. to show a launch error.</summary>
    public event EventHandler? ShowRequested;

    /// <summary>Raised when keyboard focus should move: a prompt opened or closed, or the search text was replaced.</summary>
    public event EventHandler? FocusRequested;

    /// <summary>Raised after <see cref="SelectedRow"/> changes so the view can scroll it into view.</summary>
    public event EventHandler? SelectionChanged;

    public ActionPanelViewModel ActionPanel { get; } = new();

    /// <summary>A command's detail page (or a list item's details), over the results.</summary>
    public DetailViewModel Detail { get; } = new();

    /// <summary>The selected file, beside the results.</summary>
    public PreviewViewModel Preview { get; }

    /// <summary>A command's form, over the results.</summary>
    public FormViewModel Form { get; } = new();

    /// <summary>A page or form covers the results.</summary>
    public bool IsPageOpen => Detail.IsOpen || Form.IsOpen;

    public ShortcutRecorderViewModel Recorder { get; }

    public AliasEditorViewModel AliasEditor { get; }

    public ConfirmationViewModel Confirmation { get; } = new();

    /// <summary>The list command whose own list is shown (Search Files…), or null for the main search.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInList), nameof(ListTitle), nameof(ListIconKey), nameof(Placeholder), nameof(EmptyTitle), nameof(EmptyDetail), nameof(LoadingTitle), nameof(LoadingDetail), nameof(IsLoading), nameof(IsEmpty))]
    public partial IListCommand? ActiveList { get; private set; }

    /// <summary>True while a list command is still producing results for the current text.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(IsEmpty))]
    public partial bool IsSearching { get; private set; }

    public bool IsInList => ActiveList is not null;

    public string? ListTitle => ActiveList?.Title;

    public string ListIconKey => ActiveList?.IconKey ?? "search";

    public string Placeholder => ActiveList?.Placeholder ?? "Search applications and commands…";

    public string LoadingTitle => IsInList ? "Searching…" : "Indexing applications…";

    public string LoadingDetail => IsInList ? "The first search builds an index of names; later ones are instant." : "This only takes a moment.";

    public string EmptyDetail => IsInList ? string.Empty : "Try a shorter name, an acronym such as “vsc”, or the app's executable name.";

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

    /// <summary>
    /// What a screen reader should say about the current selection: "Firefox, Application, 1 of 12". Shown in a
    /// polite live region, because keyboard focus stays in the search box while the selection moves.
    /// </summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    /// <summary>Spoken help for the search box.</summary>
    public string SearchHelp =>
        $"Up and Down choose a result, {string.Join(" ", PrimaryShortcutParts)} opens it, {string.Join(" ", ActionShortcutParts)} shows more actions, Escape closes.";

    partial void OnIsActionPanelOpenChanged(bool value) => UpdateAnnouncement();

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

    public bool IsLoading => _results.Count == 0 && (IsInList ? IsSearching : !_catalog.HasIndexedOnce);

    public bool IsEmpty => _results.Count == 0 && !IsLoading;

    public string EmptyTitle => ActiveList is { } list
        ? list.EmptyMessage
        : string.IsNullOrWhiteSpace(Query) ? "Nothing to show yet" : $"No results for “{Query.Trim()}”";

    /// <summary>Called by the window each time it is about to be shown.</summary>
    public void OnOpening()
    {
        _hidden = false;
        AnimationsEnabled = AnimationsAllowed(_settings.Current.Appearance, _systemPreferences);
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
        Confirmation.Cancel();
        CloseActionPanel();
        if (IsPageOpen)
        {
            ClosePage();
        }

        // Before the list resets the rows, so nothing is read or searched for a launcher nobody sees.
        _hidden = true;
        ExitList();
        _searchCts?.Cancel();
        Preview.Close();
        _deferred?.Close();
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
        if (Confirmation.IsOpen)
        {
            Confirmation.Cancel();
            FocusRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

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

        if (Form.IsOpen || Detail.IsOpen)
        {
            ClosePage();
            return;
        }

        if (IsInList)
        {
            ExitList();
            return;
        }

        RequestHide();
    }

    /// <summary>Opens a list command's own list in place of the main search.</summary>
    public void EnterList(IListCommand list)
    {
        CloseActionPanel();
        if (IsPageOpen)
        {
            ClosePage();
        }

        if (ActiveList is { } previous && !ReferenceEquals(previous, list))
        {
            ExitList();
        }

        ActiveList = list;
        if (NoticeKind != NoticeKind.Warning)
        {
            ClearNotice();
        }

        ResetQuery();
        FocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Returns to the main search.</summary>
    public void ExitList()
    {
        if (ActiveList is not { } list)
        {
            return;
        }

        _listCts?.Cancel();
        _listCts?.Dispose();
        _listCts = null;
        IsSearching = false;
        ActiveList = null;
        try
        {
            list.OnClosed();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Closing {Command} failed", list.Id);
        }

        ResetQuery();
    }

    /// <summary>Runs a command the way the launcher would: a list opens, a confirmation asks first.</summary>
    public void Run(IKeynovaCommand command)
    {
        CloseActionPanel();
        if (command is IListCommand list)
        {
            EnterList(list);
            return;
        }

        if (command is IDetailCommand detail)
        {
            _ = OpenDetailAsync(detail);
            return;
        }

        if (command is IFormCommand form)
        {
            OpenForm(form);
            return;
        }

        var item = _catalog.FindItem(ApplicationCatalog.ItemIdFor(command)) ?? new SearchItem
        {
            Id = ApplicationCatalog.ItemIdFor(command),
            Title = command.Title,
            Kind = SearchItemKind.Command,
            Payload = command,
            IconKey = command.IconKey,
        };
        if (GetActions(item).FirstOrDefault() is { } action)
        {
            _ = ExecuteAsync(action);
        }
    }

    public Task ConfirmAsync()
    {
        var running = Confirmation.ConfirmAsync();
        FocusRequested?.Invoke(this, EventArgs.Empty);
        return running;
    }

    private void ResetQuery()
    {
        if (Query.Length > 0)
        {
            Query = string.Empty;
        }
        else
        {
            Refresh();
        }
    }

    /// <summary>Animations play only when turned on and, if so chosen, the system doesn't ask for reduced motion.</summary>
    public static bool AnimationsAllowed(AppearanceSettings appearance, ISystemPreferences system) =>
        appearance.EnableAnimations && !(appearance.FollowSystemMotion && system.PrefersReducedMotion);

    private void OnUpdateChecked(object? sender, Keynova.Application.Updates.UpdateCheckResult result) => RunOnUi(() =>
    {
        // Mention each new version once, without interrupting an error or warning.
        if (result.Status == Keynova.Application.Updates.UpdateStatus.Available
            && result.LatestVersion != _announcedUpdate
            && NoticeKind is NoticeKind.None or NoticeKind.Success)
        {
            _announcedUpdate = result.LatestVersion;
            ShowNotice($"{result.Message} See Settings → About.", NoticeKind.Success);
        }
    });

    public void OpenSettings()
    {
        RequestHide();
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Shows an error that did not come from the launcher itself (e.g. a command-line request).</summary>
    public void ReportError(string message) => RunOnUi(() => ShowNotice(message, NoticeKind.Error));

    public void SetHotkeyStatus(HotkeyRegistration? status)
    {
        if (status is { Status: HotkeyRegistrationStatus.Unsupported })
        {
            // Not a failure to fix in Keynova (e.g. Wayland): explain once, then stay out of the way.
            _hotkeyWarning = null;
            if (!_explainedUnsupportedHotkey)
            {
                _explainedUnsupportedHotkey = true;
                ShowNotice(status.Error ?? "Global shortcuts aren't available here. Use keynova --toggle instead.", NoticeKind.Warning);
                _warningClearsOnTyping = true;
            }

            return;
        }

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
            PrimaryActionTitle = PrimaryTitle(current.Item);
        }
        else
        {
            PrimaryActionTitle = string.Empty;
        }

        UpdatePreview();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        UpdateAnnouncement();
    }

    /// <summary>Shows the selected file beside the results, or closes the pane when the selection isn't one.</summary>
    private void UpdatePreview() =>
        Preview.Show(!_hidden && SelectedRow?.Item.Payload is ListItem { PreviewPath: { Length: > 0 } path } && _settings.Current.FileSearch.ShowPreview ? path : null);

    /// <summary>Describes a result for assistive technology: title, subtitle, caption, kind or shortcut, and position.</summary>
    public static string Describe(ResultRow row, int index, int count)
    {
        var parts = new List<string>(5) { row.Title };
        if (row.HasSubtitle)
        {
            parts.Add(row.Subtitle!);
        }

        if (row.HasCaption)
        {
            parts.Add(row.Caption!);
        }

        if (row.Accessory.Length > 0)
        {
            parts.Add(row.AccessoryIsShortcut ? "shortcut " + row.Accessory : row.Accessory);
        }

        parts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{index + 1} of {count}"));
        return string.Join(", ", parts);
    }

    private void UpdateAnnouncement()
    {
        string text;
        if (Form.IsOpen && !IsActionPanelOpen)
        {
            text = $"{Form.Title}, form with {Form.Fields.Count} fields. Enter submits, Escape cancels.";
        }
        else if (Detail.IsOpen && !IsActionPanelOpen)
        {
            text = Detail.IsLoading ? $"Loading {Detail.Title}"
                : Detail.IsStreaming ? $"{Detail.Title}. Writing the answer; Enter stops it."
                : string.Join(". ", new[] { Detail.Title, Detail.Text.Length > 300 ? Detail.Text[..300] : Detail.Text }.Where(t => t.Length > 0));
        }
        else if (IsActionPanelOpen)
        {
            var rows = ActionPanel.Rows;
            var index = ActionPanel.SelectedIndex;
            text = index >= 0 && index < rows.Count
                ? string.Join(", ", new[] { rows[index].Title, string.Join(" ", rows[index].ShortcutKeys) }.Where(p => p.Length > 0))
                    + string.Create(System.Globalization.CultureInfo.InvariantCulture, $", action {index + 1} of {rows.Count}")
                : "No actions";
        }
        else if (SelectedRow is { } row)
        {
            text = Describe(row, SelectedIndex, _results.Count);
        }
        else
        {
            text = IsEmpty && Query.Length > 0 ? EmptyTitle : string.Empty;
        }

        Announcement = text;
    }

    public void Select(ResultRow row)
    {
        var index = IndexOf(row);
        if (index >= 0)
        {
            Select(index);
        }
    }

    /// <summary>Enter runs the primary action; Ctrl + Enter the secondary one.</summary>
    public Task ExecuteSelectedAsync(bool secondary = false)
    {
        if (Detail.IsOpen)
        {
            var detailActions = DetailActions();
            return detailActions.Count > 0 ? ExecuteAsync(detailActions[secondary && detailActions.Count > 1 ? 1 : 0]) : Task.CompletedTask;
        }

        if (SelectedRow is not { } row)
        {
            return Task.CompletedTask;
        }

        var actions = GetActions(row.Item);
        var action = secondary && actions.Count > 1 ? actions[1] : actions.FirstOrDefault();
        return action is null ? Task.CompletedTask : ExecuteAsync(action);
    }

    /// <summary>Ctrl + D adds the selected result to favorites, or removes it when it already is one.</summary>
    public Task ToggleFavoriteSelectedAsync()
    {
        if (Detail.IsOpen || Form.IsOpen || SelectedRow is not { } row)
        {
            return Task.CompletedTask;
        }

        var actions = _actions.GetActions(row.Item);
        for (var i = 0; i < actions.Count; i++)
        {
            if (actions[i].Id is ActionIds.AddFavorite or ActionIds.RemoveFavorite)
            {
                return ExecuteAsync(actions[i]);
            }
        }

        // Transient rows (a calculation, a file) can't be favorites.
        return Task.CompletedTask;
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
        if (Form.IsOpen)
        {
            return;
        }

        if (Detail.IsOpen)
        {
            if (Detail.Actions.Count == 0)
            {
                return;
            }

            ActionPanel.Load(Detail.Title, DetailActions());
            IsActionPanelOpen = true;
            return;
        }

        if (SelectedRow is not { } row)
        {
            return;
        }

        ActionPanel.Load(row.Title, GetActions(row.Item));
        IsActionPanelOpen = true;
    }

    /// <summary>Opens a detail command's page and loads it off the UI thread.</summary>
    public async Task OpenDetailAsync(IDetailCommand command)
    {
        CloseActionPanel();
        CancelStream();
        Form.Close();
        Detail.BeginLoading(command.Title);
        OnPageChanged();
        try
        {
            var view = await Task.Run(() => command.LoadAsync(CancellationToken.None).AsTask()).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (Detail.IsOpen)
                {
                    Detail.Show(view);
                    OnPageChanged();
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Loading {Command} failed", command.Id);
            RunOnUi(() => Detail.Fail(ex.Message));
        }
    }

    /// <summary>Shows a list item's details.</summary>
    public void ShowDetail(DetailView view)
    {
        CloseActionPanel();
        CancelStream();
        Form.Close();
        Detail.Show(view);
        OnPageChanged();
    }

    public void OpenForm(IFormCommand command)
    {
        CloseActionPanel();
        CancelStream();
        Detail.Close();
        Form.Open(command);
        OnPageChanged();
    }

    /// <summary>How often the text of a streaming page is redrawn while it arrives.</summary>
    public static TimeSpan StreamRefreshInterval { get; set; } = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Shows a page whose text arrives piece by piece. The pieces are read off the UI thread and the page is redrawn at
    /// most every <see cref="StreamRefreshInterval"/>, so a fast stream never floods the UI. Closing the page cancels it.
    /// </summary>
    public async Task OpenStreamAsync(StreamingDetailView view)
    {
        CloseActionPanel();
        Form.Close();
        CancelStream();
        var cts = new CancellationTokenSource();
        _streamCts = cts;
        var stop = new ItemAction("stop", "Stop", "stop", _ =>
        {
            cts.Cancel();
            return Task.FromResult(CommandResult.Done);
        }, HidesLauncher: false);
        Detail.BeginStream(view.Title, view.Metadata, stop);
        OnPageChanged();

        var text = new System.Text.StringBuilder();
        var gate = new Lock();
        var received = 0;
        string? error = null;
        using var stopRefreshing = new CancellationTokenSource();

        // Redraws on a timer rather than per piece: a burst of pieces is one redraw, and the last piece before a pause
        // still shows without waiting for the next one.
        var refreshing = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(StreamRefreshInterval);
            var shown = 0;
            try
            {
                while (await timer.WaitForNextTickAsync(stopRefreshing.Token).ConfigureAwait(false))
                {
                    string? snapshot = null;
                    lock (gate)
                    {
                        if (received != shown)
                        {
                            shown = received;
                            snapshot = text.ToString();
                        }
                    }

                    if (snapshot is not null)
                    {
                        RunOnUi(() =>
                        {
                            if (ReferenceEquals(_streamCts, cts))
                            {
                                Detail.UpdateStream(snapshot);
                            }
                        });
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The text is complete.
            }
        });

        try
        {
            await Task.Run(async () =>
            {
                await foreach (var piece in view.Stream(cts.Token).WithCancellation(cts.Token).ConfigureAwait(false))
                {
                    lock (gate)
                    {
                        text.Append(piece);
                        received++;
                    }
                }
            }, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Stopped (or the page was closed): keep what arrived.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Streaming {Title} failed", view.Title);
            error = ex.Message;
        }
        finally
        {
            await stopRefreshing.CancelAsync().ConfigureAwait(false);
            await refreshing.ConfigureAwait(false);
        }

        string final;
        lock (gate)
        {
            final = text.ToString();
        }

        RunOnUi(() =>
        {
            if (!ReferenceEquals(_streamCts, cts))
            {
                return;
            }

            _streamCts = null;
            IReadOnlyList<ItemAction> actions;
            try
            {
                actions = view.Actions(final);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "The actions of {Title} failed", view.Title);
                actions = [];
            }

            CloseActionPanel();
            Detail.EndStream(final, actions, error);
            OnPageChanged();
        });
    }

    /// <summary>Cancels the text of a streaming page, if one is arriving. The source isn't disposed: it holds no timer, and the reader may still check it.</summary>
    private void CancelStream()
    {
        if (_streamCts is { } cts)
        {
            _streamCts = null;
            cts.Cancel();
        }
    }

    /// <summary>Closes the page or form and returns to the results.</summary>
    public void ClosePage()
    {
        CancelStream();
        Detail.Close();
        Form.Close();
        OnPageChanged();
    }

    /// <summary>Checks the form, runs the command, and closes the form when it succeeded.</summary>
    public async Task SubmitFormAsync()
    {
        if (Form is not { IsOpen: true, Command: { } command } || Form.IsSubmitting)
        {
            return;
        }

        var values = Form.Values();
        if (command.Form.Validate(values) is { } problem)
        {
            Form.Error = problem;
            return;
        }

        Form.IsSubmitting = true;
        Form.Error = null;
        CommandResult result;
        try
        {
            result = await command.SubmitAsync(values, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Submitting {Command} failed", command.Id);
            result = CommandResult.Failed(ex.Message);
        }

        RunOnUi(() =>
        {
            Form.IsSubmitting = false;
            if (result.Status == CommandStatus.Failed)
            {
                Form.Error = result.Message ?? "Something went wrong.";
                return;
            }

            ClosePage();
            if (result.Status == CommandStatus.Cancelled)
            {
                return;
            }

            if (result.Page is { } page)
            {
                _ = OpenStreamAsync(page);
            }
            else if (result.Form is { } form)
            {
                OpenForm(form);
            }
            else if (result.Query is { } query)
            {
                ExitList();
                Query = query;
                FocusRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (command.HidesLauncher && _settings.Current.General.HideAfterExecute)
            {
                HideRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (!string.IsNullOrEmpty(result.Message))
            {
                ShowNotice(result.Message, NoticeKind.Success);
            }
        });
    }

    private IReadOnlyList<ResultAction> DetailActions() =>
        Detail.Actions.Select((a, i) => new ResultAction(
            a.Id,
            a.Title,
            a.IconKey,
            async ct => ActionOutcome.From(await a.Execute(ct).ConfigureAwait(false)),
            a.HidesLauncher || a.AlwaysHidesLauncher,
            i == 0 ? ActionService.PrimaryShortcut : null,
            a.AlwaysHidesLauncher)).ToList();

    private void OnPageChanged()
    {
        OnPropertyChanged(nameof(IsPageOpen));
        if (Detail.IsOpen)
        {
            PrimaryActionTitle = Detail.Actions.FirstOrDefault()?.Title ?? string.Empty;
        }
        else if (Form.IsOpen)
        {
            PrimaryActionTitle = Form.SubmitLabel;
        }
        else
        {
            PrimaryActionTitle = SelectedRow is { } row ? PrimaryTitle(row.Item) : string.Empty;
        }

        UpdateAnnouncement();
        FocusRequested?.Invoke(this, EventArgs.Empty);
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
        if (item.Payload is IListCommand list && actions.Count > 0)
        {
            actions[0] = actions[0] with
            {
                Title = "Open Command",
                Execute = _ =>
                {
                    RunOnUi(() => EnterList(list));
                    return Task.FromResult(ActionOutcome.Done);
                },
                HidesLauncher = false,
            };
        }
        else if (item.Payload is IDetailCommand or IFormCommand && actions.Count > 0)
        {
            var command = (IKeynovaCommand)item.Payload;
            actions[0] = actions[0] with
            {
                Title = "Open Command",
                Execute = _ =>
                {
                    RunOnUi(() => Run(command));
                    return Task.FromResult(ActionOutcome.Done);
                },
                HidesLauncher = false,
            };
        }
        else if (item.Payload is IKeynovaCommand { Confirmation: { } confirmation } && actions.Count > 0)
        {
            // Never run straight away: Enter, the action panel and the command line all ask first.
            var run = actions[0];
            actions[0] = run with
            {
                Execute = _ =>
                {
                    RunOnUi(() =>
                    {
                        CloseActionPanel();
                        Confirmation.Ask(confirmation, () => ExecuteAsync(run));
                        FocusRequested?.Invoke(this, EventArgs.Empty);
                    });
                    return Task.FromResult(ActionOutcome.Done);
                },
                HidesLauncher = false,
            };
        }

        if (item.Payload is ListItem { Detail: { } details })
        {
            actions.Add(new ResultAction("show-details", "Show Details", "info", _ =>
            {
                RunOnUi(() => ShowDetail(details));
                return Task.FromResult(ActionOutcome.Done);
            }, HidesLauncher: false));
        }

        if (item.Kind == SearchItemKind.Result)
        {
            return actions;
        }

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
        var hideFirst = action.AlwaysHidesLauncher || (action.HidesLauncher && _settings.Current.General.HideAfterExecute);
        CloseActionPanel();
        if (hideFirst)
        {
            // Hide immediately so the launched app gets the screen without waiting for the OS.
            HideRequested?.Invoke(this, EventArgs.Empty);
        }

        ActionOutcome outcome;
        var list = ActiveList;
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

            if (outcome.Page is { } page && !hideFirst)
            {
                _ = OpenStreamAsync(page);
            }
            else if (outcome.Form is { } form && !hideFirst)
            {
                OpenForm(form);
            }
            else if (outcome.Query is { } query)
            {
                ExitList();
                Query = query;
                FocusRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (!hideFirst && outcome.Status == ActionStatus.Success && list is not null && ReferenceEquals(list, ActiveList))
            {
                // The action may have changed the list (a deleted clipboard entry): show it as it is now.
                var selected = SelectedIndex;
                Refresh();
                if (selected >= 0 && _results.Count > 0)
                {
                    Select(Math.Min(selected, _results.Count - 1));
                }
            }
        });
    }

    public void Dispose()
    {
        CancelStream();
        Preview.Close();
        _catalog.IndexChanged -= OnIndexChanged;
        if (_inline is not null)
        {
            _inline.Changed -= OnInlineChanged;
        }
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _listCts?.Cancel();
        _listCts?.Dispose();
        _listCts = null;
    }

    partial void OnQueryChanged(string value)
    {
        if (NoticeKind != NoticeKind.Warning || _warningClearsOnTyping)
        {
            ClearNotice();
        }

        Refresh();
    }

    /// <summary>Rebuilds the rows for the current query against the current index.</summary>
    public void Refresh()
    {
        if (ActiveList is { } list)
        {
            RefreshList(list);
            return;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        IReadOnlyList<LauncherRow> rows;
        List<ResultRow> results;
        var searching = !string.IsNullOrWhiteSpace(Query);
        try
        {
            (rows, results) = searching
                ? BuildSearchResults(_search.Search(Query, ResultLimit, token), _inline?.GetResults(Query) ?? InlineResults.None)
                : BuildEmptyState();
        }
        catch (OperationCanceledException)
        {
            return;
        }

        SetRows(rows, results);
        if (searching && !_hidden)
        {
            StartDeferred(Query, token);
        }
    }

    /// <summary>
    /// Asks for the results that take longer than a keystroke (file names). The instant results are already
    /// shown; these are added under them when they arrive, unless the text has changed by then.
    /// </summary>
    private void StartDeferred(string query, CancellationToken token)
    {
        if (_deferred?.Search(query, token) is not { } pending)
        {
            return;
        }

        if (pending.IsCompletedSuccessfully)
        {
            AppendDeferred(pending.Result);
            return;
        }

        _ = CompleteDeferredAsync(pending, token);
    }

    private async Task CompleteDeferredAsync(Task<IReadOnlyList<DeferredGroup>> pending, CancellationToken token)
    {
        try
        {
            var groups = await pending.ConfigureAwait(false);
            if (groups.Count > 0)
            {
                RunOnUi(() =>
                {
                    if (!token.IsCancellationRequested && ActiveList is null && !_hidden)
                    {
                        AppendDeferred(groups);
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // The text changed.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Late results failed");
        }
    }

    /// <summary>
    /// Adds late groups to the rows already shown. The rows on screen are kept as they are (same objects, same
    /// icons) and so is the selection: what Enter does never changes under the user's finger.
    /// </summary>
    private void AppendDeferred(IReadOnlyList<DeferredGroup> groups)
    {
        var added = 0;
        foreach (var group in groups)
        {
            added += group.Items.Count;
        }

        if (added == 0)
        {
            return;
        }

        var current = Rows;
        var rows = new List<LauncherRow>(current.Count + added + groups.Count);
        var results = new List<ResultRow>(_results.Count + added);
        for (var i = 0; i < _deferredRowAt; i++)
        {
            rows.Add(current[i]);
        }

        for (var i = 0; i < _deferredResultAt; i++)
        {
            results.Add(_results[i]);
        }

        foreach (var group in groups)
        {
            if (group.Items.Count == 0)
            {
                continue;
            }

            rows.Add(new GroupHeaderRow(group.Title));
            foreach (var item in group.Items)
            {
                var row = new ResultRow(item, [], (item.Payload as ListItem)?.Accessory ?? string.Empty, false);
                rows.Add(row);
                results.Add(row);
            }
        }

        for (var i = _deferredRowAt; i < current.Count; i++)
        {
            rows.Add(current[i]);
        }

        for (var i = _deferredResultAt; i < _results.Count; i++)
        {
            results.Add(_results[i]);
        }

        for (var i = _deferredRowAt; i < rows.Count; i++)
        {
            if (rows[i] is ResultRow row)
            {
                row.RowIndex = i;
            }
        }

        // A second group (another provider) goes under the first.
        _deferredRowAt += added + groups.Count(g => g.Items.Count > 0);
        _deferredResultAt += added;

        var selected = SelectedRow;
        _results = results;
        SelectedIndex = -1;
        Rows = rows;
        Select(selected is null ? 0 : IndexOf(selected));
    }

    private void RefreshList(IListCommand list)
    {
        _listCts?.Cancel();
        _listCts?.Dispose();
        _listCts = new CancellationTokenSource();
        var token = _listCts.Token;

        ValueTask<IReadOnlyList<ListSection>> pending;
        try
        {
            pending = list.SearchAsync(Query, token);
        }
        catch (Exception ex)
        {
            ListFailed(list, ex);
            return;
        }

        if (pending.IsCompletedSuccessfully)
        {
            IsSearching = false;
            ApplyList(pending.Result);
            return;
        }

        // Keep showing the previous rows until the new ones arrive, so typing never flickers.
        IsSearching = true;
        _ = CompleteListAsync(list, pending.AsTask(), token);
    }

    private async Task CompleteListAsync(IListCommand list, Task<IReadOnlyList<ListSection>> pending, CancellationToken token)
    {
        try
        {
            var sections = await pending.ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (!token.IsCancellationRequested && ReferenceEquals(ActiveList, list))
                {
                    IsSearching = false;
                    ApplyList(sections);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            RunOnUi(() =>
            {
                if (!token.IsCancellationRequested && ReferenceEquals(ActiveList, list))
                {
                    ListFailed(list, ex);
                }
            });
        }
    }

    private void ListFailed(IListCommand list, Exception ex)
    {
        _logger.LogError(ex, "{Command} failed", list.Id);
        IsSearching = false;
        ApplyList([]);
        ShowNotice($"{list.Title} failed: {ex.Message}", NoticeKind.Error);
    }

    private void ApplyList(IReadOnlyList<ListSection> sections)
    {
        var rows = new List<LauncherRow>();
        var results = new List<ResultRow>();
        foreach (var section in sections)
        {
            if (section.Items.Count == 0)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(section.Title))
            {
                rows.Add(new GroupHeaderRow(section.Title));
            }

            foreach (var item in section.Items)
            {
                var row = new ResultRow(SearchItems.FromListItem(item), [], item.Accessory ?? string.Empty, false);
                rows.Add(row);
                results.Add(row);
            }
        }

        SetRows(rows, results);
    }

    private void SetRows(IReadOnlyList<LauncherRow> rows, List<ResultRow> results)
    {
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
        AddGroup("Quick Links", SearchItemKind.Link);

        // Settings pages are found by typing (dozens of them would bury everything else); favorites and recent ones show above.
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

    private (IReadOnlyList<LauncherRow>, List<ResultRow>) BuildSearchResults(IReadOnlyList<SearchHit> hits, InlineResults inline)
    {
        var shortcutLabels = ShortcutLabels();
        var rows = new List<LauncherRow>(hits.Count + inline.Top.Count + inline.Fallback.Count + 5);
        var results = new List<ResultRow>(hits.Count + inline.Top.Count + inline.Fallback.Count);

        // A calculation or a typed address answers the text directly, so it comes first.
        var hasCard = false;
        foreach (var item in inline.Top)
        {
            if (item.Payload is ListItem { Card: { } card } answer)
            {
                if (!hasCard)
                {
                    hasCard = true;
                    rows.Add(new GroupHeaderRow(card.Note is null ? card.Heading : $"{card.Heading} · {card.Note}"));
                }

                var row = new AnswerRow(item, card, answer.Accessory ?? string.Empty);
                rows.Add(row);
                results.Add(row);
                continue;
            }

            AddInline(item);
        }

        // Groups appear in the order of their best match, so the top hit is always first.
        foreach (var group in hits.GroupBy(h => h.Item.Kind))
        {
            rows.Add(new GroupHeaderRow(group.Key switch
            {
                SearchItemKind.Application => "Applications",
                SearchItemKind.Link => "Quick Links",
                SearchItemKind.Setting => "System Settings",
                _ => "Commands",
            }));
            foreach (var hit in group)
            {
                var row = shortcutLabels.TryGetValue(hit.Item.Id, out var label)
                    ? new ResultRow(hit.Item, hit.Highlights, label, true)
                    : new ResultRow(hit.Item, hit.Highlights, KindLabel(hit.Item.Kind), false);
                rows.Add(row);
                results.Add(row);
            }
        }

        _deferredRowAt = rows.Count;
        _deferredResultAt = results.Count;
        if (inline.Fallback.Count > 0)
        {
            rows.Add(new GroupHeaderRow($"Use “{Shorten(Query.Trim())}” with…"));
            foreach (var item in inline.Fallback)
            {
                AddInline(item);
            }
        }

        return (rows, results);

        void AddInline(SearchItem item)
        {
            var row = new ResultRow(item, [], (item.Payload as ListItem)?.Accessory ?? string.Empty, false);
            rows.Add(row);
            results.Add(row);
        }
    }

    private static string Shorten(string text) => text.Length <= 40 ? text : string.Concat(text.AsSpan(0, 39), "…");

    private static string KindLabel(SearchItemKind kind) => kind switch
    {
        SearchItemKind.Application => "Application",
        SearchItemKind.Link => "Quick Link",
        SearchItemKind.Setting => "System Setting",
        SearchItemKind.Command => "Command",
        _ => string.Empty,
    };

    private static string PrimaryTitle(SearchItem item) => item.Payload switch
    {
        IListCommand => "Open Command",
        IKeynovaCommand => "Run Command",
        ListItem { Actions.Count: > 0 } listItem => listItem.Actions[0].Title,
        AppEntry => "Open Application",
        _ => "Open",
    };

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
        _warningClearsOnTyping = false;
        Notice = message;
        NoticeKind = kind;
    }

    private void ClearNotice()
    {
        _warningClearsOnTyping = false;
        if (_hotkeyWarning is not null)
        {
            ShowNotice(_hotkeyWarning, NoticeKind.Warning);
            return;
        }

        Notice = null;
        NoticeKind = NoticeKind.None;
    }

    private void OnIndexChanged(object? sender, EventArgs e) => RunOnUi(RefreshKeepingSelection);

    /// <summary>
    /// An inline answer arrived in the background (exchange rates): show it for the text typed now. Lists, pages and an
    /// empty search don't show inline answers, so they are left alone.
    /// </summary>
    private void OnInlineChanged(object? sender, EventArgs e) => RunOnUi(() =>
    {
        if (ActiveList is null && !string.IsNullOrWhiteSpace(Query))
        {
            RefreshKeepingSelection();
        }
    });

    private void RefreshKeepingSelection()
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
    }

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
