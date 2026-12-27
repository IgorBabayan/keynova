namespace Keynova.Extensions.Abstractions;

public enum CommandStatus
{
    Success,
    Cancelled,
    Failed,
}

/// <param name="Query">When set, the launcher stays open and replaces the search text with it.</param>
/// <param name="Page">When set, the launcher stays open and shows this page while its text arrives.</param>
/// <param name="Form">When set, the launcher stays open and shows this form (a follow-up question, say).</param>
public readonly record struct CommandResult(CommandStatus Status, string? Message = null, string? Query = null, StreamingDetailView? Page = null, IFormCommand? Form = null)
{
    /// <summary>The constructor extensions built before forms could be opened were compiled against.</summary>
    public CommandResult(CommandStatus Status, string? Message, string? Query, StreamingDetailView? Page)
        : this(Status, Message, Query, Page, null)
    {
    }

    public static CommandResult ReplaceQuery(string query) => new(CommandStatus.Success, Query: query);

    public static CommandResult OpenPage(StreamingDetailView page) => new(CommandStatus.Success, Page: page);

    public static CommandResult OpenForm(IFormCommand form) => new(CommandStatus.Success, Form: form);

    public static CommandResult Done { get; } = new(CommandStatus.Success);

    public static CommandResult Success(string message) => new(CommandStatus.Success, message);

    public static CommandResult Failed(string message) => new(CommandStatus.Failed, message);
}

/// <summary>An immediate-action command shown in launcher search. Built-ins and extensions use the same contract.</summary>
public interface IKeynovaCommand : IKeynovaCommandOptions
{
    /// <summary>Globally unique, stable identifier such as <c>keynova.reindex</c>.</summary>
    string Id { get; }

    string Title { get; }

    string? Subtitle { get; }

    IReadOnlyList<string> Keywords { get; }

    /// <summary>Name of an icon in the Keynova icon set.</summary>
    string IconKey { get; }

    /// <summary>Whether the launcher should hide after a successful run.</summary>
    bool HidesLauncher { get; }

    Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken);
}

/// <summary>Optional behaviour of a command; every member has a default so simple commands stay simple.</summary>
public interface IKeynovaCommandOptions
{
    /// <summary>
    /// When set, the launcher asks before running (for example before shutting down). The command line
    /// shows the same prompt in the launcher instead of running straight away.
    /// </summary>
    CommandConfirmation? Confirmation => null;

    /// <summary>False when the platform can't do this; the command is then hidden from search.</summary>
    bool IsAvailable => true;

    /// <summary>Why the command is unavailable, shown in Settings → Extensions.</summary>
    string? UnavailableReason => null;
}

public sealed record CommandConfirmation(string Title, string Message, string ConfirmLabel);

/// <summary>An action on a list or inline result. The first action is the primary one (Enter).</summary>
/// <param name="AlwaysHidesLauncher">
/// Hide even when "Hide after running an action" is off, because the action needs the previous app in
/// front (pasting into it).
/// </param>
public sealed record ItemAction(
    string Id,
    string Title,
    string IconKey,
    Func<CancellationToken, Task<CommandResult>> Execute,
    bool HidesLauncher = true,
    bool AlwaysHidesLauncher = false);

/// <summary>A row shown by a list command or an inline result provider.</summary>
public sealed record ListItem
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public string? Subtitle { get; init; }

    /// <summary>Name of an icon in the Keynova icon set.</summary>
    public string IconKey { get; init; } = "dot";

    /// <summary>Short text on the right of the row, such as "Calculator" or a file size.</summary>
    public string? Accessory { get; init; }

    /// <summary>A color ("#RRGGBB" or "#RRGGBBAA") drawn as a tile in place of the icon, such as a color result.</summary>
    public string? Swatch { get; init; }

    /// <summary>Extra words the row can be found by, when it is part of the main search index.</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    public required IReadOnlyList<ItemAction> Actions { get; init; }

    /// <summary>When set, "Show Details" opens this in the launcher.</summary>
    public DetailView? Detail { get; init; }

    /// <summary>
    /// A file or folder shown beside the results while the row is selected: the start of a text file, a
    /// picture, or what a folder holds. The launcher reads it off the UI thread.
    /// </summary>
    public string? PreviewPath { get; init; }

    /// <summary>
    /// When set on an inline result, the row is drawn as a large card: the question on the left, the answer on the right.
    /// <see cref="Title"/> is still what screen readers announce.
    /// </summary>
    public AnswerCard? Card { get; init; }
}

