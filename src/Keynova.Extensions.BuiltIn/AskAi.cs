using Keynova.Application.Ai;
using Keynova.Application.Launcher;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>Builds the page an AI answer is written on, with what can be done with the answer.</summary>
public sealed class AiAnswers(AiService ai, IClipboardService clipboard, ISettingsWindow settingsWindow, IPasteService? paste = null)
{
    /// <summary>The answer page; <paramref name="provider"/> is the one asked, the one chosen in Settings when null.</summary>
    public StreamingDetailView Create(string prompt, AiProvider? provider = null)
    {
        var asked = provider ?? ai.Provider;
        return new StreamingDetailView
        {
            Title = Results.Shorten(prompt, 90),
            Metadata = [new DetailMetadata("Model", ai.ModelOf(asked)), new DetailMetadata("Provider", AiSettings.ProviderName(asked))],
            Stream = ct => ai.AskAsync(prompt, provider, ct),
            Actions = answer => Actions(prompt, provider, answer),
        };
    }

    private List<ItemAction> Actions(string prompt, AiProvider? provider, string answer)
    {
        var actions = new List<ItemAction>();
        var text = answer.Trim();
        if (text.Length > 0)
        {
            actions.Add(new ItemAction("copy-answer", "Copy Answer", "copy", ct => Results.CopyAsync(clipboard, text, ct)));
            if (paste is { IsSupported: true } service)
            {
                actions.Add(new ItemAction("paste-answer", "Paste Answer", "clipboard", async ct =>
                {
                    await clipboard.SetTextAsync(text, ct).ConfigureAwait(false);
                    return await Results.FromLaunch(service.PasteAsync(ct)).ConfigureAwait(false);
                }, AlwaysHidesLauncher: true));
            }
        }

        actions.Add(new ItemAction("ask-again", "Ask Again", "refresh", _ => Task.FromResult(CommandResult.OpenPage(Create(prompt, provider))), HidesLauncher: false));
        actions.Add(new ItemAction("copy-question", "Copy Question", "copy", ct => Results.CopyAsync(clipboard, prompt, ct)));
        actions.Add(new ItemAction("ai-settings", "Open AI Settings", "settings", _ =>
        {
            settingsWindow.Show();
            return Task.FromResult(CommandResult.Done);
        }));
        return actions;
    }
}

/// <summary>"Ask AI": a question in a form, answered on a page as it's written.</summary>
public sealed class AskAiCommand(AiAnswers answers) : IFormCommand
{
    public const string CommandId = "keynova.ask-ai";

    public string Id => CommandId;

    public string Title => "Ask AI";

    public string? Subtitle => "ChatGPT or Claude, with your API key";

    public IReadOnlyList<string> Keywords { get; } = ["ai", "chatgpt", "claude", "openai", "anthropic", "gpt", "question", "assistant"];

    public string IconKey => "sparkle";

    public bool HidesLauncher => false;

    public FormView Form { get; } = new("Ask AI",
    [
        new FormField
        {
            Id = "prompt",
            Label = "Question",
            Kind = FormFieldKind.MultilineText,
            Required = true,
            Placeholder = "Ask anything",
            MaxLength = AiService.MaxPromptLength,
            Info = "Ctrl+Enter (⌘+Enter on a Mac) asks. Set up the provider and key in Settings → Extensions → Ask AI.",
        },
    ], "Ask");

    /// <summary>Run without the form (the command line): there is no question to ask.</summary>
    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Ask AI needs a question: open it in the launcher."));

    public Task<CommandResult> SubmitAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        var prompt = values.GetValueOrDefault("prompt")?.Trim() ?? string.Empty;
        return Task.FromResult(prompt.Length == 0 ? CommandResult.Failed("Type a question first.") : CommandResult.OpenPage(answers.Create(prompt)));
    }
}

/// <summary>"Ask AI about …" at the bottom of every search, once Ask AI is turned on. Builds a row only; nothing is sent until it's chosen.</summary>
public sealed class AskAiProvider(ISettingsService settings, AiAnswers answers) : IInlineResultProvider
{
    public const string ProviderId = "keynova.ask-ai-search";
    public const int MinQueryLength = 3;

    public string Id => ProviderId;

    public string Title => "Ask AI About the Search";

    public string Description => "Offers to ask AI whatever you type, once Ask AI is set up";

    public string IconKey => "sparkle";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        var ai = settings.Current.Ai;
        if (!ai.Enabled || !ai.OfferForSearches || query.Length < MinQueryLength || SearchShortcutProvider.Handles(settings.Current, query))
        {
            return [];
        }

        return
        [
            new InlineResult(new ListItem
            {
                Id = "ask-ai",
                Title = $"Ask {AiSettings.ProviderName(ai.Provider)} “{Results.Shorten(query)}”",
                IconKey = IconKey,
                Accessory = "Ask AI",
                Actions = [new ItemAction("ask-ai", "Ask AI", IconKey, _ => Task.FromResult(CommandResult.OpenPage(answers.Create(query))), HidesLauncher: false)],
            }, InlinePlacement.Fallback),
        ];
    }
}
