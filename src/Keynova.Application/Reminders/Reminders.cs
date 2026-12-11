using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Application.Reminders;

public enum ReminderKind
{
    Timer,
    Reminder,
}

/// <summary>A timer or reminder. <see cref="IsRinging"/> once it is due, until it is dismissed or snoozed.</summary>
/// <param name="Message">What it is for; never empty ("Tea", "25 min timer", "Call mom").</param>
public sealed record Reminder(string Id, ReminderKind Kind, string Message, DateTimeOffset DueAt, DateTimeOffset CreatedAt, bool IsRinging = false);

/// <summary>Keeps the timers and reminders between runs.</summary>
public interface IReminderStore
{
    Task<IReadOnlyList<Reminder>> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(IReadOnlyList<Reminder> reminders, CancellationToken cancellationToken);
}

/// <summary>A timer or reminder read from typed text, ready to be set.</summary>
/// <param name="When">How the time reads to the user: "in 25 min", "today at 15:00", "tomorrow at 09:00".</param>
public sealed record ReminderRequest(ReminderKind Kind, DateTimeOffset DueAt, string Message, string When);

/// <summary>
/// Runs the timers and reminders. One timer waits for the next one due, re-checking the clock at least every
/// <see cref="CheckEvery"/> so sleep or a changed clock can't delay it; with nothing set, nothing runs. Due ones ring
/// (<see cref="Ringing"/>) until dismissed or snoozed, across restarts too: one due while Keynova wasn't running rings
/// when it starts.
/// </summary>
public sealed class ReminderService : IDisposable
{
    public const int MaxReminders = 100;
    public static readonly TimeSpan MaxAhead = TimeSpan.FromDays(31);
    public static readonly TimeSpan SnoozeTime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(30);

    private readonly IReminderStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly List<Reminder> _reminders = [];
    private readonly HashSet<string> _removedBeforeLoad = new(StringComparer.Ordinal);
    private Task? _loading;
    private Task _saving = Task.CompletedTask;
    private ITimer? _timer;
    private bool _disposed;

