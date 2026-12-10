using System.Globalization;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Extensions.BuiltIn;

public sealed record ClipboardEntry(string Text, string? SourceApplication, DateTimeOffset CopiedAt);

/// <summary>
/// Text copied while clipboard history is on. Opt-in, in memory only (nothing is written to disk), capped,
/// and cleared when it is turned off. Copies from excluded applications are never kept.
/// </summary>
public sealed class ClipboardHistory : IDisposable
{
    private readonly IClipboardMonitor _monitor;
    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private List<ClipboardEntry> _entries = [];
    private bool _initialized;

    public ClipboardHistory(IClipboardMonitor monitor, ISettingsService settings, ILogger<ClipboardHistory>? logger = null)
    {
        _monitor = monitor;
        _settings = settings;
        _logger = logger ?? NullLogger<ClipboardHistory>.Instance;
    }

    public event EventHandler? Changed;

    public bool IsSupported => _monitor.IsSupported;

    public bool IsRecording => _monitor.IsRunning;

    /// <summary>Set when the user turned history on but the platform refused to start the listener.</summary>
    public string? Problem { get; private set; }

    public IReadOnlyList<ClipboardEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries;
            }
        }
    }

    /// <summary>Starts listening when the settings ask for it, and follows later changes.</summary>
    public void Initialize()
    {
        lock (_gate)
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
        }

        _monitor.TextCopied += OnTextCopied;
        _settings.Changed += OnSettingsChanged;
        Apply(_settings.Current.ClipboardHistory);
    }

    public void Remove(ClipboardEntry entry)
    {
        lock (_gate)
        {
            _entries = _entries.Where(e => !ReferenceEquals(e, entry)).ToList();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries = [];
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Adds a copy; the same text copied again moves to the top instead of repeating.</summary>
    public void Add(ClipboardTextCopied copied)
    {
        var settings = _settings.Current.ClipboardHistory;
        if (!settings.Enabled)
        {
            return;
        }

        if (copied.SourceApplication is { } source && settings.ExcludedApplications.Contains(source, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_gate)
        {
            var next = new List<ClipboardEntry>(Math.Min(_entries.Count + 1, settings.MaxEntries))
            {
                new(copied.Text, copied.SourceApplication, copied.When),
            };
            next.AddRange(_entries.Where(e => !string.Equals(e.Text, copied.Text, StringComparison.Ordinal)).Take(settings.MaxEntries - 1));
            _entries = next;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _monitor.TextCopied -= OnTextCopied;
        _settings.Changed -= OnSettingsChanged;
        _monitor.Stop();
    }

    private void OnTextCopied(object? sender, ClipboardTextCopied copied) => Add(copied);

    private void OnSettingsChanged(object? sender, KeynovaSettings settings) => Apply(settings.ClipboardHistory);

    private void Apply(ClipboardHistorySettings settings)
    {
        if (settings.Enabled && _monitor.IsSupported)
        {
            if (!_monitor.IsRunning)
            {
                var started = _monitor.Start();
                Problem = started ? null : "The clipboard could not be observed. Restarting Keynova may help.";
                if (!started)
                {
                    _logger.LogWarning("Clipboard history could not start");
                }
            }

            lock (_gate)
            {
                if (_entries.Count > settings.MaxEntries)
                {
                    _entries = _entries.Take(settings.MaxEntries).ToList();
                }
            }
        }
        else
        {
            _monitor.Stop();
            Problem = null;
            if (Entries.Count > 0)
            {
                // Turning history off forgets what was recorded.
                Clear();
            }
        }
    }
}

/// <summary>Starts clipboard history with the host, if the user turned it on.</summary>
public sealed class ClipboardHistoryStarter(ClipboardHistory history) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        history.Initialize();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class ClipboardHistoryCommand(ClipboardHistory history, IClipboardService clipboard, ISettingsService settings, TimeProvider? time = null, IPasteService? paste = null) : IListCommand
{
    public const string CommandId = "keynova.clipboard-history";
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string Id => CommandId;

    public string Title => "Clipboard History";

    public string? Subtitle => "Text you copied";

    public IReadOnlyList<string> Keywords { get; } = ["clipboard", "copy", "paste", "history"];

    public string IconKey => "clipboard";

    public bool HidesLauncher => false;

    public bool IsAvailable => history.IsSupported;

    public string? UnavailableReason => "Clipboard history is not available on this platform yet.";

    public string Placeholder => "Search clipboard history…";

    public string EmptyMessage => "Nothing copied since clipboard history was turned on.";

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Clipboard History opens in the launcher."));

    public ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        if (!settings.Current.ClipboardHistory.Enabled)
        {
            return ValueTask.FromResult<IReadOnlyList<ListSection>>(
            [
                new ListSection(null,
                [
                    new ListItem
                    {
                        Id = "turn-on",
                        Title = "Turn On Clipboard History",
                        Subtitle = "Kept in memory only, never saved to disk",
                        IconKey = "clipboard",
                        Actions = [new ItemAction("turn-on", "Turn On Clipboard History", "clipboard", TurnOnAsync, HidesLauncher: false)],
                    },
                ]),
            ]);
        }

        var now = _time.GetUtcNow();
        var term = query.Trim();
        var items = history.Entries
            .Where(e => term.Length == 0 || e.Text.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select((entry, i) => Item(entry, i, now))
            .ToArray();
        IReadOnlyList<ListSection> sections = items.Length == 0 ? [] : [new ListSection(history.Problem ?? "Copied", items)];
        return ValueTask.FromResult(sections);
    }

    private ListItem Item(ClipboardEntry entry, int index, DateTimeOffset now)
    {
        var lines = entry.Text.Split('\n');
        var firstLine = lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? entry.Text.Trim();
        var subtitle = lines.Length > 1 ? $"{lines.Length} lines" : entry.Text.Length > 120 ? $"{entry.Text.Length} characters" : null;
        if (entry.SourceApplication is { } source)
        {
            subtitle = subtitle is null ? source : $"{subtitle} · {source}";
        }

        return new ListItem
        {
            Id = $"clip-{index}-{entry.CopiedAt.UtcTicks}",
            Title = Results.Shorten(firstLine, 120),
            Subtitle = subtitle,
            IconKey = "clipboard",
            Accessory = Ago(now - entry.CopiedAt),
            Actions =
            [
                .. Paste(entry),
                new ItemAction("copy", "Copy to Clipboard", "copy", ct => Results.CopyAsync(clipboard, entry.Text, ct)),
                new ItemAction("delete", "Delete Entry", "trash", _ =>
                {
                    history.Remove(entry);
                    return Task.FromResult(CommandResult.Done);
                }, HidesLauncher: false),
                new ItemAction("clear", "Clear Clipboard History", "trash", _ =>
                {
                    history.Clear();
                    return Task.FromResult(CommandResult.Success("Clipboard history cleared."));
                }, HidesLauncher: false),
            ],
        };
    }

    /// <summary>Where the platform can paste into the previous app, pasting is the primary action (Enter).</summary>
    private IEnumerable<ItemAction> Paste(ClipboardEntry entry)
    {
        if (paste is not { IsSupported: true } service)
        {
            yield break;
        }

        yield return new ItemAction("paste", "Paste", "clipboard", async ct =>
        {
            await clipboard.SetTextAsync(entry.Text, ct).ConfigureAwait(false);
            return await Results.FromLaunch(service.PasteAsync(ct)).ConfigureAwait(false);
        }, HidesLauncher: true, AlwaysHidesLauncher: true);
    }

    private async Task<CommandResult> TurnOnAsync(CancellationToken cancellationToken)
    {
        await settings.UpdateAsync(s => s with { ClipboardHistory = s.ClipboardHistory with { Enabled = true } }, cancellationToken).ConfigureAwait(false);
        return history.Problem is { } problem
            ? CommandResult.Failed(problem)
            : CommandResult.Success("Clipboard history is on. Text you copy from now on appears here.");
    }

    public static string Ago(TimeSpan elapsed) => elapsed.TotalSeconds switch
    {
        < 60 => "Just now",
        < 3600 => string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalMinutes} min ago"),
        < 86400 => string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours} h ago"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalDays} d ago"),
    };
}