/// <summary>A question and its answer side by side, each with a short label under it (a calculation, a conversion).</summary>
/// <param name="Question">What was asked, as typed.</param>
/// <param name="QuestionLabel">The kind of question, such as "Equation".</param>
/// <param name="AnswerLabel">What the answer is: the number in words, or the name of its unit.</param>
/// <param name="Note">Added to the group header above the card, such as the date of the exchange rates.</param>
public sealed record AnswerCard(string Question, string QuestionLabel, string Answer, string AnswerLabel, string? Note = null)
{
    /// <summary>The group header above the card.</summary>
    public string Heading { get; init; } = "Calculator";

    /// <summary>The question and answer are ordinary text, such as a translation: long ones wrap onto a few lines.</summary>
    public bool IsText { get; init; }
}

/// <summary>A label and value shown beside a detail view's text (size, author, date…).</summary>
public sealed record DetailMetadata(string Label, string Value);

/// <summary>A read-only page in the launcher: a title, text and metadata, with actions (Enter runs the first).</summary>
public sealed record DetailView
{
    public required string Title { get; init; }

    /// <summary>Plain text; line breaks are kept and long lines wrap.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>Show the text in a fixed-width font (code, logs).</summary>
    public bool Monospace { get; init; }

    public IReadOnlyList<DetailMetadata> Metadata { get; init; } = [];

    public IReadOnlyList<ItemAction> Actions { get; init; } = [];
}

/// <summary>
/// A detail page whose text arrives while it is shown, such as an AI answer. Closing the page (Escape) cancels it;
/// the launcher shows the text at most a few times a second however fast the pieces come.
/// </summary>
public sealed record StreamingDetailView
{
    public required string Title { get; init; }

    public IReadOnlyList<DetailMetadata> Metadata { get; init; } = [];

    /// <summary>Produces the text in pieces. Runs off the UI thread; the token is cancelled when the page closes or is stopped.</summary>
    public required Func<CancellationToken, IAsyncEnumerable<string>> Stream { get; init; }

    /// <summary>The page's actions once the text is complete (or stopped, or failed), given the text received.</summary>
    public Func<string, IReadOnlyList<ItemAction>> Actions { get; init; } = static _ => [];
}

/// <summary>A command that opens a detail page.</summary>
public interface IDetailCommand : IKeynovaCommand
{
    /// <summary>Loads the page; may do I/O (runs off the UI thread).</summary>
    ValueTask<DetailView> LoadAsync(CancellationToken cancellationToken);
}

public enum FormFieldKind
{
    Text,
    MultilineText,
    Checkbox,
    Dropdown,
}

public sealed record FormOption(string Value, string Label);

/// <summary>One input of a form. Values travel as strings: checkboxes are "true" or "false".</summary>
public sealed record FormField
{
    public required string Id { get; init; }

    public required string Label { get; init; }

    public FormFieldKind Kind { get; init; } = FormFieldKind.Text;

    public string? Placeholder { get; init; }

    public string? DefaultValue { get; init; }

    public bool Required { get; init; }

    /// <summary>Choices of a <see cref="FormFieldKind.Dropdown"/>.</summary>
    public IReadOnlyList<FormOption> Options { get; init; } = [];

    /// <summary>Help shown under the field.</summary>
    public string? Info { get; init; }

    /// <summary>Most characters a text field accepts.</summary>
    public int MaxLength { get; init; } = 10_000;
}

