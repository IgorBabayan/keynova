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
        services.AddSingleton<LauncherViewModel>(sp => new LauncherViewModel(
            sp.GetRequiredService<Keynova.Application.Search.ISearchService>(),
            sp.GetRequiredService<Keynova.Application.Catalog.ApplicationCatalog>(),
            sp.GetRequiredService<Keynova.Application.Actions.IActionService>(),
            sp.GetRequiredService<Keynova.Application.Settings.ISettingsService>(),
            sp.GetRequiredService<IIconCache>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<ShortcutRecorderViewModel>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LauncherViewModel>>(),
            sp.GetService<Keynova.Application.Storage.IUsageStore>(),
            sp.GetService<Keynova.Application.Storage.IAliasStore>(),
            sp.GetService<Keynova.Application.Search.InlineResultService>(),
            sp.GetService<ISystemPreferences>(),
            sp.GetService<Keynova.Application.Updates.UpdateService>(),
            sp.GetService<Keynova.Application.Search.DeferredResultService>()));
        services.AddSingleton<LauncherController>();
        services.AddSingleton<TrayController>();
        services.AddSingleton(sp => new ReminderAlertController(
            sp.GetRequiredService<Keynova.Application.Reminders.ReminderService>(), sp.GetRequiredService<IUiDispatcher>(), sp.GetService<TimeProvider>(),
            sp.GetService<IAlertSoundService>()));
        services.AddTransient(sp => new ViewModels.Settings.SettingsViewModel(
            sp.GetRequiredService<Keynova.Application.Settings.ISettingsService>(),
            sp.GetRequiredService<Keynova.Platform.Abstractions.IAutoStartService>(),
            sp.GetRequiredService<Keynova.Application.Catalog.ApplicationCatalog>(),
            sp.GetRequiredService<Keynova.Application.Catalog.CatalogRefresher>(),
            sp.GetRequiredService<Keynova.Application.Applications.ApplicationShortcutManager>(),
            sp.GetRequiredService<Keynova.Application.Launcher.LauncherHotkeyCoordinator>(),
            sp.GetRequiredService<Keynova.Platform.Abstractions.IPlatformCapabilityService>(),
            sp.GetRequiredService<Keynova.Application.Launcher.IAppDirectories>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ViewModels.Settings.SettingsViewModel>>(),
            sp.GetRequiredService<Keynova.Application.Commands.ICommandRegistry>(),
            sp.GetService<Keynova.Application.Storage.IUsageStore>(),
            sp.GetService<Keynova.Application.Storage.IAliasStore>(),
            sp.GetService<Keynova.Application.Search.InlineResultService>(),
            sp.GetService<Keynova.Application.Updates.UpdateService>(),
            sp.GetService<Keynova.Application.Extensions.IExtensionManager>(),
            sp.GetService<Keynova.Application.Settings.IColorSchemeProvider>(),
            sp.GetService<Keynova.Platform.Abstractions.ISecretStore>(),
            sp.GetService<Keynova.Application.Ai.ApiKeyResolver>(),
            sp.GetService<Keynova.Application.Ai.IKeePassXCClient>(),
            sp.GetService<ISystemPreferences>(),
            sp.GetService<Keynova.Platform.Abstractions.IAdminShortcutService>(),
            sp.GetService<Keynova.Platform.Abstractions.IApplicationMenuService>()));
        services.AddSingleton<SettingsWindowController>();
        services.AddSingleton<ISettingsWindow>(sp => sp.GetRequiredService<SettingsWindowController>());
        services.AddSingleton<ILauncherController>(sp => sp.GetRequiredService<LauncherController>());
        services.AddSingleton<ICommandPresenter>(sp => sp.GetRequiredService<LauncherController>());
        return services;
    }
}
