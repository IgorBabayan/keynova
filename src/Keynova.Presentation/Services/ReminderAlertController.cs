using Keynova.Application.Reminders;
using Keynova.Presentation.ViewModels;
using Keynova.Presentation.Views;

namespace Keynova.Presentation.Services;

/// <summary>
/// Shows the alert card while a timer or reminder is ringing and closes it when none is. The window only exists while
/// it is needed, so it costs nothing the rest of the time.
/// </summary>
public sealed class ReminderAlertController(ReminderService reminders, IUiDispatcher ui, TimeProvider? time = null) : IDisposable
{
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
            Close();
            return;
        }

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

    private void Close()
    {
        _window?.Close();
        _window = null;
        _viewModel = null;
    }
}
