using Keynova.Application.Search;
using Keynova.Domain.Applications;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>A running app: all processes of one program (Chrome's helpers included), with their memory added up.</summary>
public sealed record ProcessGroup(string Name, string ProcessName, string? ExecutablePath, IReadOnlyList<RunningProcess> Processes)
{
    public long MemoryBytes { get; } = Processes.Sum(p => p.MemoryBytes);
}

/// <summary>
/// Lists running apps, biggest memory use first, to quit or force quit them ("kill chrome"). The processes are read once
/// per opening, off the UI thread; typing only filters that snapshot.
/// </summary>
/// <param name="applications">The indexed applications, to show "Google Chrome" rather than "chrome".</param>
public sealed class KillProcessCommand(IProcessService processes, IClipboardService clipboard, Func<IReadOnlyList<AppEntry>>? applications = null) : IListCommand
{
    public const string CommandId = "keynova.kill-process";

    private readonly Lock _gate = new();
    private readonly HashSet<string> _ended = new(StringComparer.Ordinal);
    private Task<IReadOnlyList<ProcessGroup>>? _loading;

    public string Id => CommandId;

    public string Title => "Kill Process";

    public string? Subtitle => "System";

    public IReadOnlyList<string> Keywords { get; } = ["kill", "quit", "force quit", "end task", "task manager", "process", "processes", "stop app", "close app", "memory"];

    public string IconKey => "stop";

    public bool HidesLauncher => false;

    public bool IsAvailable => processes.IsSupported;

    public string? UnavailableReason => processes.IsSupported ? null : "Ending apps isn't available here yet: it needs Windows or Linux.";

    public string Placeholder => "Search running apps…";

    public string EmptyMessage => "No running apps match.";

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Kill Process opens in the launcher."));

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
            _ended.Clear();
        }
    }

    /// <summary>
    /// One group per program (same name and file), named after the indexed app when its file matches, biggest first.
    /// </summary>
    public static IReadOnlyList<ProcessGroup> Group(IReadOnlyList<RunningProcess> running, IReadOnlyList<AppEntry> applications)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var names = new Dictionary<string, string>(comparer);
        foreach (var app in applications)
        {
            if (!string.IsNullOrEmpty(app.ExecutablePath))
            {
                names.TryAdd(app.ExecutablePath, app.DisplayName);
            }
        }

        return running
            .GroupBy(p => (Name: p.Name.ToLowerInvariant(), Path: p.ExecutablePath ?? string.Empty))
            .Select(g =>
            {
                var first = g.First();
                var name = first.ExecutablePath is { } path && names.TryGetValue(path, out var display) ? display : first.Name;
                return new ProcessGroup(name, first.Name, first.ExecutablePath, g.OrderBy(p => p.Id).ToArray());
            })
            .OrderByDescending(g => g.MemoryBytes)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Groups matching the text by app or program name, best first; equal matches keep the memory order.</summary>
    public static IReadOnlyList<ProcessGroup> Filter(IReadOnlyList<ProcessGroup> groups, string query)
    {
        var term = query.AsSpan().Trim();
        if (term.IsEmpty)
        {
            return groups;
        }

        if (term.Length > FuzzyMatcher.MaxQueryLength)
        {
            term = term[..FuzzyMatcher.MaxQueryLength];
        }

        Span<int> positions = stackalloc int[term.Length];
        var scored = new List<(int Score, int Order)>();
        for (var i = 0; i < groups.Count; i++)
        {
            var score = Math.Max(FuzzyMatcher.Match(term, groups[i].Name, positions).Score, FuzzyMatcher.Match(term, groups[i].ProcessName, positions).Score);
            if (score > 0)
            {
                scored.Add((score, i));
            }
        }

        scored.Sort(static (a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Order.CompareTo(b.Order));
        return scored.Select(s => groups[s.Order]).ToArray();
    }

    private async Task<IReadOnlyList<ListSection>> BuildAsync(Task<IReadOnlyList<ProcessGroup>> loading, string query, CancellationToken cancellationToken) =>
        Build(await loading.WaitAsync(cancellationToken).ConfigureAwait(false), query);

    private IReadOnlyList<ProcessGroup> Load() => Group(processes.GetProcesses(), applications?.Invoke() ?? []);

    private IReadOnlyList<ListSection> Build(IReadOnlyList<ProcessGroup> groups, string query)
    {
        lock (_gate)
        {
            if (_ended.Count > 0)
            {
                groups = groups.Where(g => !_ended.Contains(Key(g))).ToArray();
            }
        }

        var matches = Filter(groups, query);
        return matches.Count == 0 ? [] : [new ListSection(null, matches.Select(Item).ToArray())];
    }

    private ListItem Item(ProcessGroup group)
    {
        var count = group.Processes.Count;
        var detail = count == 1 ? $"PID {group.Processes[0].Id}" : ProcessControl.Count(count);
        var actions = new List<ItemAction>
        {
            new("quit", $"Quit {group.Name}", "power", _ => Task.FromResult(End(group, force: false)), HidesLauncher: false),
            new("force-quit", "Force Quit", "stop", _ => Task.FromResult(End(group, force: true)), HidesLauncher: false),
        };
        if (group.ExecutablePath is { } path)
        {
            actions.Add(new ItemAction("copy-path", "Copy Path", "copy", ct => Results.CopyAsync(clipboard, path, ct)));
        }

        actions.Add(new ItemAction("copy-pid", count == 1 ? "Copy Process ID" : "Copy Process IDs", "copy",
            ct => Results.CopyAsync(clipboard, string.Join(" ", group.Processes.Select(p => p.Id)), ct)));

        return new ListItem
        {
            Id = "process:" + Key(group),
            Title = group.Name,
            Subtitle = group.ExecutablePath is { } file ? $"{detail} · {file}" : detail,
            IconKey = "app",
            Accessory = SystemInfoService.FormatBytes((ulong)Math.Max(0, group.MemoryBytes)),
            Actions = actions,
        };
    }

    private CommandResult End(ProcessGroup group, bool force)
    {
        var result = processes.Quit(group.Processes, group.Name, force);
        if (result.Status != LaunchStatus.Success)
        {
            return CommandResult.Failed(result.Error ?? $"{group.Name} couldn't be ended.");
        }

        lock (_gate)
        {
            _ended.Add(Key(group));
        }

        return CommandResult.Success(force ? $"{group.Name} was ended." : $"Asked {group.Name} to quit.");
    }

    private static string Key(ProcessGroup group) => group.ProcessName.ToLowerInvariant() + "|" + group.ExecutablePath;
}