public sealed record FormView(string Title, IReadOnlyList<FormField> Fields, string SubmitLabel = "Submit")
{
    /// <summary>Why <paramref name="values"/> can't be submitted, or null when they can.</summary>
    public string? Validate(IReadOnlyDictionary<string, string> values)
    {
        foreach (var field in Fields)
        {
            values.TryGetValue(field.Id, out var value);
            value ??= string.Empty;
            if (field.Required && field.Kind != FormFieldKind.Checkbox && string.IsNullOrWhiteSpace(value))
            {
                return $"{field.Label} is required.";
            }

            if (value.Length > field.MaxLength)
            {
                return $"{field.Label} is too long.";
            }

            if (field.Kind == FormFieldKind.Dropdown && value.Length > 0 && !field.Options.Any(o => o.Value == value))
            {
                return $"Choose one of the options for {field.Label}.";
            }

            if (field.Kind == FormFieldKind.Checkbox && value is not ("true" or "false" or ""))
            {
                return $"{field.Label} must be on or off.";
            }
        }

        return null;
    }
}

/// <summary>A command that asks for input first, then runs with the values.</summary>
public interface IFormCommand : IKeynovaCommand
{
    FormView Form { get; }

    Task<CommandResult> SubmitAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken);
}

public sealed record ListSection(string? Title, IReadOnlyList<ListItem> Items);

/// <summary>
/// A command that opens its own searchable list in the launcher (Search Files, Clipboard History…).
/// Escape, or Backspace on an empty search, returns to the main search.
/// </summary>
public interface IListCommand : IKeynovaCommand
{
    string Placeholder { get; }

    /// <summary>Shown when <see cref="SearchAsync"/> returns nothing.</summary>
    string EmptyMessage => "Nothing found.";

    /// <summary>
    /// Called on the UI thread for every change of the search text, including the initial empty one.
    /// Must not block: return a completed task for in-memory data and move any I/O to the thread pool.
    /// The token is cancelled as soon as the text changes again.
    /// </summary>
    ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken);

    /// <summary>The list was closed; release anything that is only needed while it is open.</summary>
    void OnClosed()
    {
    }
}

public enum InlinePlacement
{
    /// <summary>Above the matching applications and commands (a calculation, a URL that was typed).</summary>
    Top,

    /// <summary>In the "Use with…" group at the bottom (search the web for the text).</summary>
    Fallback,
}

public sealed record InlineResult(ListItem Item, InlinePlacement Placement);

/// <summary>Answers the main search text directly, like the calculator.</summary>
public interface IInlineResultProvider
{
    /// <summary>Stable identifier, also used to turn the provider off in Settings → Extensions.</summary>
    string Id { get; }

    string Title { get; }

    string Description { get; }

    string IconKey { get; }

    /// <summary>Runs on the UI thread on every keystroke: in-memory work only, no I/O beyond a cheap path check.</summary>
    IReadOnlyList<InlineResult> GetResults(string query);
}

/// <summary>
/// An inline provider whose answer to the same text can change later, for example when data it downloads in the
/// background arrives. The launcher asks again (for the text currently typed) when <see cref="ResultsChanged"/> is raised.
/// </summary>
public interface IUpdatingInlineResultProvider : IInlineResultProvider
{
    /// <summary>May be raised on any thread.</summary>
    event EventHandler? ResultsChanged;
}

/// <summary>
/// Adds a group to the main search after the instant results, for sources too large to search on the UI thread
/// on every keystroke (file names). The group appears when it is ready; typing on cancels it.
/// </summary>
public interface IDeferredResultProvider
{
    /// <summary>Stable identifier, such as <c>keynova.files-in-search</c>.</summary>
    string Id { get; }

    /// <summary>The group's header.</summary>
    string Title { get; }

    /// <summary>Checked on the UI thread before every search: false costs nothing.</summary>
    bool IsEnabled => true;

    /// <summary>Called on the UI thread; must not block. Move the work to the thread pool and honour the token.</summary>
    Task<IReadOnlyList<ListItem>> SearchAsync(string query, CancellationToken cancellationToken);

    /// <summary>The launcher was hidden; release anything that is only needed while it is open.</summary>
    void OnClosed()
    {
    }
}
