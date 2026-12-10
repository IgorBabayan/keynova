using Keynova.Application.Settings;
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
        return services;
    }
}
