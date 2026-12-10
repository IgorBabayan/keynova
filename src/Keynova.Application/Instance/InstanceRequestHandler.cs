using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Launcher;
using Keynova.Application.Settings;
using Keynova.Domain.Applications;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;

namespace Keynova.Application.Instance;

/// <summary>Carries out command-line requests inside the running Keynova process.</summary>
public sealed class InstanceRequestHandler(
    ILauncherController launcher,
    ApplicationCatalog catalog,
    ApplicationOpener opener,
    ISettingsService settings,
    ICommandRegistry commands,
    IAppLifetime lifetime,
    ISettingsWindow settingsWindow,
    ILogger<InstanceRequestHandler> logger,
    ICommandPresenter? presenter = null)
{
    /// <summary>How long --run waits for the first index after a cold start.</summary>
    public static TimeSpan IndexWait { get; set; } = TimeSpan.FromSeconds(15);

    public async Task<InstanceReply> HandleAsync(InstanceRequest request, CancellationToken cancellationToken)
    {
        logger.LogInformation("Handling request {Action} {Argument}", request.Action, request.Argument);
        try
        {
            switch (request.Action)
            {
                case InstanceAction.Start:
                case InstanceAction.Show:
                    launcher.Show();
                    return InstanceReply.Done;
                case InstanceAction.Toggle:
                    launcher.Toggle();
                    return InstanceReply.Done;
                case InstanceAction.Hide:
                    launcher.Hide();
                    return InstanceReply.Done;
                case InstanceAction.Quit:
                    lifetime.Shutdown();
                    return InstanceReply.Done;
                case InstanceAction.Reindex:
                    var count = await catalog.RefreshAsync(cancellationToken).ConfigureAwait(false);
                    return new InstanceReply(true, $"Indexed {count} applications.");
                case InstanceAction.Run:
                    return await RunApplicationAsync(request.Argument ?? string.Empty, cancellationToken).ConfigureAwait(false);
                case InstanceAction.Command:
                    return await RunCommandAsync(request.Argument ?? string.Empty, cancellationToken).ConfigureAwait(false);
                case InstanceAction.Settings:
                    settingsWindow.Show();
                    return InstanceReply.Done;
                default:
                    return InstanceReply.Fail($"'{request.Action}' cannot be sent to a running Keynova.");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Request {Action} failed", request.Action);
            return InstanceReply.Fail(ex.Message);
        }
    }

    /// <summary>
    /// Finds an application by its identifier (as copied with "Copy Application ID"), its search item id,
    /// or — when unambiguous — its exact display name.
    /// </summary>
    public static AppEntry? FindApplication(IReadOnlyList<AppEntry> applications, string idOrName)
    {
        var key = idOrName.Trim();
        if (key.StartsWith(ApplicationCatalog.ApplicationIdPrefix, StringComparison.Ordinal))
        {
            key = key[ApplicationCatalog.ApplicationIdPrefix.Length..];
        }

        // Linux users know apps by their desktop file: "firefox" and "firefox.desktop" both find "xdg:firefox.desktop".
        string[] ids = [key, "xdg:" + key, "xdg:" + key + ".desktop"];
        var byId = applications.FirstOrDefault(a => ids.Any(id => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)));
        if (byId is not null)
        {
            return byId;
        }

        var byName = applications.Where(a => string.Equals(a.DisplayName, key, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return byName.Count == 1 ? byName[0] : null;
    }

    private async Task<InstanceReply> RunApplicationAsync(string idOrName, CancellationToken cancellationToken)
    {
        if (!catalog.HasIndexedOnce)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(IndexWait);
            try
            {
                await catalog.WhenIndexedAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return InstanceReply.Fail("Applications are still being indexed. Try again in a moment.");
            }
        }

        var app = FindApplication(catalog.Applications, idOrName);
        if (app is null)
        {
            return InstanceReply.Fail($"No application matches '{idOrName}'. Use \"Copy Application ID\" in the action panel to get its identifier.");
        }

        var preferExisting = settings.Current.General.ActivationMode == ActivationMode.ActivateExisting;
        var result = await opener.OpenAsync(app, new OpenOptions(preferExisting), cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            LaunchStatus.Success => new InstanceReply(true, $"Started {app.DisplayName}."),
            LaunchStatus.Cancelled => InstanceReply.Fail($"Starting {app.DisplayName} was cancelled."),
            _ => InstanceReply.Fail(result.Error ?? $"Couldn't start {app.DisplayName}."),
        };
    }

    private async Task<InstanceReply> RunCommandAsync(string id, CancellationToken cancellationToken)
    {
        var key = id.StartsWith(ApplicationCatalog.CommandIdPrefix, StringComparison.Ordinal) ? id[ApplicationCatalog.CommandIdPrefix.Length..] : id;
        if (commands.Find(key) is { } disabledCommand && settings.Current.DisabledCommands.Contains(disabledCommand.Id))
        {
            return InstanceReply.Fail($"The command '{disabledCommand.Id}' is turned off in Settings → Extensions.");
        }

        if (commands.Find(key) is not { } command)
        {
            var known = string.Join(", ", commands.Commands.Select(c => c.Id));
            return InstanceReply.Fail($"Unknown command '{id}'. Available: {known}.");
        }

        if (!command.IsAvailable)
        {
            return InstanceReply.Fail(command.UnavailableReason ?? $"'{command.Title}' is not available on this platform yet.");
        }

        if (command is IListCommand or IDetailCommand or IFormCommand || command.Confirmation is not null)
        {
            // Lists, pages and forms are shown in the launcher; anything that needs confirmation is never run blind.
            if (presenter is null)
            {
                return InstanceReply.Fail($"'{command.Title}' can only be used from the launcher.");
            }

            presenter.Present(command);
            return new InstanceReply(true, command.Confirmation is null
                ? $"Opened {command.Title} in the launcher."
                : $"Confirm {command.Title} in the launcher.");
        }

        var result = await command.ExecuteAsync(cancellationToken).ConfigureAwait(false);
        return new InstanceReply(result.Status == CommandStatus.Success, result.Message);
    }
}
