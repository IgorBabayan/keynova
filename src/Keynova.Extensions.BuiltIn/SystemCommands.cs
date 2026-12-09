using Keynova.Application.Catalog;
using Keynova.Application.Launcher;
using Keynova.Extensions.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Extensions.BuiltIn;

/// <summary>Re-scans installed applications and rebuilds the search index.</summary>
public sealed class RebuildIndexCommand(CatalogRefresher catalog) : IKeynovaCommand
{
    public const string CommandId = "keynova.reindex";

    public string Id => CommandId;

    public string Title => "Rebuild Application Index";

    public string? Subtitle => "Keynova";

    public IReadOnlyList<string> Keywords { get; } = ["reindex", "refresh", "rescan", "applications"];

    public string IconKey => "refresh";

    public bool HidesLauncher => false;

    public async Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken)
    {
        var count = await catalog.RefreshAsync(cancellationToken).ConfigureAwait(false);
        return CommandResult.Success(count == 1 ? "Indexed 1 application." : $"Indexed {count} applications.");
    }
}

/// <summary>Stops the Keynova background process.</summary>
public sealed class QuitCommand(IAppLifetime lifetime) : IKeynovaCommand
{
    public const string CommandId = "keynova.quit";

    public string Id => CommandId;

    public string Title => "Quit Keynova";

    public string? Subtitle => "Keynova";

    public IReadOnlyList<string> Keywords { get; } = ["exit", "close", "stop"];

    public string IconKey => "power";

    public bool HidesLauncher => true;

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken)
    {
        lifetime.Shutdown();
        return Task.FromResult(CommandResult.Done);
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKeynovaBuiltInCommands(this IServiceCollection services)
    {
        services.AddSingleton<IKeynovaCommand, RebuildIndexCommand>();
        services.AddSingleton<IKeynovaCommand, QuitCommand>();
        return services;
    }
}
