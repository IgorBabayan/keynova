using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Keynova.Application.Launcher;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Presentation;

public partial class App : Avalonia.Application
{
    /// <summary>Set by the host before Avalonia starts. Tests leave it null and build views themselves.</summary>
    public static IServiceProvider? Services { get; set; }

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

            launcher.Initialize();
            desktop.ShutdownRequested += (_, _) => launcher.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
