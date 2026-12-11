using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Keynova.Application.Reminders;

namespace Keynova.Presentation.ViewModels;

/// <summary>One ringing timer or reminder on the alert card.</summary>
public sealed record ReminderAlertItem(string Id, string Title, string Detail)
{
    public string SnoozeName => $"Snooze {Title}";

    public string DismissName => $"Dismiss {Title}";
}

/// <summary>The alert card: what is ringing, with Snooze and Dismiss for each.</summary>
public sealed partial class ReminderAlertsViewModel(ReminderService reminders, TimeProvider? time = null, CultureInfo? culture = null) : ObservableObject
{
    public ObservableCollection<ReminderAlertItem> Items { get; } = [];

    public bool HasSeveral => Items.Count > 1;

    public string SnoozeLabel { get; } = $"Snooze {ReminderFormat.Duration(ReminderService.SnoozeTime)}";

    /// <summary>Read by screen readers when the card appears.</summary>
    public string Announcement => Items.Count switch
    {
        0 => string.Empty,
        1 => $"{Items[0].Title}. {Items[0].Detail}",
        _ => $"{Items.Count} timers and reminders are due",
    };

    /// <summary>Shows exactly what is ringing now, earliest first.</summary>
    public void Sync(IReadOnlyList<Reminder> ringing)
    {
        var now = (time ?? TimeProvider.System).GetLocalNow();
        Items.Clear();
        foreach (var reminder in ringing)
        {
            Items.Add(new ReminderAlertItem(reminder.Id, reminder.Message, Detail(reminder, now, culture ?? CultureInfo.CurrentCulture)));
        }

        OnPropertyChanged(nameof(HasSeveral));
        OnPropertyChanged(nameof(Announcement));
    }

    /// <summary>"Timer · 15:25", or "Reminder · was due today at 09:00" when it rang while Keynova wasn't running.</summary>
    public static string Detail(Reminder reminder, DateTimeOffset now, CultureInfo culture)
    {
        var kind = reminder.Kind == ReminderKind.Timer ? "Timer" : "Reminder";
        return now - reminder.DueAt > TimeSpan.FromMinutes(2)
            ? $"{kind} · was due {ReminderFormat.Moment(reminder.DueAt, now, culture)}"
            : $"{kind} · {reminder.DueAt.ToOffset(now.Offset).ToString("t", culture)}";
    }

    [RelayCommand]
    private void Snooze(ReminderAlertItem item) => reminders.Snooze(item.Id);

    [RelayCommand]
    private void Dismiss(ReminderAlertItem item) => reminders.Remove(item.Id);

    [RelayCommand]
    private void DismissAll() => reminders.DismissAll();
}
