using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Keynova.Application.Applications;
using Keynova.Application.Instance;
using Keynova.Application.Launcher;
using Keynova.Application.Settings;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Keynova.Presentation;

public partial class App : Avalonia.Application
{
    /// <summary>Set by the host before Avalonia starts. Tests leave it null and build views themselves.</summary>
    public static IServiceProvider? Services { get; set; }

    /// <summary>What the command line asked the newly started process to do.</summary>
    public static InstanceRequest InitialRequest { get; set; } = InstanceRequest.Start;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (Services is { } services && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            services.GetRequiredService<ThemeController>().Attach(this);

            var launcher = services.GetRequiredService<LauncherController>();
            var viewModel = services.GetRequiredService<LauncherViewModel>();
            var hotkeys = services.GetRequiredService<LauncherHotkeyCoordinator>();
            hotkeys.StatusChanged += (_, status) => viewModel.SetHotkeyStatus(status);
            hotkeys.Start();
            viewModel.SetHotkeyStatus(hotkeys.Status);

            var appShortcuts = services.GetRequiredService<ApplicationShortcutManager>();
            appShortcuts.OpenFailed += (_, message) =>
            {
                viewModel.ReportError(message);
                launcher.Show();
            };
            appShortcuts.Start();
            viewModel.Recorder.Started += (_, _) =>
            {
                hotkeys.Suspend();
                appShortcuts.Suspend();
            };
            viewModel.Recorder.Ended += (_, _) =>
            {
                hotkeys.Resume();
                appShortcuts.Resume();
            };

            // Shortcut fields in the settings window pause global shortcuts the same way.
            var settingsWindow = services.GetRequiredService<SettingsWindowController>();
            settingsWindow.Opened += (_, settingsViewModel) =>
            {
                settingsViewModel.RecordingStarted += (_, _) =>
                {
                    hotkeys.Suspend();
                    appShortcuts.Suspend();
                };
                settingsViewModel.RecordingEnded += (_, _) =>
                {
                    hotkeys.Resume();
                    appShortcuts.Resume();
                };
            };
            viewModel.SettingsRequested += (_, _) => settingsWindow.Show();

            var request = InitialRequest;
            var settings = services.GetRequiredService<ISettingsService>().Current;
            launcher.Initialize(show: StartupPolicy.ShowsLauncher(request, settings.General.StartHidden));
            services.GetRequiredService<TrayController>().Attach(this);

            var handler = services.GetRequiredService<InstanceRequestHandler>();
            services.GetService<ISingleInstanceService>()?.StartListening(handler.HandleAsync);
            if (StartupPolicy.NeedsHandling(request))
            {
                _ = HandleInitialRequestAsync(handler, request, viewModel, launcher, services.GetRequiredService<ILogger<App>>());
            }

            desktop.ShutdownRequested += (_, _) =>
            {
                services.GetRequiredService<TrayController>().Dispose();
                appShortcuts.Dispose();
                hotkeys.Dispose();
                launcher.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task HandleInitialRequestAsync(InstanceRequestHandler handler, InstanceRequest request, LauncherViewModel viewModel, LauncherController launcher, ILogger logger)
    {
        var reply = await handler.HandleAsync(request, CancellationToken.None).ConfigureAwait(false);
        if (!reply.Ok)
        {
            // There is no terminal to report to after a cold start, so surface the problem in the launcher.
            logger.LogWarning("Startup request {Action} failed: {Message}", request.Action, reply.Message);
            viewModel.ReportError(reply.Message ?? "The requested action failed.");
            launcher.Show();
        }
    }
}

/// <summary>Decides what a freshly started Keynova does for a command-line request.</summary>
public static class StartupPolicy
{
    public static bool ShowsLauncher(InstanceRequest request, bool startHidden) => request.Action switch
    {
        InstanceAction.Show or InstanceAction.Toggle => true,
        InstanceAction.Hide or InstanceAction.Run or InstanceAction.Command or InstanceAction.Settings => false,
        _ => !startHidden,
    };

    /// <summary>Requests that still need work after the launcher has been created and shown (or not).</summary>
    public static bool NeedsHandling(InstanceRequest request) =>
        request.Action is InstanceAction.Run or InstanceAction.Command or InstanceAction.Settings;
}
