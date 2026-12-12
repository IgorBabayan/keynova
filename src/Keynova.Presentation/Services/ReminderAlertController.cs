using Keynova.Application.Reminders;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.ViewModels;
using Keynova.Presentation.Views;

namespace Keynova.Presentation.Services;

/// <summary>
/// Shows the alert card while a timer or reminder is ringing and closes it when none is. The window only exists while
/// it is needed, so it costs nothing the rest of the time. Plays the system's alert sound once whenever something starts
/// ringing, not again while it keeps ringing.
/// </summary>
public sealed class ReminderAlertController(ReminderService reminders, IUiDispatcher ui, TimeProvider? time = null, IAlertSoundService? sound = null) : IDisposable
{
    // What was ringing at the last sync, by id and due time: a snoozed one rings again with a new due time.
    private HashSet<(string Id, DateTimeOffset DueAt)> _sounded = [];
    private HashSet<(string Id, DateTimeOffset DueAt)> _next = [];
    private ReminderAlertWindow? _window;
    private ReminderAlertsViewModel? _viewModel;
    private bool _attached;

    public ReminderAlertWindow? Window => _window;

    /// <summary>Starts following the reminders; shows any already ringing.</summary>
    public void Attach()
    {
        if (_attached)
        {
            return;
        }

        _attached = true;
        reminders.Changed += OnChanged;
        ui.Post(Sync);
    }

    public void Dispose()
    {
        reminders.Changed -= OnChanged;
        _attached = false;
        ui.Post(Close);
    }

    private void OnChanged(object? sender, EventArgs e) => ui.Post(Sync);

    private void Sync()
    {
        if (!_attached)
        {
            return;
        }

        var ringing = reminders.Ringing;
        if (ringing.Count == 0)
        {
            _sounded.Clear();
            Close();
            return;
        }

        PlaySoundForNew(ringing);

        if (_window is null)
        {
            _viewModel = new ReminderAlertsViewModel(reminders, time);
            _window = new ReminderAlertWindow(_viewModel);
            _window.Closed += (_, _) =>
            {
                _window = null;
                _viewModel = null;
            };
        }

        _viewModel!.Sync(ringing);
        if (!_window.IsVisible)
        {
            _window.Show();
        }
    }

    private void PlaySoundForNew(IReadOnlyList<Reminder> ringing)
    {
        var isNew = false;
        _next.Clear();
        foreach (var reminder in ringing)
        {
            var key = (reminder.Id, reminder.DueAt);
            _next.Add(key);
            isNew |= !_sounded.Contains(key);
        }

        (_sounded, _next) = (_next, _sounded);
        if (isNew)
        {
            sound?.Play();
        }
    }

    private void Close()
    {
        _window?.Close();
        _window = null;
        _viewModel = null;
    }
}
