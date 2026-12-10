using Keynova.Application.Launcher;
using Keynova.Presentation.ViewModels.Settings;
using Keynova.Presentation.Views;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Presentation.Services;

/// <summary>
/// Opens one settings window on demand and releases it when closed, so it costs nothing while unused.
/// The view model is resolved lazily: settings depend on the command catalog, which includes "Open Settings".
/// </summary>
public sealed class SettingsWindowController(IServiceProvider services, IUiDispatcher ui) : ISettingsWindow
{
    private SettingsWindow? _window;

    /// <summary>Raised on the UI thread with each new settings view model, before its window is shown.</summary>
    public event EventHandler<SettingsViewModel>? Opened;

    public SettingsWindow? Window => _window;

    public void Show() => ui.Post(ShowCore);

    private void ShowCore()
    {
        if (_window is null)
        {
            var viewModel = services.GetRequiredService<SettingsViewModel>();
            Opened?.Invoke(this, viewModel);
            _window = new SettingsWindow(viewModel);
            _window.Closed += (_, _) => _window = null;
        }

        _window.Show();
        if (_window.WindowState == Avalonia.Controls.WindowState.Minimized)
        {
            _window.WindowState = Avalonia.Controls.WindowState.Normal;
        }

        _window.Activate();
    }
}
