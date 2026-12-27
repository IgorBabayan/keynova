using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>
/// "!g:keynova" searches Google, "!w:" Wikipedia, "!gpt:" asks ChatGPT once Ask AI is on. Typing "!" lists the shortcuts.
/// Runs on every keystroke: anything not starting with "!" returns at once without allocating.
/// </summary>
public sealed class SearchShortcutProvider(IShellService shell, IClipboardService clipboard, ISettingsService settings, AiAnswers answers) : IInlineResultProvider
{
    public const string ProviderId = "keynova.search-shortcuts";

    public string Id => ProviderId;

    public string Title => "Search Shortcuts";

    public string Description => "Type “!g:” and the text to search Google, “!w:” for Wikipedia, “!gpt:” to ask AI";

    public string IconKey => "search";

    /// <summary>Whether <paramref name="query"/> starts with a shortcut (one of these, or "!gt:"), so other fallbacks can stay quiet.</summary>
    public static bool Handles(KeynovaSettings current, string query) =>
        query.Length > 0
        && query[0] == SearchShortcuts.Bang
        && (HandlesShortcut(current, query) || TranslateProvider.Handles(current, query));

    private static bool HandlesShortcut(KeynovaSettings current, string query) =>
        !current.DisabledCommands.Contains(ProviderId, StringComparer.Ordinal)
        && SearchShortcuts.Match(current.SearchShortcuts, query) is { } match
        && IsAvailable(current, match.Shortcut);

    /// <summary>AI shortcuts work only while Ask AI is on and its command isn't turned off.</summary>
    public static bool IsAvailable(KeynovaSettings current, SearchShortcut shortcut) =>
        !shortcut.IsAi || (current.Ai.Enabled && !current.DisabledCommands.Contains(AskAiCommand.CommandId, StringComparer.Ordinal));

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        if (query.Length == 0 || query[0] != SearchShortcuts.Bang)
        {
            return [];
        }

        var current = settings.Current;
        if (SearchShortcuts.Match(current.SearchShortcuts, query) is { } match)
        {
            return IsAvailable(current, match.Shortcut) ? [new InlineResult(Item(current, match), InlinePlacement.Top)] : [];
        }

        return Suggestions(current, query);
    }

    /// <summary>"!" or "!wi" without the ":" yet: the shortcuts whose keyword starts with what is typed.</summary>
    private static List<InlineResult> Suggestions(KeynovaSettings current, string query)
    {
        var typed = query.AsSpan(1);
        if (typed.ContainsAny(SearchShortcuts.Separator, ' '))
        {
            return [];
        }

        var results = new List<InlineResult>();
        foreach (var shortcut in current.SearchShortcuts)
        {
            if (shortcut.Keyword.AsSpan().StartsWith(typed, StringComparison.OrdinalIgnoreCase) && IsAvailable(current, shortcut))
            {
                results.Add(new InlineResult(Suggestion(shortcut), InlinePlacement.Top));
            }
        }

        return results;
    }

    private static ListItem Suggestion(SearchShortcut shortcut) => new()
    {
        Id = $"search-shortcut-{shortcut.Id}",
        Title = shortcut.IsAi ? $"Ask {shortcut.Name}" : $"Search {shortcut.Name}",
        Subtitle = $"Type “{shortcut.Trigger}” and the text",
        IconKey = shortcut.IsAi ? "sparkle" : "search",
        Accessory = shortcut.Trigger,
        Actions = [Enter(shortcut)],
    };

    private static ItemAction Enter(SearchShortcut shortcut) =>
        new("enter-text", "Enter Text…", shortcut.IsAi ? "sparkle" : "search", _ => Task.FromResult(CommandResult.ReplaceQuery(shortcut.Trigger)), HidesLauncher: false);

    private ListItem Item(KeynovaSettings current, SearchShortcutMatch match)
    {
        var (shortcut, text) = match;
        var id = $"search-shortcut-{shortcut.Id}";
        if (text.Length == 0)
        {
            return Suggestion(shortcut);
        }

        if (shortcut.Ai is { } provider)
        {
            return new ListItem
            {
                Id = id,
                Title = $"Ask {shortcut.Name} “{Results.Shorten(text)}”",
                Subtitle = $"{AiSettings.ProviderName(provider)} · {current.Ai.For(provider).Model}",
                IconKey = "sparkle",
                Accessory = shortcut.Trigger,
                Actions = [new ItemAction("ask-ai", $"Ask {shortcut.Name}", "sparkle", _ => Task.FromResult(CommandResult.OpenPage(answers.Create(text, provider))), HidesLauncher: false)],
            };
        }

        if (LinkTemplates.Build(shortcut.Url, text) is not { } url)
        {
            // Normalized settings only hold valid templates; never offer a row that can't open.
            return Suggestion(shortcut);
        }

        return new ListItem
        {
            Id = id,
            Title = $"Search {shortcut.Name} for “{Results.Shorten(text)}”",
            Subtitle = url.Host,
            IconKey = "search",
            Accessory = shortcut.Trigger,
            Actions =
            [
                new ItemAction("search-web", $"Search {shortcut.Name}", "search", ct => Results.FromLaunch(shell.OpenUrlAsync(url, ct))),
                new ItemAction("copy-url", "Copy URL", "copy", ct => Results.CopyAsync(clipboard, url.AbsoluteUri, ct)),
            ],
        };
    }
}
