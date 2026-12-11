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
    /// <param name="history">Earlier exchanges of this conversation, sent with the question; empty for a new one.</param>
    /// <param name="copiedText">Text the question is about (the clipboard's), sent set apart from the question.</param>
    public StreamingDetailView Create(string prompt, AiProvider? provider = null, IReadOnlyList<AiTurn>? history = null, string? copiedText = null)
    {
        var asked = provider ?? ai.Provider;
        var earlier = history ?? [];
        var metadata = new List<DetailMetadata> { new("Model", ai.ModelOf(asked)), new("Provider", AiSettings.ProviderName(asked)) };
        if (earlier.Count > 0)
        {
            metadata.Add(new DetailMetadata("Conversation", $"Follow-up {earlier.Count}"));
        }

        if (copiedText is not null)
        {
            metadata.Add(new DetailMetadata("Context", $"Copied text · {copiedText.Trim().Length:N0} characters"));
        }

        return new StreamingDetailView
        {
            Title = Results.Shorten(prompt, 90),
            Metadata = metadata,
            Stream = ct => ai.AskAsync(Sent(prompt, copiedText), provider, earlier, ct),
            Actions = answer => Actions(prompt, provider, earlier, copiedText, answer),
        };
    }

    /// <summary>Asks about what's on the clipboard; says so when there is nothing to ask about.</summary>
    public async Task<CommandResult> AskAboutCopiedTextAsync(string prompt, AiProvider? provider, CancellationToken cancellationToken)
    {
        var copied = await clipboard.GetTextAsync(cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(copied)
            ? CommandResult.Failed("There's no copied text. Copy some text first, then ask.")
            : CommandResult.OpenPage(Create(prompt, provider, copiedText: copied));
    }

    /// <summary>"You: …" and "Claude: …" for every exchange, for pasting elsewhere.</summary>
    public static string Transcript(IReadOnlyList<AiTurn> turns, string providerName)
    {
        var text = new System.Text.StringBuilder();
        foreach (var turn in turns)
        {
            if (text.Length > 0)
            {
                text.Append("\n\n");
            }

            text.Append("You: ").Append(turn.Question.Trim()).Append("\n\n").Append(providerName).Append(": ").Append(turn.Answer.Trim());
        }

        return text.ToString();
    }

    // Throws for copied text that is too long; inside the stream, so the page shows why.
    private static string Sent(string prompt, string? copiedText) => copiedText is null ? prompt : AiService.WithCopiedText(prompt, copiedText);

    private List<ItemAction> Actions(string prompt, AiProvider? provider, IReadOnlyList<AiTurn> history, string? copiedText, string answer)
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

            // The whole conversation so far, this answer included: the follow-up is asked in its context.
            IReadOnlyList<AiTurn> conversation = [.. history, new AiTurn(Sent(prompt, copiedText), text)];
            actions.Add(new ItemAction("follow-up", "Ask Follow-up", "sparkle",
                _ => Task.FromResult(CommandResult.OpenForm(new AskAiFollowUpCommand(this, provider, conversation, prompt))), HidesLauncher: false));
            if (history.Count > 0)
            {
                var name = AiSettings.ProviderName(provider ?? ai.Provider);
                actions.Add(new ItemAction("copy-conversation", "Copy Conversation", "copy", ct => Results.CopyAsync(clipboard, Transcript(conversation, name), ct)));
            }
        }

        actions.Add(new ItemAction("ask-again", "Ask Again", "refresh", _ => Task.FromResult(CommandResult.OpenPage(Create(prompt, provider, history, copiedText))), HidesLauncher: false));
        actions.Add(new ItemAction("copy-question", "Copy Question", "copy", ct => Results.CopyAsync(clipboard, prompt, ct)));
        actions.Add(new ItemAction("ai-settings", "Open AI Settings", "settings", _ =>
        {
            settingsWindow.Show();
            return Task.FromResult(CommandResult.Done);
        }));
        return actions;
    }
}

/// <summary>
/// The question form for a follow-up, opened from an answer page. Not in the search: it only exists for its conversation.
/// </summary>
public sealed class AskAiFollowUpCommand(AiAnswers answers, AiProvider? provider, IReadOnlyList<AiTurn> conversation, string previousQuestion) : IFormCommand
{
    public const string CommandId = "keynova.ask-ai-follow-up";

    public string Id => CommandId;

    public string Title => "Ask Follow-up";

    public string? Subtitle => "Ask AI";

    public IReadOnlyList<string> Keywords => [];

    public string IconKey => "sparkle";

    public bool HidesLauncher => false;

    /// <summary>Everything asked and answered so far, oldest first.</summary>
    public IReadOnlyList<AiTurn> Conversation => conversation;

    public FormView Form { get; } = new($"Follow-up to “{Results.Shorten(previousQuestion, 60)}”",
    [
        new FormField
        {
            Id = "prompt",
            Label = "Follow-up",
            Kind = FormFieldKind.MultilineText,
            Required = true,
            Placeholder = "Ask more about it",
            MaxLength = AiService.MaxPromptLength,
            Info = (conversation.Count == 1 ? "The question and answer before it are sent too" : $"The {conversation.Count} questions and answers before it are sent too")
                + $" (the latest {AiService.MaxHistoryTurns} at most). Ctrl+Enter (⌘+Enter on a Mac) asks.",
        },
    ], "Ask");

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("A follow-up is asked from an answer."));

    public Task<CommandResult> SubmitAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        var prompt = values.GetValueOrDefault("prompt")?.Trim() ?? string.Empty;
        return Task.FromResult(prompt.Length == 0
            ? CommandResult.Failed("Type a follow-up first.")
            : CommandResult.OpenPage(answers.Create(prompt, provider, conversation)));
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
        new FormField
        {
            Id = "include-copied",
            Label = "Include the copied text",
            Kind = FormFieldKind.Checkbox,
            DefaultValue = "false",
            Info = "Sends the text on the clipboard with the question, to summarize, translate or explain it.",
        },
    ], "Ask");

    /// <summary>Run without the form (the command line): there is no question to ask.</summary>
    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Ask AI needs a question: open it in the launcher."));

    public Task<CommandResult> SubmitAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        var prompt = values.GetValueOrDefault("prompt")?.Trim() ?? string.Empty;
        if (prompt.Length == 0)
        {
            return Task.FromResult(CommandResult.Failed("Type a question first."));
        }

        // The clipboard is read only when asked to, at the moment of asking.
        return values.GetValueOrDefault("include-copied") == "true"
            ? answers.AskAboutCopiedTextAsync(prompt, provider: null, cancellationToken)
            : Task.FromResult(CommandResult.OpenPage(answers.Create(prompt)));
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
                Actions =
                [
                    new ItemAction("ask-ai", "Ask AI", IconKey, _ => Task.FromResult(CommandResult.OpenPage(answers.Create(query))), HidesLauncher: false),
                    new ItemAction("ask-ai-copied", "Ask With Copied Text", IconKey, ct => answers.AskAboutCopiedTextAsync(query, provider: null, ct), HidesLauncher: false),
                ],
            }, InlinePlacement.Fallback),
        ];
    }
}
