using System.Globalization;
using Keynova.Application.Reminders;
using Keynova.Application.Search;
using Keynova.Extensions.Abstractions;
using Microsoft.Extensions.Hosting;

namespace Keynova.Extensions.BuiltIn;

/// <summary>Loads the saved timers and reminders at startup, so one due while Keynova wasn't running rings.</summary>
public sealed class RemindersStarter(ReminderService reminders) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = reminders.StartAsync(CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => reminders.WhenSavedAsync().WaitAsync(cancellationToken);
}

/// <summary>
/// "timer 25m" or "remind 15:00 standup" in the search box: a row that sets it. Other text costs nothing; nothing is
/// set until the row is chosen.
/// </summary>
public sealed class ReminderProvider(ReminderService reminders, TimeProvider? time = null, CultureInfo? culture = null) : IInlineResultProvider
{
    public const string ProviderId = "keynova.timers";
    private const string TimerWord = "timer";

    private static readonly string[] RemindWords = ["reminder", "remind"];

    public string Id => ProviderId;

    public string Title => "Timers & Reminders";

    public string Description => "Type “timer 25m” or “remind 15:00 standup” to set one; Keynova shows an alert when it's due";

    public string IconKey => "clock";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        var text = query.AsSpan().TrimStart();
        if (Rest(text, TimerWord) is { } timer)
        {
            return Offer(ReminderKind.Timer, timer);
        }

        foreach (var word in RemindWords)
        {
            if (Rest(text, word) is { } remind)
            {
                return Offer(ReminderKind.Reminder, remind);
            }
        }

        return [];
    }

    /// <summary>What follows <paramref name="word"/> when the text starts with it as a whole word; null otherwise.</summary>
    private static string? Rest(ReadOnlySpan<char> text, string word) =>
        text.StartsWith(word, StringComparison.OrdinalIgnoreCase) && (text.Length == word.Length || text[word.Length] == ' ')
            ? text[word.Length..].Trim().ToString()
            : null;

    private IReadOnlyList<InlineResult> Offer(ReminderKind kind, string rest)
    {
        var now = (time ?? TimeProvider.System).GetLocalNow();
        var cultureInfo = culture ?? CultureInfo.CurrentCulture;
        ReminderRequest? request = null;
        var parsed = rest.Length > 0 && (kind == ReminderKind.Timer
            ? ReminderParser.TryParseTimer(rest, now, out request)
            : ReminderParser.TryParseReminder(rest, now, cultureInfo, out request));
        if (!parsed || request is null)
        {
            // A hint, below the other results: "timer" may also be the start of an app's name.
            return
            [
                new InlineResult(new ListItem
                {
                    Id = "reminder-hint",
                    Title = kind == ReminderKind.Timer ? "Start a timer: type how long, like “timer 25m” or “timer 10 min tea”" : "Set a reminder: type when, like “remind 15:00 standup” or “remind me in 10m to call mom”",
                    IconKey = IconKey,
                    Accessory = kind == ReminderKind.Timer ? "Timer" : "Reminder",
                    Actions = [],
                }, InlinePlacement.Fallback),
            ];
        }

        var rings = ReminderFormat.Moment(request.DueAt, now, cultureInfo);
        var title = kind == ReminderKind.Timer
            ? (request.Message.EndsWith(" timer", StringComparison.Ordinal) ? $"Start a {request.Message}" : $"Start a {request.When[3..]} timer: {request.Message}")
            : $"Remind me: {request.Message}";
        return
        [
            new InlineResult(new ListItem
            {
                Id = "reminder-set",
                Title = title,
                Subtitle = kind == ReminderKind.Timer ? $"Rings {rings}" : $"{char.ToUpper(request.When[0], cultureInfo)}{request.When[1..]}",
                IconKey = IconKey,
                Accessory = kind == ReminderKind.Timer ? "Timer" : "Reminder",
                Actions =
                [
                    new ItemAction("set", kind == ReminderKind.Timer ? "Start Timer" : "Set Reminder", IconKey, _ =>
                    {
                        try
                        {
                            reminders.Add(request.Kind, request.Message, request.DueAt);
                            return Task.FromResult(CommandResult.Success(kind == ReminderKind.Timer ? $"Timer set: it rings {rings}." : $"Reminder set for {rings}."));
                        }
                        catch (InvalidOperationException ex)
                        {
                            return Task.FromResult(CommandResult.Failed(ex.Message));
                        }
                    }),
                ],
            }, InlinePlacement.Top),
        ];
    }
}

