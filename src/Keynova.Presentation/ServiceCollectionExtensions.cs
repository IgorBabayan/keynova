using Keynova.Application.Launcher;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Presentation;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKeynovaPresentation(this IServiceCollection services)
    {
        services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
        services.AddSingleton<IIconCache, IconCache>();
        services.AddSingleton<IClipboardService, AvaloniaClipboardService>();
        services.AddSingleton<IAppLifetime, DesktopAppLifetime>();
        services.AddSingleton<ThemeController>();
        services.AddSingleton<ShortcutRecorderViewModel>();
        services.AddSingleton<LauncherViewModel>();
        services.AddSingleton<LauncherController>();
        services.AddSingleton<TrayController>();
        services.AddTransient<ViewModels.Settings.SettingsViewModel>();
        services.AddSingleton<SettingsWindowController>();
        services.AddSingleton<ISettingsWindow>(sp => sp.GetRequiredService<SettingsWindowController>());
        services.AddSingleton<ILauncherController>(sp => sp.GetRequiredService<LauncherController>());
        return services;
    }
}
