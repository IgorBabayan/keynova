using System.Text.Json;
using System.Text.Json.Nodes;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.Hosting;

/// <summary>
/// Turns an extension's manifest commands into Keynova commands that call the extension's program, and its JSON
/// answers into lists, detail pages and results. Answers are checked and size-limited; anything malformed is an error
/// shown in the launcher, never a crash.
/// </summary>
public static class ExternalCommands
{
    /// <summary>How long a list search may take before the launcher reports the extension as not answering.</summary>
    public static TimeSpan SearchTimeout { get; internal set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a command, action, page or form submission may take.</summary>
    public static TimeSpan RunTimeout { get; internal set; } = TimeSpan.FromSeconds(30);
    private const int MaxItems = 500;

    public static string CommandId(string extensionId, string commandId) => $"ext.{extensionId}.{commandId}";

    public static IKeynovaCommand Create(ExtensionHost host, ExtensionCommandManifest command, IClipboardService clipboard, IShellService shell)
    {
        var context = new Context(host, command, clipboard, shell);
        return command.Mode switch
        {
            CommandMode.List => new ListCommand(context),
            CommandMode.Detail => new DetailCommand(context),
            CommandMode.Form => new FormCommand(context),
            _ => new ActionCommand(context),
        };
    }

    internal sealed record Context(ExtensionHost Host, ExtensionCommandManifest Command, IClipboardService Clipboard, IShellService Shell)
    {
        public JsonObject Parameters(params (string Key, JsonNode? Value)[] values)
        {
            var parameters = new JsonObject { ["command"] = Command.Id };
            foreach (var (key, value) in values)
            {
                parameters[key] = value;
            }

            return parameters;
        }

        public async Task<CommandResult> RunAsync(string method, JsonObject parameters, CancellationToken cancellationToken)
        {
            try
            {
                return ToResult(await Host.RequestAsync(method, parameters, RunTimeout, cancellationToken).ConfigureAwait(false));
            }
            catch (ExtensionException ex)
            {
                return CommandResult.Failed(ex.Message);
            }
        }
    }

    private abstract class ExternalCommand(Context context) : IKeynovaCommand
    {
        protected Context Context { get; } = context;

        public string Id => CommandId(Context.Host.Manifest.Id, Context.Command.Id);

        public string Title => Context.Command.Title;

        public string? Subtitle => Context.Command.Subtitle ?? Context.Host.Manifest.Name;

        public IReadOnlyList<string> Keywords => Context.Command.Keywords;

        public string IconKey => Context.Command.IconKey;

        public bool HidesLauncher => Context.Command.HidesLauncher;

        public virtual Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
            Context.RunAsync("command/run", Context.Parameters(), cancellationToken);
    }

    private sealed class ActionCommand(Context context) : ExternalCommand(context);

    private sealed class ListCommand(Context context) : ExternalCommand(context), IListCommand
    {
        private string _empty = "Nothing found.";

        public string Placeholder => Context.Command.Placeholder ?? $"Search {Context.Command.Title}…";

        public string EmptyMessage => _empty;

        public async ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken)
        {
            var result = await Context.Host.RequestAsync("list/search", Context.Parameters(("query", query)), SearchTimeout, cancellationToken).ConfigureAwait(false);
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("emptyMessage", out var empty) && empty.ValueKind == JsonValueKind.String)
            {
                _empty = ExtensionProcess.Truncate(empty.GetString()!, 120);
            }

            return ParseSections(result, Context);
        }
    }

    private sealed class DetailCommand(Context context) : ExternalCommand(context), IDetailCommand
    {
        public async ValueTask<DetailView> LoadAsync(CancellationToken cancellationToken)
        {
            var result = await Context.Host.RequestAsync("detail/load", Context.Parameters(), RunTimeout, cancellationToken).ConfigureAwait(false);
            return ParseDetail(result, Context, itemId: null) ?? throw new ExtensionException($"{Context.Host.Manifest.Name} sent an empty page.");
        }
    }

    private sealed class FormCommand(Context context) : ExternalCommand(context), IFormCommand
    {
        public FormView Form => Context.Command.Form!;

        public Task<CommandResult> SubmitAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
        {
            if (Form.Validate(values) is { } problem)
            {
                return Task.FromResult(CommandResult.Failed(problem));
            }

            var json = new JsonObject();
            foreach (var (key, value) in values)
            {
                json[key] = value;
            }

            return Context.RunAsync("form/submit", Context.Parameters(("values", json)), cancellationToken);
        }
    }

    /// <summary>{"message"}, {"error"} or {"query"} → a command result.</summary>
    internal static CommandResult ToResult(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
        {
            return CommandResult.Done;
        }

        if (Text(result, "error", 300) is { } error)
        {
            return CommandResult.Failed(error);
        }

        if (Text(result, "query", 500) is { } query)
        {
            return CommandResult.ReplaceQuery(query);
        }

        return Text(result, "message", 300) is { } message ? CommandResult.Success(message) : CommandResult.Done;
    }

    internal static IReadOnlyList<ListSection> ParseSections(JsonElement result, Context context)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("sections", out var sections) || sections.ValueKind != JsonValueKind.Array)
        {
            throw new ExtensionException($"{context.Host.Manifest.Name} sent a list Keynova can't read.");
        }

        var count = 0;
        var parsed = new List<ListSection>();
        foreach (var section in sections.EnumerateArray())
        {
            if (section.ValueKind != JsonValueKind.Object || !section.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var rows = new List<ListItem>();
            foreach (var item in items.EnumerateArray())
            {
                if (count++ >= MaxItems)
                {
                    break;
                }

                if (ParseItem(item, context) is { } row)
                {
                    rows.Add(row);
                }
            }

            parsed.Add(new ListSection(Text(section, "title", 80), rows));
        }

        return parsed;
    }

    private static ListItem? ParseItem(JsonElement item, Context context)
    {
        if (item.ValueKind != JsonValueKind.Object || Text(item, "id", 200) is not { } id || Text(item, "title", 200) is not { } title)
        {
            return null;
        }

        return new ListItem
        {
            Id = $"{CommandId(context.Host.Manifest.Id, context.Command.Id)}:{id}",
            Title = title,
            Subtitle = Text(item, "subtitle", 200),
            IconKey = Text(item, "icon", 40) ?? "dot",
            Accessory = Text(item, "accessory", 40),
            Actions = ParseActions(item, context, id),
            Detail = item.TryGetProperty("detail", out var detail) ? ParseDetail(detail, context, id) : null,
        };
    }

    internal static DetailView? ParseDetail(JsonElement detail, Context context, string? itemId)
    {
        if (detail.ValueKind != JsonValueKind.Object || Text(detail, "title", 200) is not { } title)
        {
            return null;
        }

        var metadata = new List<DetailMetadata>();
        if (detail.TryGetProperty("metadata", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in entries.EnumerateArray().Take(30))
            {
                if (entry.ValueKind == JsonValueKind.Object && Text(entry, "label", 60) is { } label && Text(entry, "value", 300) is { } value)
                {
                    metadata.Add(new DetailMetadata(label, value));
                }
            }
        }

        return new DetailView
        {
            Title = title,
            Text = Text(detail, "text", 200_000) ?? string.Empty,
            Monospace = detail.TryGetProperty("monospace", out var mono) && mono.ValueKind == JsonValueKind.True,
            Metadata = metadata,
            Actions = ParseActions(detail, context, itemId),
        };
    }

    /// <summary>
    /// Actions: "copy" and "open-url" are done by Keynova (with the matching permission); "callback" asks the
    /// extension to run it.
    /// </summary>
    private static IReadOnlyList<ItemAction> ParseActions(JsonElement owner, Context context, string? itemId)
    {
        if (!owner.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<ItemAction>();
        foreach (var action in actions.EnumerateArray().Take(20))
        {
            if (action.ValueKind != JsonValueKind.Object || Text(action, "id", 80) is not { } id || Text(action, "title", 80) is not { } title)
            {
                continue;
            }

            var icon = Text(action, "icon", 40);
            var hides = !action.TryGetProperty("hidesLauncher", out var h) || h.ValueKind != JsonValueKind.False;
            switch (Text(action, "type", 20) ?? "callback")
            {
                case "copy" when Text(action, "text", 1_000_000) is { } text:
                    result.Add(new ItemAction(id, title, icon ?? "copy", async ct =>
                    {
                        if (!context.Host.Manifest.Permissions.Contains(ExtensionPermission.Clipboard))
                        {
                            return CommandResult.Failed($"{context.Host.Manifest.Name} doesn't have permission to copy to the clipboard.");
                        }

                        await context.Clipboard.SetTextAsync(text, ct).ConfigureAwait(false);
                        return CommandResult.Success("Copied to the clipboard.");
                    }, HidesLauncher: hides));
                    break;
                case "open-url" when Text(action, "url", 8_000) is { } url:
                    result.Add(new ItemAction(id, title, icon ?? "globe", async ct =>
                    {
                        if (!context.Host.Manifest.Permissions.Contains(ExtensionPermission.OpenUrls))
                        {
                            return CommandResult.Failed($"{context.Host.Manifest.Name} doesn't have permission to open links.");
                        }

                        var opened = await context.Shell.OpenUrlAsync(ExtensionHost.WebUrl(url), ct).ConfigureAwait(false);
                        return opened.Status == LaunchStatus.Success ? CommandResult.Done : CommandResult.Failed(opened.Error ?? "The link didn't open.");
                    }, HidesLauncher: hides));
                    break;
                case "callback":
                    result.Add(new ItemAction(id, title, icon ?? "command", ct =>
                        context.RunAsync("action/run", context.Parameters(("item", itemId), ("action", id)), ct), HidesLauncher: hides));
                    break;
            }
        }

        return result;
    }

    private static string? Text(JsonElement owner, string name, int maxLength) =>
        owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? ExtensionProcess.Truncate(text, maxLength)
            : null;
}