    public ReminderService(IReminderStore store, TimeProvider? time = null, ILogger<ReminderService>? logger = null)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<ReminderService>.Instance;
    }

    /// <summary>Raised (on any thread) when a reminder is added, removed, snoozed or starts ringing.</summary>
    public event EventHandler? Changed;

    /// <summary>Every timer and reminder, soonest first.</summary>
    public IReadOnlyList<Reminder> All
    {
        get
        {
            lock (_gate)
            {
                return _reminders.OrderBy(r => r.DueAt).ToArray();
            }
        }
    }

    /// <summary>The ones due and not yet dismissed or snoozed, earliest first.</summary>
    public IReadOnlyList<Reminder> Ringing => All.Where(r => r.IsRinging).ToArray();

    /// <summary>Loads the saved reminders (once) and rings the ones already due.</summary>
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return _loading ??= LoadAsync(cancellationToken);
        }
    }

    /// <summary>Sets a timer or reminder.</summary>
    /// <exception cref="InvalidOperationException">Too many are set, or it is too far ahead.</exception>
    public Reminder Add(ReminderKind kind, string message, DateTimeOffset dueAt)
    {
        var now = _time.GetUtcNow();
        if (dueAt - now > MaxAhead)
        {
            throw new InvalidOperationException($"Reminders can be at most {MaxAhead.TotalDays:0} days ahead.");
        }

        var reminder = new Reminder(Guid.NewGuid().ToString("n"), kind, message.Trim().Length == 0 ? "Reminder" : message.Trim(), dueAt.ToUniversalTime(), now);
        lock (_gate)
        {
            if (_reminders.Count >= MaxReminders)
            {
                throw new InvalidOperationException($"At most {MaxReminders} timers and reminders can be set. Cancel some first.");
            }

            _reminders.Add(reminder);
        }

        Updated();
        return reminder;
    }

    /// <summary>Removes a reminder: cancels one that hasn't rung, dismisses one that is ringing.</summary>
    public bool Remove(string id)
    {
        lock (_gate)
        {
            // Removed while the saved ones are still loading: remembered, so loading doesn't bring it back.
            if (_loading is not { IsCompleted: true })
            {
                _removedBeforeLoad.Add(id);
            }

            if (_reminders.RemoveAll(r => r.Id == id) == 0)
            {
                return false;
            }
        }

        Updated();
        return true;
    }

    /// <summary>Dismisses every ringing reminder.</summary>
    public void DismissAll()
    {
        lock (_gate)
        {
            if (_reminders.RemoveAll(r => r.IsRinging) == 0)
            {
                return;
            }
        }

        Updated();
    }

    /// <summary>Rings again after <see cref="SnoozeTime"/> (or <paramref name="time"/>).</summary>
    public bool Snooze(string id, TimeSpan? time = null)
    {
        lock (_gate)
        {
            var index = _reminders.FindIndex(r => r.Id == id);
            if (index < 0)
            {
                return false;
            }

            _reminders[index] = _reminders[index] with { DueAt = _time.GetUtcNow() + (time ?? SnoozeTime), IsRinging = false };
        }

        Updated();
        return true;
    }

    /// <summary>Completes when everything changed so far is saved (for tests and shutdown).</summary>
    public Task WhenSavedAsync()
    {
        lock (_gate)
        {
            return _saving;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<Reminder> saved;
        try
        {
            saved = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            _logger.LogWarning(ex, "Couldn't read the saved timers and reminders");
            saved = [];
        }

        lock (_gate)
        {
            // Set while loading: keep both; removed while loading: stays removed.
            foreach (var reminder in saved)
            {
                if (!_removedBeforeLoad.Contains(reminder.Id) && _reminders.All(r => r.Id != reminder.Id) && _reminders.Count < MaxReminders)
                {
                    _reminders.Add(reminder);
                }
            }

            _removedBeforeLoad.Clear();
        }

        Check(save: false);
    }

    private void Updated()
    {
        Save();
        Check(save: true);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Rings what is due and waits for the next one.</summary>
    private void Check(bool save)
    {
        bool rang;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var now = _time.GetUtcNow();
            rang = false;
            for (var i = 0; i < _reminders.Count; i++)
            {
                if (!_reminders[i].IsRinging && _reminders[i].DueAt <= now)
                {
                    _reminders[i] = _reminders[i] with { IsRinging = true };
                    rang = true;
                }
            }

            _timer?.Dispose();
            _timer = null;
            var next = _reminders.Where(r => !r.IsRinging).Select(r => (DateTimeOffset?)r.DueAt).Min();
            if (next is { } due)
            {
                var wait = due - now;
                _timer = _time.CreateTimer(_ => Check(save: true), null, wait < CheckEvery ? wait : CheckEvery, Timeout.InfiniteTimeSpan);
            }
        }

        if (rang)
        {
            if (save)
            {
                Save();
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Saves are chained so they land in order; a failed save is logged and the next one retries with everything.</summary>
    private void Save()
    {
        lock (_gate)
        {
            var snapshot = _reminders.ToArray();
            _saving = _saving.ContinueWith(async _ =>
            {
                try
                {
                    await _store.SaveAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Couldn't save the timers and reminders");
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }
}

/// <summary>
/// Reads "timer 25m", "timer 1h 30m tea", "remind 15:00 standup", "remind me in 10 min to call mom",
/// "remind tomorrow at 9am dentist" and "remind me to stretch in 1 hour". Times are local; a time already passed today
/// means tomorrow.
/// </summary>
public static class ReminderParser
{
    /// <param name="text">What follows "timer".</param>
    /// <param name="now">The local time now.</param>
    public static bool TryParseTimer(string text, DateTimeOffset now, out ReminderRequest request)
    {
        request = null!;
        var tokens = Tokens(text);
        if (tokens.Length == 0)
        {
            return false;
        }

        // The length first ("25m tea"), or last ("tea 25m"); a bare number is minutes.
        string label;
        if (TryDuration(tokens, 0, bareMinutes: true, out var duration, out var next))
        {
            label = Join(tokens, next, tokens.Length);
        }
        else if (TryDurationSuffix(tokens, bareMinutes: false, out duration, out var start) && start > 0)
        {
            label = Join(tokens, 0, start);
        }
        else
        {
            return false;
        }

        label = StripLeading(label, "for");
        if (duration <= TimeSpan.Zero || duration > ReminderService.MaxAhead)
        {
            return false;
        }

        var length = ReminderFormat.Duration(duration);
        request = new ReminderRequest(ReminderKind.Timer, now + duration, label.Length > 0 ? label : $"{length} timer", "in " + length);
        return true;
    }

    /// <param name="text">What follows "remind".</param>
    /// <param name="now">The local time now.</param>
    public static bool TryParseReminder(string text, DateTimeOffset now, CultureInfo culture, out ReminderRequest request)
    {
        request = null!;
        var tokens = Tokens(text);
        var start = tokens.Length > 0 && tokens[0].Equals("me", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        if (start >= tokens.Length)
        {
            return false;
        }

        // When first: "in 10m call mom", "at 15:00 standup", "tomorrow 9am dentist", "15:00 standup".
        if (TryWhen(tokens, start, now, culture, out var due, out var when, out var next))
        {
            request = new ReminderRequest(ReminderKind.Reminder, due, Message(Join(tokens, next, tokens.Length)), when);
            return true;
        }

        // When last: "to call mom in 10 min", "to call mom at 15:00", "call mom tomorrow at 9". The leftmost reading
        // that runs to the end wins, so "at 3" is the time, not "3" alone with "at" left in the message.
        for (var i = start + 1; i < tokens.Length; i++)
        {
            if (TryWhen(tokens, i, now, culture, out due, out when, out next) && next == tokens.Length)
            {
                request = new ReminderRequest(ReminderKind.Reminder, due, Message(Join(tokens, start, i)), when);
                return true;
            }
        }

        return false;
    }

    private static bool TryWhen(string[] tokens, int i, DateTimeOffset now, CultureInfo culture, out DateTimeOffset due, out string when, out int next)
    {
        due = default;
        when = string.Empty;
        next = i;
        if (i >= tokens.Length)
        {
            return false;
        }

        if (tokens[i].Equals("in", StringComparison.OrdinalIgnoreCase))
        {
            if (TryDuration(tokens, i + 1, bareMinutes: false, out var duration, out next) && duration > TimeSpan.Zero && duration <= ReminderService.MaxAhead)
            {
                due = now + duration;
                when = "in " + ReminderFormat.Duration(duration);
                return true;
            }

            return false;
        }

        // "5 min stretch" is a length, not five o'clock.
        if (TryDuration(tokens, i, bareMinutes: false, out var length, out next) && length > TimeSpan.Zero && length <= ReminderService.MaxAhead)
        {
            due = now + length;
            when = "in " + ReminderFormat.Duration(length);
            return true;
        }

        next = i;
        var day = 0;
        var explicitDay = false;
        if (tokens[i].Equals("tomorrow", StringComparison.OrdinalIgnoreCase) || tokens[i].Equals("today", StringComparison.OrdinalIgnoreCase))
        {
            day = tokens[i].Equals("tomorrow", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            explicitDay = true;
            i++;
        }

        if (i < tokens.Length && tokens[i].Equals("at", StringComparison.OrdinalIgnoreCase))
        {
            i++;
        }

        if (!TryTime(tokens, i, out var time, out next))
        {
            return false;
        }

        var date = now.Date.AddDays(day);
        due = new DateTimeOffset(date + time, now.Offset);
        if (due <= now)
        {
            if (explicitDay)
            {
                return false; // "today at 9" when it's already past 9.
            }

            due = due.AddDays(1);
        }

        when = ReminderFormat.Moment(due, now, culture);
        return true;
    }

    /// <summary>"15:00", "9:30", "15", "3pm", "3:30pm", "3 pm", "15.00".</summary>
    private static bool TryTime(string[] tokens, int i, out TimeSpan time, out int next)
    {
        time = default;
        next = i;
        if (i >= tokens.Length)
        {
            return false;
        }

        var token = tokens[i].ToLowerInvariant();
        string? meridiem = null;
        if (token.EndsWith("am", StringComparison.Ordinal) || token.EndsWith("pm", StringComparison.Ordinal))
        {
            meridiem = token[^2..];
            token = token[..^2];
        }
        else if (i + 1 < tokens.Length && tokens[i + 1].ToLowerInvariant() is "am" or "pm")
        {
            meridiem = tokens[i + 1].ToLowerInvariant();
            next++;
        }

        var parts = token.Split(':', '.');
        if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            || (parts[0].Length is < 1 or > 2))
        {
            return false;
        }

        var minute = 0;
        if (parts.Length == 2 && (parts[1].Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute)))
        {
            return false;
        }

        if (meridiem is not null)
        {
            if (hour is < 1 or > 12)
            {
                return false;
            }

            hour = (hour % 12) + (meridiem == "pm" ? 12 : 0);
        }
        else if (parts.Length == 1 && hour > 23)
        {
            return false;
        }

        if (hour > 23 || minute > 59)
        {
            return false;
        }

        time = new TimeSpan(hour, minute, 0);
        next++;
        return true;
    }

    /// <summary>"25m", "1h30m", "1.5h", "90s", "25 min", "2 hours", "1h 30m"; with <paramref name="bareMinutes"/> "25" alone is minutes.</summary>
    private static bool TryDuration(string[] tokens, int i, bool bareMinutes, out TimeSpan duration, out int next)
    {
        duration = TimeSpan.Zero;
        next = i;
        var any = false;
        while (next < tokens.Length)
        {
            if (TryCompact(tokens[next], out var part))
            {
                duration += part;
                next++;
                any = true;
            }
            else if (next + 1 < tokens.Length && TryNumber(tokens[next], out var number) && Unit(tokens[next + 1]) is { } unit)
            {
                duration += unit * number;
                next += 2;
                any = true;
            }
            else
            {
                break;
            }
        }

        if (!any && bareMinutes && i < tokens.Length && TryNumber(tokens[i], out var minutes))
        {
            duration = TimeSpan.FromMinutes(minutes);
            next = i + 1;
            any = true;
        }

        return any;
    }

    private static bool TryDurationSuffix(string[] tokens, bool bareMinutes, out TimeSpan duration, out int start)
    {
        for (start = 0; start < tokens.Length; start++)
        {
            if (TryDuration(tokens, start, bareMinutes, out duration, out var next) && next == tokens.Length)
            {
                return true;
            }
        }

        duration = default;
        return false;
    }

    /// <summary>One token of number-unit pairs: "25m", "1h30m", "1.5h".</summary>
    private static bool TryCompact(string token, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        var span = token.AsSpan();
        var any = false;
        while (!span.IsEmpty)
        {
            var digits = 0;
            while (digits < span.Length && (char.IsAsciiDigit(span[digits]) || span[digits] is '.' or ','))
            {
                digits++;
            }

            var letters = digits;
            while (letters < span.Length && char.IsAsciiLetter(span[letters]))
            {
                letters++;
            }

            if (digits == 0 || letters == digits || !TryNumber(span[..digits].ToString(), out var number) || Unit(span[digits..letters].ToString()) is not { } unit)
            {
                return false;
            }

            duration += unit * number;
            span = span[letters..];
            any = true;
        }

        return any;
    }

    private static bool TryNumber(string text, out double number) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number) && number > 0 && number < 100_000;

    private static TimeSpan? Unit(string unit) => unit.ToLowerInvariant() switch
    {
        "s" or "sec" or "secs" or "second" or "seconds" => TimeSpan.FromSeconds(1),
        "m" or "min" or "mins" or "minute" or "minutes" => TimeSpan.FromMinutes(1),
        "h" or "hr" or "hrs" or "hour" or "hours" => TimeSpan.FromHours(1),
        "d" or "day" or "days" => TimeSpan.FromDays(1),
        _ => null,
    };

    private static string[] Tokens(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Join(string[] tokens, int from, int to) => from >= to ? string.Empty : string.Join(' ', tokens[from..to]);

    private static string Message(string text)
    {
        text = StripLeading(StripLeading(text, "to"), "that");
        return text.Length == 0 ? "Reminder" : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }

    private static string StripLeading(string text, string word) =>
        text.StartsWith(word + " ", StringComparison.OrdinalIgnoreCase) ? text[(word.Length + 1)..].TrimStart() : text.Equals(word, StringComparison.OrdinalIgnoreCase) ? string.Empty : text;
}

/// <summary>How times and lengths read: "25 min", "1 h 30 min", "today at 15:00", "in 12 min".</summary>
public static class ReminderFormat
{
    public static string Duration(TimeSpan duration)
    {
        if (duration < TimeSpan.FromMinutes(1))
        {
            return $"{Math.Max(1, (int)Math.Round(duration.TotalSeconds))} s";
        }

        var parts = new List<string>(3);
        if (duration.Days > 0)
        {
            parts.Add($"{duration.Days} d");
        }

        if (duration.Hours > 0)
        {
            parts.Add($"{duration.Hours} h");
        }

        if (duration.Minutes > 0)
        {
            parts.Add($"{duration.Minutes} min");
        }

        if (duration.Seconds > 0 && duration < TimeSpan.FromHours(1))
        {
            parts.Add($"{duration.Seconds} s");
        }

        return string.Join(' ', parts);
    }

    /// <summary>"today at 15:00", "tomorrow at 09:00" or "Mon 15 Dec at 09:00", in the user's time format.</summary>
    public static string Moment(DateTimeOffset due, DateTimeOffset now, CultureInfo culture)
    {
        var local = due.ToOffset(now.Offset);
        var days = (local.Date - now.Date).Days;
        var time = local.ToString("t", culture);
        return days switch
        {
            0 => $"today at {time}",
            1 => $"tomorrow at {time}",
            _ => $"{local.ToString("ddd d MMM", culture)} at {time}",
        };
    }

    /// <summary>How long until it rings: "in 12 min", "in 1 h 5 min", "in less than a minute", or "now" once it is due.</summary>
    public static string Remaining(DateTimeOffset due, DateTimeOffset now)
    {
        var left = due - now;
        if (left <= TimeSpan.Zero)
        {
            return "now";
        }

        if (left < TimeSpan.FromMinutes(1))
        {
            return "in less than a minute";
        }

        // Rounded up to the minute: "in 1 min" until it rings, never "in 0 min".
        return "in " + Duration(TimeSpan.FromMinutes(Math.Ceiling(left.TotalMinutes)));
    }
}
