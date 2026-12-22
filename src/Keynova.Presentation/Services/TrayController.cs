using Avalonia.Controls;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.Input;
using Keynova.Application.Catalog;
using Keynova.Application.Launcher;
using Keynova.Application.Settings;
using Microsoft.Extensions.Logging;

namespace Keynova.Presentation.Services;

/// <summary>
/// The tray icon (notification area on Windows, StatusNotifier on Linux).
/// Only items backed by working features are shown.
/// </summary>
public sealed class TrayController : IDisposable
{
    public const string OpenHeader = "Open Keynova";
    public const string SettingsHeader = "Settings…";
    public const string ReindexHeader = "Rebuild Application Index";
    public const string QuitHeader = "Quit Keynova";

    private readonly ILauncherController _launcher;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _ui;
    private TrayIcon? _icon;
    private TrayIcons? _icons;
    private Avalonia.Application? _application;
    private IDisposable? _menuPlacement;
    private int _disposed;

    public TrayController(
        ILauncherController launcher,
        CatalogRefresher refresher,
        IAppLifetime lifetime,
        ISettingsWindow settingsWindow,
        ISettingsService settings,
        IUiDispatcher ui,
        ILogger<TrayController> logger)
    {
        _launcher = launcher;
        _settings = settings;
        _ui = ui;

        Menu = new NativeMenu();
        Menu.Items.Add(new NativeMenuItem(OpenHeader) { Command = new RelayCommand(launcher.Show) });
        Menu.Items.Add(new NativeMenuItem(SettingsHeader) { Command = new RelayCommand(settingsWindow.Show) });
        Menu.Items.Add(new NativeMenuItem(ReindexHeader)
        {
            Command = new AsyncRelayCommand(async () =>
            {
                try
                {
                    var count = await refresher.RefreshAsync().ConfigureAwait(false);
                    logger.LogInformation("Reindexed {Count} applications from the tray", count);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Reindexing from the tray failed");
                }
            }),
        });
        Menu.Items.Add(new NativeMenuItemSeparator());
        Menu.Items.Add(new NativeMenuItem(QuitHeader) { Command = new RelayCommand(lifetime.Shutdown) });
        _settings.Changed += OnSettingsChanged;
    }

    public NativeMenu Menu { get; }

    public TrayIcon? Icon => _icon;

    public void Attach(Avalonia.Application application)
    {
        _application = application;
        _menuPlacement = TrayMenuPlacement.Watch();
        _icon = new TrayIcon
        {
            ToolTipText = "Keynova",
            Menu = Menu,
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Keynova.Presentation/Assets/keynova.ico"))),
            IsVisible = _settings.Current.General.ShowTrayIcon,
        };
        _icon.Clicked += (_, _) => _launcher.Show();
        _icons = [_icon];
        TrayIcon.SetIcons(application, _icons);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _settings.Changed -= OnSettingsChanged;
        _menuPlacement?.Dispose();
        if (_icon is not null)
        {
            _icon.IsVisible = false;
            _icon.Dispose();
        }

        if (_application is not null)
        {
            TrayIcon.SetIcons(_application, []);
        }
    }

    private void OnSettingsChanged(object? sender, KeynovaSettings settings) => _ui.Post(() =>
    {
        if (_icon is not null)
        {
            _icon.IsVisible = settings.General.ShowTrayIcon;
        }
    });
}
