using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Application.Storage;
using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Application.Actions;

public enum ActionStatus
{
    Success,
    Cancelled,
    Failed,
}

public readonly record struct ActionOutcome(ActionStatus Status, string? Message = null, string? Query = null, StreamingDetailView? Page = null, IFormCommand? Form = null)
{
    public static ActionOutcome Done { get; } = new(ActionStatus.Success);

    public static ActionOutcome Cancelled { get; } = new(ActionStatus.Cancelled);

    public static ActionOutcome Failed(string message) => new(ActionStatus.Failed, message);

    public static ActionOutcome From(CommandResult result) => result.Status switch
    {
        CommandStatus.Success => new ActionOutcome(ActionStatus.Success, result.Message, result.Query, result.Page, result.Form),
        CommandStatus.Cancelled => Cancelled,
        _ => Failed(result.Message ?? "The command failed."),
    };
}

/// <summary>An action from the contextual action panel. The first action of a list is the primary one.</summary>
public sealed record ResultAction(
    string Id,
    string Title,
    string IconKey,
    Func<CancellationToken, Task<ActionOutcome>> Execute,
    bool HidesLauncher = true,
    Shortcut? Shortcut = null,
    bool AlwaysHidesLauncher = false);

public static class ActionIds
{
    public const string Open = "open";
    public const string OpenNewInstance = "open-new-instance";
    public const string RemoveShortcut = "remove-shortcut";
    public const string AssignShortcut = "assign-shortcut";
    public const string SetAlias = "set-alias";
    public const string RunAsAdministrator = "run-as-admin";
    public const string OpenLocation = "open-location";
    public const string CopyPath = "copy-path";
    public const string CopyName = "copy-name";
    public const string CopyId = "copy-id";
    public const string AddFavorite = "add-favorite";
    public const string RemoveFavorite = "remove-favorite";
    public const string RunCommand = "run-command";
}

public interface IActionService
{
    /// <summary>Actions supported for <paramref name="item"/> on this platform, primary first, secondary second.</summary>
    IReadOnlyList<ResultAction> GetActions(SearchItem item);
}

