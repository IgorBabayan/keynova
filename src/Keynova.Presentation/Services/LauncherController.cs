using Avalonia;
using Avalonia.Controls;
using Keynova.Application.Catalog;
using Keynova.Application.Launcher;
using Keynova.Application.Settings;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.ViewModels;
using Keynova.Presentation.Views;
using Microsoft.Extensions.Logging;

namespace Keynova.Presentation.Services;

/// <summary>
/// Owns the single launcher window. The window is created once and kept alive while hidden,
/// so warm activation only has to position and show it.
/// </summary>
public sealed class LauncherController : ILauncherController, ICommandPresenter, IDisposable
{
    private readonly LauncherViewModel _viewModel;
    private readonly ISettingsService _settings;
    private readonly IWindowPlacementService _placement;
    private readonly ApplicationCatalog _catalog;
    private readonly IIconCache _icons;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<LauncherController> _logger;
    private readonly IWindowActivationService? _activation;
    private readonly ThemeController? _theme;
    private readonly CancellationTokenSource _lifetime = new();
    private LauncherWindow? _window;
    private long _preloadedVersion = -1;
    private int _disposed;

    public LauncherController(
        LauncherViewModel viewModel,
        ISettingsService settings,
        IWindowPlacementService placement,
        ApplicationCatalog catalog,
        IIconCache icons,
        IUiDispatcher ui,
        ILogger<LauncherController> logger,
        IWindowActivationService? activation = null,
        ThemeController? theme = null)
    {
        _activation = activation;
        _theme = theme;
        _viewModel = viewModel;
        _settings = settings;
        _placement = placement;
        _catalog = catalog;
        _icons = icons;
        _ui = ui;
        _logger = logger;
        _viewModel.HideRequested += (_, _) => Hide();
        _viewModel.ShowRequested += (_, _) => Show();
        _catalog.IndexChanged += (_, _) => PreloadIcons();
    }

    public LauncherWindow? Window => _window;

    /// <summary>Creates the window on the UI thread (kept alive while hidden) and optionally shows it.</summary>
    public void Initialize(bool show)
    {
        _window = new LauncherWindow(_viewModel) { CompositorDrawsFrame = OperatingSystem.IsLinux() };
        PreloadIcons();
        if (show)
        {
            ShowCore();
        }
    }

    public void Show() => _ui.Post(ShowCore);

    public void Hide() => _ui.Post(HideCore);

    public void Toggle() => _ui.Post(() =>
    {
        if (_window is { IsVisible: true, IsActive: true })
        {
            HideCore();
        }
        else
        {
            ShowCore();
        }
    });

    public void Present(Keynova.Extensions.Abstractions.IKeynovaCommand command) => _ui.Post(() =>
    {
        ShowCore();
        _viewModel.Run(command);
        _window?.FocusActiveInput();
    });

    /// <summary>Idempotent: called on shutdown and again when the container is disposed.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void ShowCore()
    {
        if (_window is null)
        {
            return;
        }

        var appearance = _settings.Current.Appearance;
        // Picks up a contrast theme switched on since last time (read off the UI thread).
        _theme?.Refresh();
        _viewModel.OnOpening();
        ApplyAppearance(_window, appearance);
        var placed = _window.IsVisible ? null : Position(_window, appearance);

        _window.Show();
        if (placed is { } position && _window.Position != position)
        {
            // Showing it moved it, e.g. Windows resizing it for a monitor with another scale.
            _window.Position = position;
        }

        _window.UpdateShellMode();
        _window.Activate();
        _window.FocusActiveInput();
        // The window manager may refuse Activate() as focus stealing; ask again as the user's shortcut press.
        _activation?.FocusLauncher(_window.TryGetPlatformHandle()?.Handle ?? 0);
    }

    private void HideCore()
    {
        if (_window is { IsVisible: true })
        {
            _window.Hide();
        }

        _viewModel.OnHidden();
    }

    public static void ApplyAppearance(LauncherWindow window, AppearanceSettings appearance)
    {
        var margin = window.ShadowMargin;
        var scale = appearance.Scale;
        window.ApplyLayout(scale, appearance.Density == ResultDensity.Compact);
        window.Width = (appearance.WindowWidth + margin * 2) * scale;
        window.Height = (appearance.MaxWindowHeight + margin * 2) * scale;
        window.Topmost = appearance.AlwaysOnTop;
        window.ShowInTaskbar = appearance.ShowInTaskbar;
        window.Opacity = appearance.Opacity;
        window.TransparencyLevelHint = LauncherWindow.TransparencyHintFor(appearance.EnableBlur, window.CompositorDrawsFrame);
    }

    /// <summary>
    /// Puts the hidden window in place. Returns the position it must still have once shown, when the platform reports
    /// monitors itself; null otherwise (on Linux the window manager has the last word).
    /// </summary>
    private PixelPoint? Position(LauncherWindow window, AppearanceSettings appearance)
    {
        var target = LauncherPlacement.ChoosePoint(
            appearance.Monitor,
            _placement.GetCursorPosition(),
            appearance.Monitor == LauncherMonitor.ActiveWindow ? _placement.GetActiveWindowCenter() : null);
        if (_placement.GetMonitorArea(target) is { } area)
        {
            var position = Compute(new PixelRect(area.X, area.Y, area.Width, area.Height), area.Scaling);
            window.Position = position;
            return position;
        }

        var screens = window.Screens;
        var screen = (target is { } point ? screens.ScreenFromPoint(new PixelPoint(point.X, point.Y)) : screens.Primary)
            ?? screens.ScreenFromWindow(window)
            ?? screens.Primary;
        if (screen is null)
        {
            _logger.LogWarning("No screen information available; using the default window position");
            return null;
        }

        window.Position = Compute(screen.WorkingArea, screen.Scaling);
        return null;

        PixelPoint Compute(PixelRect workArea, double scaling) => LauncherPlacement.Compute(
            workArea,
            scaling,
            new Size(window.Width, window.Height),
            appearance.MaxWindowHeight * appearance.Scale,
            appearance.Position,
            appearance.VerticalOffset);
    }

    private void PreloadIcons()
    {
        var index = _catalog.Index;
        if (Interlocked.Exchange(ref _preloadedVersion, index.Version) == index.Version || _catalog.Applications.Count == 0)
        {
            return;
        }

        var apps = _catalog.Applications;
        _ = Task.Run(async () =>
        {
            try
            {
                await _icons.PreloadAsync(apps, _lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Icon preload stopped");
            }
        });
    }
}
