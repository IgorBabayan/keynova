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

/// <summary>Opens the settings window.</summary>
public sealed class OpenSettingsCommand(ISettingsWindow settingsWindow) : IKeynovaCommand
{
    public const string CommandId = "keynova.settings";

    public string Id => CommandId;

    public string Title => "Open Settings";

    public string? Subtitle => "Keynova";

    public IReadOnlyList<string> Keywords { get; } = ["preferences", "options", "configure", "settings"];

    public string IconKey => "settings";

    public bool HidesLauncher => true;

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken)
    {
        settingsWindow.Show();
        return Task.FromResult(CommandResult.Done);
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
        services.AddSingleton<IKeynovaCommand, OpenSettingsCommand>();
        services.AddSingleton<IKeynovaCommand, RebuildIndexCommand>();
        services.AddSingleton<IKeynovaCommand, ToggleLaunchAtLoginCommand>();
        services.AddSingleton<IKeynovaCommand, QuitCommand>();

        services.AddSingleton<IKeynovaCommand, SearchFilesCommand>();
        services.AddSingleton<IKeynovaCommand, ClipboardHistoryCommand>();
        services.AddSingleton<IKeynovaCommand, SystemInformationCommand>();
        services.AddSingleton<IKeynovaCommand>(sp => new KillProcessCommand(
            sp.GetRequiredService<Keynova.Platform.Abstractions.IProcessService>(),
            sp.GetRequiredService<Keynova.Platform.Abstractions.IClipboardService>(),
            () => sp.GetRequiredService<Keynova.Application.Catalog.ApplicationCatalog>().Applications));
        services.AddSingleton<IKeynovaCommand>(sp => new SwitchWindowsCommand(
            sp.GetRequiredService<Keynova.Platform.Abstractions.IWindowSwitcherService>(),
            () => sp.GetRequiredService<Keynova.Application.Catalog.ApplicationCatalog>().Applications));
        services.AddSingleton<AiAnswers>();
        services.AddSingleton<IKeynovaCommand, AskAiCommand>();
        foreach (var action in Enum.GetValues<Keynova.Platform.Abstractions.PowerAction>())
        {
            services.AddSingleton<IKeynovaCommand>(sp => new PowerCommand(action, sp.GetRequiredService<Keynova.Platform.Abstractions.ISystemPowerService>()));
        }

        services.AddSingleton<IInlineResultProvider, CalculatorProvider>();
        services.AddSingleton<IInlineResultProvider, UnitConverterProvider>();
        services.AddSingleton<IInlineResultProvider, CurrencyConverterProvider>();
        services.AddSingleton<IInlineResultProvider, EmojiShortcodeProvider>();
        services.AddSingleton<IInlineResultProvider, ReminderProvider>();
        services.AddSingleton<IInlineResultProvider, ColorProvider>();
        services.AddSingleton<IInlineResultProvider, OpenTypedTargetProvider>();
        services.AddSingleton<IInlineResultProvider, SearchShortcutProvider>();
        services.AddSingleton<IInlineResultProvider, TranslateProvider>();
        services.AddSingleton<IInlineResultProvider, QuickLinkQueryProvider>();
        services.AddSingleton<IInlineResultProvider, WebSearchProvider>();
        services.AddSingleton<IInlineResultProvider, AskAiProvider>();
        services.AddSingleton<Keynova.Application.Catalog.IItemSource, QuickLinkSource>();
        services.AddSingleton(sp => new SnippetPaster(
            sp.GetRequiredService<Keynova.Platform.Abstractions.IClipboardService>(), sp.GetService<Keynova.Platform.Abstractions.IPasteService>(), sp.GetService<TimeProvider>()));
        services.AddSingleton<Keynova.Application.Catalog.IItemSource, SnippetSource>();
        services.AddSingleton<IKeynovaCommand, SearchSnippetsCommand>();
        services.AddSingleton<IKeynovaCommand, CreateSnippetCommand>();
        services.AddSingleton(sp => new EmojiLibrary(
            sp.GetRequiredService<Keynova.Platform.Abstractions.IClipboardService>(), sp.GetRequiredService<Keynova.Application.Settings.ISettingsService>(),
            sp.GetService<Keynova.Platform.Abstractions.IPasteService>(), sp.GetService<Keynova.Application.Storage.IUsageStore>(), sp.GetService<TimeProvider>()));
        services.AddSingleton<IKeynovaCommand, SearchEmojiCommand>();
        services.AddSingleton<SystemSettingsLibrary>();
        services.AddSingleton<IKeynovaCommand, SearchSystemSettingsCommand>();
        services.AddSingleton<Keynova.Application.Catalog.IItemSource, SystemSettingsSource>();

        services.AddSingleton<FileIndex>();
        services.AddSingleton<IDeferredResultProvider, FileResultProvider>();
        services.AddSingleton<ClipboardHistory>();
        services.AddHostedService<ClipboardHistoryStarter>();
        services.AddHostedService<RemindersStarter>();
        services.AddSingleton<IKeynovaCommand, TimersCommand>();
        return services;
    }
}

/// <summary>Turns launching Keynova at sign-in on or off; the OS registration is the source of truth.</summary>
public sealed class ToggleLaunchAtLoginCommand(Keynova.Platform.Abstractions.IAutoStartService autoStart) : IKeynovaCommand
{
    public const string CommandId = "keynova.toggle-launch-at-login";

    public string Id => CommandId;

    public string Title => "Toggle Launch at Login";

    public string? Subtitle => "Keynova";

    public IReadOnlyList<string> Keywords { get; } = ["startup", "autostart", "login", "boot", "sign in"];

    public string IconKey => "power";

    public bool HidesLauncher => false;

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken)
    {
        if (!autoStart.IsSupported)
        {
            return Task.FromResult(CommandResult.Failed("Launch at login is not available on this platform yet."));
        }

        try
        {
            var enable = !autoStart.IsEnabled();
            autoStart.SetEnabled(enable);
            if (autoStart.IsEnabled() != enable)
            {
                return Task.FromResult(CommandResult.Failed("The startup setting could not be changed."));
            }

            return Task.FromResult(CommandResult.Success(enable
                ? "Keynova will start in the background when you sign in."
                : "Keynova will no longer start when you sign in."));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or PlatformNotSupportedException)
        {
            return Task.FromResult(CommandResult.Failed($"The startup setting could not be changed: {ex.Message}"));
        }
    }
}
