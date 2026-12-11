using Keynova.Application.Search;
using Keynova.Domain.Applications;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>
/// Lists the open windows of other applications, most recently used first; Enter brings one to the front.
/// The windows are read once per opening, off the UI thread; typing only filters that snapshot.
/// </summary>
/// <param name="applications">
/// The indexed applications, read when the list opens, to name windows. A function because the catalog is built
/// from the commands, this one included.
/// </param>
public sealed class SwitchWindowsCommand(IWindowSwitcherService switcher, Func<IReadOnlyList<AppEntry>>? applications = null) : IListCommand
{
    public const string CommandId = "keynova.switch-windows";

    private readonly Lock _gate = new();
    private readonly HashSet<nint> _closed = [];
    private Task<Snapshot>? _loading;

    public string Id => CommandId;

    public string Title => "Switch Windows";

    public string? Subtitle => "System";

    public IReadOnlyList<string> Keywords { get; } = ["window", "windows", "switch", "switcher", "alt tab", "focus", "running", "open apps"];

    public string IconKey => "window";

    public bool HidesLauncher => false;

    public bool IsAvailable => switcher.IsSupported;

    public string? UnavailableReason => switcher.IsSupported
        ? null
        : "Listing other applications' windows isn't available here yet: it needs Windows, or Linux in an X11 session.";

    public string Placeholder => "Search open windows…";

    public string EmptyMessage => "No open windows match.";

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Switch Windows opens in the launcher."));

    public ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var loading = _loading ??= Task.Run(Load, CancellationToken.None);
        return loading.IsCompletedSuccessfully
            ? ValueTask.FromResult(Build(loading.Result, query))
            : new ValueTask<IReadOnlyList<ListSection>>(BuildAsync(loading, query, cancellationToken));
    }

    public void OnClosed()
    {
        _loading = null;
        lock (_gate)
        {
            _closed.Clear();
        }
    }

    /// <summary>Catalog names by executable path, so a row reads "Visual Studio Code" rather than "Code".</summary>
    public static IReadOnlyDictionary<string, string> ApplicationNames(IEnumerable<AppEntry> applications)
    {
        var names = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var app in applications)
        {
            if (!string.IsNullOrEmpty(app.ExecutablePath))
            {
                names.TryAdd(app.ExecutablePath, app.DisplayName);
            }
        }

        return names;
    }

    /// <summary>The name shown under a window's title: the catalog's name, else the platform's, else nothing.</summary>
    public static string? NameFor(OpenWindow window, IReadOnlyDictionary<string, string> names) =>
        window.ExecutablePath is { } path && names.TryGetValue(path, out var name) ? name : window.ApplicationName;

    /// <summary>
    /// Windows matching <paramref name="query"/> on their title or application name, best first; equal matches keep
    /// the most-recently-used order. An empty query keeps every window in that order.
    /// </summary>
    public static IReadOnlyList<(OpenWindow Window, string? Name)> Filter(IReadOnlyList<(OpenWindow Window, string? Name)> windows, string query)
    {
        var term = query.AsSpan().Trim();
        if (term.IsEmpty)
        {
            return windows;
        }

        if (term.Length > FuzzyMatcher.MaxQueryLength)
        {
            term = term[..FuzzyMatcher.MaxQueryLength];
        }

        Span<int> positions = stackalloc int[term.Length];
        var scored = new List<(int Score, int Order)>(windows.Count);
        for (var i = 0; i < windows.Count; i++)
        {
            var (window, name) = windows[i];
            var score = FuzzyMatcher.Match(term, window.Title, positions).Score;
            if (name is not null)
            {
                // The title is what the user sees and usually types; the app name breaks no ties against it.
                score = Math.Max(score, FuzzyMatcher.Match(term, name, positions).Score - 1);
            }

            if (score > 0)
            {
                scored.Add((score, i));
            }
        }

        scored.Sort(static (a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Order.CompareTo(b.Order));
        var result = new (OpenWindow, string?)[scored.Count];
        for (var i = 0; i < scored.Count; i++)
        {
            result[i] = windows[scored[i].Order];
        }

        return result;
    }

    private async Task<IReadOnlyList<ListSection>> BuildAsync(Task<Snapshot> loading, string query, CancellationToken cancellationToken) =>
        Build(await loading.WaitAsync(cancellationToken).ConfigureAwait(false), query);

    private Snapshot Load()
    {
        var windows = switcher.GetWindows();
        var names = applications is null ? new Dictionary<string, string>() : ApplicationNames(applications());
        var rows = new (OpenWindow, string?)[windows.Count];
        for (var i = 0; i < windows.Count; i++)
        {
            rows[i] = (windows[i], NameFor(windows[i], names));
        }

        return new Snapshot(rows);
    }

    private IReadOnlyList<ListSection> Build(Snapshot snapshot, string query)
    {
        IReadOnlyList<(OpenWindow Window, string? Name)> rows = snapshot.Windows;
        lock (_gate)
        {
            if (_closed.Count > 0)
            {
                rows = rows.Where(r => !_closed.Contains(r.Window.Handle)).ToArray();
            }
        }

        var matches = Filter(rows, query);
        if (matches.Count == 0)
        {
            return [];
        }

        var items = new ListItem[matches.Count];
        for (var i = 0; i < matches.Count; i++)
        {
            items[i] = Item(matches[i].Window, matches[i].Name);
        }

        return [new ListSection(null, items)];
    }

    private ListItem Item(OpenWindow window, string? name) => new()
    {
        Id = "window:" + window.Handle.ToString("x"),
        Title = window.Title,
        Subtitle = name ?? "Window",
        IconKey = "window",
        Accessory = window.IsMinimized ? "Minimized" : null,
        Actions =
        [
            // Always hide first: the window can only come forward once the launcher is out of the way.
            new ItemAction("switch", "Switch to Window", "window", _ => Task.FromResult(
                switcher.Activate(window)
                    ? CommandResult.Done
                    : CommandResult.Failed("That window couldn't be brought to the front. It may have been closed.")),
                AlwaysHidesLauncher: true),
            new ItemAction("close", "Close Window", "stop", _ =>
            {
                if (!switcher.Close(window))
                {
                    return Task.FromResult(CommandResult.Failed("That window couldn't be closed. It may already be gone."));
                }

                lock (_gate)
                {
                    _closed.Add(window.Handle);
                }

                return Task.FromResult(CommandResult.Done);
            }, HidesLauncher: false),
        ],
    };

    private sealed record Snapshot((OpenWindow Window, string? Name)[] Windows);
}
