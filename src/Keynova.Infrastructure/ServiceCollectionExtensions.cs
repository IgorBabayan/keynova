using Keynova.Application.Settings;
using Keynova.Application.Storage;
using Keynova.Infrastructure.Storage;
using Keynova.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKeynovaInfrastructure(this IServiceCollection services, AppPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton<Keynova.Application.Launcher.IAppDirectories>(paths);
        services.AddSingleton<JsonSettingsService>();
        services.AddSingleton<ISettingsService>(sp => sp.GetRequiredService<JsonSettingsService>());
        services.AddSingleton<KeynovaDatabase>();
        services.AddSingleton<Keynova.Application.Updates.IUpdateChecker, Updates.GitHubUpdateChecker>();
        services.AddSingleton<Keynova.Application.Updates.IUpdateInstaller>(_ => new Updates.GitHubUpdateInstaller());
        services.AddSingleton(sp => new Keynova.Application.Updates.UpdateService(
            sp.GetRequiredService<Keynova.Application.Updates.IUpdateChecker>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<Keynova.Application.Updates.IUpdateInstaller>(),
            sp.GetService<Keynova.Application.Launcher.IAppLifetime>()));
        services.AddSingleton<Keynova.Application.Ai.IAiClient, Ai.AiClient>();
        services.AddSingleton<Keynova.Application.Ai.IKeePassXCClient, Ai.KeePassXCClient>();
        services.AddSingleton<Keynova.Application.Conversion.IExchangeRateSource>(_ => new Conversion.ExchangeRateApiSource(paths));
        services.AddSingleton<Keynova.Application.Translation.ITranslationSource>(_ => new Translation.GoogleTranslateSource());
        services.AddSingleton<Keynova.Application.Reminders.IReminderStore>(_ => new Reminders.JsonReminderStore(paths));
        services.AddHostedService<Updates.UpdateScheduler>();
        services.AddHostedService<Logging.LogLevelSync>();
        services.AddSingleton<IUsageStore>(sp => sp.GetRequiredService<KeynovaDatabase>());
        services.AddSingleton<IAliasStore>(sp => sp.GetRequiredService<KeynovaDatabase>());
        services.AddSingleton<IApplicationCache>(sp => sp.GetRequiredService<KeynovaDatabase>());
        return services;
    }
}
