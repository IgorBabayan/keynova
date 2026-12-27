using Keynova.Application.Actions;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Instance;
using Keynova.Application.Launcher;
using Keynova.Application.Search;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Application;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKeynovaApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp => new Reminders.ReminderService(
            sp.GetRequiredService<Reminders.IReminderStore>(), sp.GetService<TimeProvider>(), sp.GetService<Microsoft.Extensions.Logging.ILogger<Reminders.ReminderService>>()));
        services.AddSingleton<ICommandRegistry, CommandRegistry>();
        services.AddSingleton<CatalogRefresher>();
        services.AddSingleton<ApplicationCatalog>();
        services.AddSingleton<ISearchService, SearchService>();
        services.AddSingleton<InlineResultService>();
        services.AddSingleton<DeferredResultService>();
        services.AddSingleton<ApplicationOpener>();
        services.AddSingleton<ApplicationShortcutManager>();
        services.AddSingleton<IActionService, ActionService>();
        services.AddSingleton<LauncherHotkeyCoordinator>();
        services.AddSingleton<InstanceRequestHandler>();
        services.AddSingleton<Ai.IKeyCommandRunner, Ai.KeyCommandRunner>();
        services.AddSingleton<Ai.ApiKeyResolver>();
        services.AddSingleton<Ai.AiService>();
        services.AddSingleton<Conversion.ExchangeRates>();
        services.AddSingleton<Translation.Translator>();
        return services;
    }
}
