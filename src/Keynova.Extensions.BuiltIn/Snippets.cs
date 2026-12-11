using System.Globalization;
using Keynova.Application.Catalog;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>Fills in a snippet's placeholders and pastes or copies the result.</summary>
public sealed class SnippetPaster(IClipboardService clipboard, IPasteService? paste = null, TimeProvider? time = null, CultureInfo? culture = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public bool CanPaste => paste is { IsSupported: true };

    /// <summary>The text as it will be pasted now. Reads the clipboard only when the text uses {clipboard}.</summary>
    public async Task<string> ExpandAsync(Snippet snippet, CancellationToken cancellationToken)
    {
        if (!SnippetTemplate.HasPlaceholders(snippet.Text))
        {
            return snippet.Text;
        }

        var copied = SnippetTemplate.UsesClipboard(snippet.Text) ? await clipboard.GetTextAsync(cancellationToken).ConfigureAwait(false) : null;
        return SnippetTemplate.Expand(snippet.Text, _time.GetLocalNow(), culture ?? CultureInfo.CurrentCulture, copied);
    }

    /// <summary>Paste into the app that was in front (when the platform can), then copy and show details.</summary>
    public IReadOnlyList<ItemAction> Actions(Snippet snippet, bool withDetails = true)
    {
        var actions = new List<ItemAction>(3);
        if (CanPaste)
        {
            actions.Add(new ItemAction("paste", "Paste Snippet", "clipboard", async ct =>
            {
                await clipboard.SetTextAsync(await ExpandAsync(snippet, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                return await Results.FromLaunch(paste!.PasteAsync(ct)).ConfigureAwait(false);
            }, HidesLauncher: true, AlwaysHidesLauncher: true));
        }

        actions.Add(new ItemAction("copy", "Copy to Clipboard", "copy", async ct =>
            await Results.CopyAsync(clipboard, await ExpandAsync(snippet, ct).ConfigureAwait(false), ct).ConfigureAwait(false)));
        return actions;
    }

    /// <summary>The text as saved (placeholders unfilled), with its keyword.</summary>
    public DetailView Detail(Snippet snippet) => new()
    {
        Title = snippet.Name,
        Text = snippet.Text,
        Metadata = snippet.Keyword is { } keyword ? [new DetailMetadata("Keyword", keyword)] : [],
        Actions = Actions(snippet),
    };
}

/// <summary>Snippets in the main search, found by name or keyword like applications; Enter pastes.</summary>
public sealed class SnippetSource : IItemSource, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly SnippetPaster _paster;
    private IReadOnlyList<Snippet> _snippets;

    public SnippetSource(ISettingsService settings, SnippetPaster paster)
    {
        _settings = settings;
        _paster = paster;
        _snippets = settings.Current.Snippets;
        settings.Changed += OnSettingsChanged;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<ListItem> GetItems()
    {
        var snippets = _settings.Current.Snippets;
        var items = new ListItem[snippets.Count];
        for (var i = 0; i < snippets.Count; i++)
        {
            items[i] = Item(snippets[i], _paster);
        }

        return items;
    }

    public void Dispose() => _settings.Changed -= OnSettingsChanged;

    internal static ListItem Item(Snippet snippet, SnippetPaster paster) => new()
    {
        Id = "snippet-" + snippet.Id,
        Title = snippet.Name,
        Subtitle = Snippets.Preview(snippet.Text),
        IconKey = "document",
        Accessory = "Snippet",
        Keywords = snippet.Keyword is { } keyword ? [keyword] : [],
        Actions = paster.Actions(snippet),
        Detail = paster.Detail(snippet),
    };

    private void OnSettingsChanged(object? sender, KeynovaSettings settings)
    {
        // Settings are normalized into new lists on every change: compare the snippets themselves.
        if (!settings.Snippets.SequenceEqual(_snippets))
        {
            _snippets = settings.Snippets;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>Browses every snippet, searching names, keywords and text.</summary>
public sealed class SearchSnippetsCommand(ISettingsService settings, SnippetPaster paster) : IListCommand
{
    public const string CommandId = "keynova.search-snippets";

    public string Id => CommandId;

    public string Title => "Search Snippets";

    public string? Subtitle => "Snippets";

    public IReadOnlyList<string> Keywords { get; } = ["snippet", "snippets", "text", "template", "expand", "paste"];

    public string IconKey => "document";

    public bool HidesLauncher => false;

    public string Placeholder => "Search snippets…";

    public string EmptyMessage => settings.Current.Snippets.Count == 0
        ? "No snippets yet. Use Create Snippet, or add them in Settings → Extensions."
        : "No snippets match.";

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Search Snippets opens in the launcher."));

    public ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Search(settings.Current.Snippets, query, paster));

    /// <summary>Name and keyword matches first (best first), then snippets whose text contains the words; ties keep the saved order.</summary>
    public static IReadOnlyList<ListSection> Search(IReadOnlyList<Snippet> snippets, string query, SnippetPaster paster)
    {
        var term = query.AsSpan().Trim();
        if (term.Length > FuzzyMatcher.MaxQueryLength)
        {
            term = term[..FuzzyMatcher.MaxQueryLength];
        }

        var scored = new List<(int Score, int Order)>(snippets.Count);
        Span<int> positions = stackalloc int[Math.Max(1, term.Length)];
        for (var i = 0; i < snippets.Count; i++)
        {
            var snippet = snippets[i];
            if (term.IsEmpty)
            {
                scored.Add((0, i));
                continue;
            }

            var score = FuzzyMatcher.Match(term, snippet.Name, positions).Score;
            if (snippet.Keyword is { } keyword)
            {
                score = Math.Max(score, FuzzyMatcher.Match(term, keyword, positions).Score);
            }

            if (score == 0 && snippet.Text.AsSpan().Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                score = 1;
            }

            if (score > 0)
            {
                scored.Add((score, i));
            }
        }

        if (scored.Count == 0)
        {
            return [];
        }

        scored.Sort(static (a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Order.CompareTo(b.Order));
        var items = new ListItem[scored.Count];
        for (var i = 0; i < scored.Count; i++)
        {
            items[i] = SnippetSource.Item(snippets[scored[i].Order], paster);
        }

        return [new ListSection(null, items)];
    }
}

/// <summary>Saves a new snippet from the launcher; Settings → Extensions edits and removes them.</summary>
public sealed class CreateSnippetCommand(ISettingsService settings) : IFormCommand
{
    public const string CommandId = "keynova.create-snippet";

    public string Id => CommandId;

    public string Title => "Create Snippet";

    public string? Subtitle => "Snippets";

    public IReadOnlyList<string> Keywords { get; } = ["new snippet", "add snippet", "save text", "template"];

    public string IconKey => "plus";

    public bool HidesLauncher => false;

    public FormView Form { get; } = new(
        "Create Snippet",
        [
            new FormField { Id = "name", Label = "Name", Required = true, Placeholder = "Email signature", MaxLength = Snippets.MaxNameLength },
            new FormField { Id = "keyword", Label = "Keyword", Placeholder = "sig", MaxLength = Snippets.MaxKeywordLength, Info = "Optional. Typing it in the launcher finds the snippet." },
            new FormField { Id = "text", Label = "Text", Kind = FormFieldKind.MultilineText, Required = true, MaxLength = Snippets.MaxTextLength, Info = SnippetTemplate.Help },
        ],
        "Save Snippet");

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Create Snippet asks for the snippet first."));

    public async Task<CommandResult> SubmitAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        var name = values.GetValueOrDefault("name")?.Trim() ?? string.Empty;
        var text = values.GetValueOrDefault("text") ?? string.Empty;
        var keywordText = values.GetValueOrDefault("keyword")?.Trim();
        var keyword = Snippet.NormalizeKeyword(keywordText);
        var problem = Snippets.Problem(settings.Current.Snippets, null, name, keywordText, keyword, text);
        if (problem is not null)
        {
            return CommandResult.Failed(problem);
        }

        var snippet = new Snippet { Id = Guid.NewGuid().ToString("n"), Name = name, Keyword = keyword, Text = text };
        await settings.UpdateAsync(s => s with { Snippets = [.. s.Snippets, snippet] }, cancellationToken).ConfigureAwait(false);
        return CommandResult.Success(keyword is null ? $"Saved “{name}”." : $"Saved “{name}”. Type “{keyword}” to find it.");
    }
}