public sealed class ActionService(
    IApplicationLauncher launcher,
    ApplicationOpener opener,
    IClipboardService clipboard,
    ISettingsService settings,
    IUsageStore? usage = null) : IActionService
{
    public static Shortcut PrimaryShortcut { get; } = new(ShortcutModifiers.None, "Enter");

    private static readonly ShortcutModifiers ModKey =
        Shortcut.CurrentPlatform == KeyLabelPlatform.MacOS ? ShortcutModifiers.Meta : ShortcutModifiers.Control;

    public static Shortcut SecondaryShortcut { get; } = new(ModKey, "Enter");

    /// <summary>Ctrl/Cmd + D adds the selected result to favorites or removes it.</summary>
    public static Shortcut FavoriteShortcut { get; } = new(ModKey, "D");

    public IReadOnlyList<ResultAction> GetActions(SearchItem item)
    {
        var actions = item.Payload switch
        {
            AppEntry app => GetApplicationActions(app),
            IKeynovaCommand command => GetCommandActions(command),
            ListItem listItem => GetListItemActions(item, listItem),
            _ => [],
        };

        if (item.Kind == SearchItemKind.Result)
        {
            // Transient rows (a calculation, a file) can't be favorites.
            return AssignShortcuts(actions);
        }

        actions.Add(IsFavorite(item.Id)
            ? new ResultAction(ActionIds.RemoveFavorite, "Remove from Favorites", "star-off", ct => SetFavoriteAsync(item.Id, false, ct), HidesLauncher: false, Shortcut: FavoriteShortcut)
            : new ResultAction(ActionIds.AddFavorite, "Add to Favorites", "star", ct => SetFavoriteAsync(item.Id, true, ct), HidesLauncher: false, Shortcut: FavoriteShortcut));

        return AssignShortcuts(actions);
    }

    private static List<ResultAction> AssignShortcuts(List<ResultAction> actions)
    {
        for (var i = 0; i < actions.Count && i < 2; i++)
        {
            // An action with its own shortcut (the favorite toggle) keeps it.
            if (actions[i].Shortcut is not null)
            {
                continue;
            }

            actions[i] = actions[i] with { Shortcut = i == 0 ? PrimaryShortcut : SecondaryShortcut };
        }

        return actions;
    }

    private List<ResultAction> GetApplicationActions(AppEntry app)
    {
        var actions = new List<ResultAction>
        {
            new(ActionIds.Open, "Open Application", "open", ct => OpenAsync(app, new OpenOptions(PreferExisting), ct)),
        };

        if (launcher.CanElevate(app))
        {
            actions.Add(new ResultAction(ActionIds.RunAsAdministrator, "Run as Administrator", "shield", ct => OpenAsync(app, new OpenOptions(false, Elevated: true), ct)));
        }

        if (opener.CanActivateExisting && PreferExisting)
        {
            actions.Add(new ResultAction(ActionIds.OpenNewInstance, "Open New Instance", "plus", ct => OpenAsync(app, new OpenOptions(false), ct)));
        }

        if (launcher.CanRevealLocation(app))
        {
            actions.Add(new ResultAction(ActionIds.OpenLocation, "Open Application Location", "folder", async ct => ToOutcome(await launcher.RevealLocationAsync(app, ct).ConfigureAwait(false))));
        }

        var path = app.ExecutablePath ?? app.LaunchTarget;
        actions.Add(new ResultAction(ActionIds.CopyPath, "Copy Application Path", "copy", ct => CopyAsync(path, ct)));
        actions.Add(new ResultAction(ActionIds.CopyName, "Copy Application Name", "copy", ct => CopyAsync(app.DisplayName, ct)));

        // For keyboard bindings outside Keynova: keynova --run <application-id>
        actions.Add(new ResultAction(ActionIds.CopyId, "Copy Application ID", "copy", ct => CopyAsync(app.Id, ct)));

        if (settings.Current.Shortcuts.Applications.Any(a => a.ApplicationId == app.Id))
        {
            actions.Add(new ResultAction(ActionIds.RemoveShortcut, "Remove Global Shortcut", "keyboard-off", ct => RemoveShortcutAsync(app.Id, ct), HidesLauncher: false));
        }
        return actions;
    }

    private List<ResultAction> GetCommandActions(IKeynovaCommand command) =>
    [
        new(ActionIds.RunCommand, "Run Command", command.IconKey, async ct =>
        {
            var result = await command.ExecuteAsync(ct).ConfigureAwait(false);
            if (result.Status == CommandStatus.Success && usage is not null && settings.Current.General.TrackUsage)
            {
                usage.Record(ApplicationCatalog.ItemIdFor(command), DateTimeOffset.UtcNow);
            }

            return ToOutcome(result);
        }, command.HidesLauncher),
    ];

    private List<ResultAction> GetListItemActions(SearchItem searchItem, ListItem item) =>
        item.Actions
            .Select(a => new ResultAction(a.Id, a.Title, a.IconKey, async ct =>
            {
                var result = await a.Execute(ct).ConfigureAwait(false);

                // Opening an indexed row (a Quick Link, a settings page) counts towards ranking, like opening an application.
                if ((searchItem.Kind is SearchItemKind.Link or SearchItemKind.Setting) && a.HidesLauncher && result.Status == CommandStatus.Success
                    && usage is not null && settings.Current.General.TrackUsage)
                {
                    usage.Record(searchItem.Id, DateTimeOffset.UtcNow);
                }

                return ToOutcome(result);
            }, a.HidesLauncher || a.AlwaysHidesLauncher, AlwaysHidesLauncher: a.AlwaysHidesLauncher))
            .ToList();

    private bool PreferExisting => settings.Current.General.ActivationMode == ActivationMode.ActivateExisting;

    private async Task<ActionOutcome> OpenAsync(AppEntry app, OpenOptions options, CancellationToken cancellationToken) =>
        ToOutcome(await opener.OpenAsync(app, options, cancellationToken).ConfigureAwait(false));

    private async Task<ActionOutcome> RemoveShortcutAsync(string applicationId, CancellationToken cancellationToken)
    {
        await settings.UpdateAsync(
            s => s with { Shortcuts = s.Shortcuts with { Applications = s.Shortcuts.Applications.Where(a => a.ApplicationId != applicationId).ToArray() } },
            cancellationToken).ConfigureAwait(false);
        return new ActionOutcome(ActionStatus.Success, "Global shortcut removed.");
    }

    private async Task<ActionOutcome> CopyAsync(string text, CancellationToken cancellationToken)
    {
        await clipboard.SetTextAsync(text, cancellationToken).ConfigureAwait(false);
        return ActionOutcome.Done;
    }

    private bool IsFavorite(string itemId) => settings.Current.Favorites.Contains(itemId, StringComparer.Ordinal);

    private async Task<ActionOutcome> SetFavoriteAsync(string itemId, bool favorite, CancellationToken cancellationToken)
    {
        await settings.UpdateAsync(
            s => s with
            {
                Favorites = favorite
                    ? s.Favorites.Where(f => f != itemId).Append(itemId).ToArray()
                    : s.Favorites.Where(f => f != itemId).ToArray(),
            },
            cancellationToken).ConfigureAwait(false);
        return new ActionOutcome(ActionStatus.Success, favorite ? "Added to Favorites." : "Removed from Favorites.");
    }

    private static ActionOutcome ToOutcome(LaunchResult result) => result.Status switch
    {
        LaunchStatus.Success => ActionOutcome.Done,
        LaunchStatus.Cancelled => ActionOutcome.Cancelled,
        _ => ActionOutcome.Failed(result.Error ?? "The application could not be started."),
    };

    private static ActionOutcome ToOutcome(CommandResult result) => ActionOutcome.From(result);
}