/// <summary>Lists the timers and reminders: the ringing ones first, then the rest by when they ring.</summary>
public sealed class TimersCommand(ReminderService reminders, TimeProvider? time = null, CultureInfo? culture = null) : IListCommand
{
    public const string CommandId = "keynova.timers-reminders";

    public string Id => CommandId;

    public string Title => "Timers & Reminders";

    public string? Subtitle => "Keynova";

    public IReadOnlyList<string> Keywords { get; } = ["timer", "timers", "reminder", "reminders", "alarm", "countdown", "pomodoro", "remind"];

    public string IconKey => "clock";

    public bool HidesLauncher => false;

    public string Placeholder => "Search timers and reminders…";

    public string EmptyMessage => reminders.All.Count == 0
        ? "No timers or reminders. Type “timer 25m” or “remind 15:00 standup” in the search."
        : "None match.";

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Timers & Reminders opens in the launcher."));

    public ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var now = (time ?? TimeProvider.System).GetLocalNow();
        var all = reminders.All;
        var term = query.AsSpan().Trim();
        if (term.Length > FuzzyMatcher.MaxQueryLength)
        {
            term = term[..FuzzyMatcher.MaxQueryLength];
        }

        Span<int> positions = stackalloc int[Math.Max(1, term.Length)];
        var ringing = new List<ListItem>();
        var coming = new List<ListItem>();
        foreach (var reminder in all)
        {
            if (!term.IsEmpty && FuzzyMatcher.Match(term, reminder.Message, positions).Score == 0)
            {
                continue;
            }

            (reminder.IsRinging ? ringing : coming).Add(Item(reminder, now));
        }

        var sections = new List<ListSection>(2);
        if (ringing.Count > 0)
        {
            sections.Add(new ListSection("Ringing", ringing));
        }

        if (coming.Count > 0)
        {
            sections.Add(new ListSection("Coming Up", coming));
        }

        return ValueTask.FromResult<IReadOnlyList<ListSection>>(sections);
    }

    private ListItem Item(Reminder reminder, DateTimeOffset now)
    {
        var kind = reminder.Kind == ReminderKind.Timer ? "Timer" : "Reminder";
        var moment = ReminderFormat.Moment(reminder.DueAt, now, culture ?? CultureInfo.CurrentCulture);
        var actions = new List<ItemAction>();
        if (reminder.IsRinging)
        {
            actions.Add(new ItemAction("dismiss", "Dismiss", "check", _ => Done(reminders.Remove(reminder.Id)), HidesLauncher: false));
            actions.Add(new ItemAction("snooze", $"Snooze {ReminderFormat.Duration(ReminderService.SnoozeTime)}", "clock", _ => Done(reminders.Snooze(reminder.Id)), HidesLauncher: false));
        }
        else
        {
            actions.Add(new ItemAction("cancel", kind == "Timer" ? "Cancel Timer" : "Cancel Reminder", "trash", _ => Done(reminders.Remove(reminder.Id)), HidesLauncher: false));
        }

        return new ListItem
        {
            Id = "reminder:" + reminder.Id,
            Title = reminder.Message,
            Subtitle = reminder.IsRinging ? $"{kind} · was due {moment}" : $"{kind} · rings {moment}",
            IconKey = reminder.IsRinging ? "warning" : "clock",
            Accessory = ReminderFormat.Remaining(reminder.DueAt, now),
            Actions = actions,
        };
    }

    private static Task<CommandResult> Done(bool changed) =>
        Task.FromResult(changed ? CommandResult.Done : CommandResult.Failed("It's already gone."));
}
