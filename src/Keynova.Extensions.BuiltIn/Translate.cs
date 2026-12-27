using Keynova.Application.Settings;
using Keynova.Application.Translation;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>Google Translate's languages, by English name ("Ukrainian") or code ("uk"), ignoring case.</summary>
public static class TranslationLanguages
{
    private const string Known =
        "af:Afrikaans|sq:Albanian|am:Amharic|ar:Arabic|hy:Armenian|as:Assamese|ay:Aymara|az:Azerbaijani|bm:Bambara|eu:Basque|" +
        "be:Belarusian|bn:Bengali|bho:Bhojpuri|bs:Bosnian|bg:Bulgarian|ca:Catalan|ceb:Cebuano|ny:Chichewa|" +
        "zh-CN:Chinese (Simplified)|zh-TW:Chinese (Traditional)|co:Corsican|hr:Croatian|cs:Czech|da:Danish|dv:Dhivehi|doi:Dogri|" +
        "nl:Dutch|en:English|eo:Esperanto|et:Estonian|ee:Ewe|tl:Filipino|fi:Finnish|fr:French|fy:Frisian|gl:Galician|ka:Georgian|" +
        "de:German|el:Greek|gn:Guarani|gu:Gujarati|ht:Haitian Creole|ha:Hausa|haw:Hawaiian|iw:Hebrew|hi:Hindi|hmn:Hmong|" +
        "hu:Hungarian|is:Icelandic|ig:Igbo|ilo:Ilocano|id:Indonesian|ga:Irish|it:Italian|ja:Japanese|jw:Javanese|kn:Kannada|" +
        "kk:Kazakh|km:Khmer|rw:Kinyarwanda|gom:Konkani|ko:Korean|kri:Krio|ku:Kurdish|ckb:Kurdish (Sorani)|ky:Kyrgyz|lo:Lao|" +
        "la:Latin|lv:Latvian|ln:Lingala|lt:Lithuanian|lg:Luganda|lb:Luxembourgish|mk:Macedonian|mai:Maithili|mg:Malagasy|" +
        "ms:Malay|ml:Malayalam|mt:Maltese|mi:Maori|mr:Marathi|mni-Mtei:Manipuri|lus:Mizo|mn:Mongolian|my:Burmese|ne:Nepali|" +
        "no:Norwegian|or:Odia|om:Oromo|ps:Pashto|fa:Persian|pl:Polish|pt:Portuguese|pa:Punjabi|qu:Quechua|ro:Romanian|" +
        "ru:Russian|sm:Samoan|sa:Sanskrit|gd:Scottish Gaelic|nso:Sepedi|sr:Serbian|st:Sesotho|sn:Shona|sd:Sindhi|si:Sinhala|" +
        "sk:Slovak|sl:Slovenian|so:Somali|es:Spanish|su:Sundanese|sw:Swahili|sv:Swedish|tg:Tajik|ta:Tamil|tt:Tatar|te:Telugu|" +
        "th:Thai|ti:Tigrinya|ts:Tsonga|tr:Turkish|tk:Turkmen|ak:Twi|uk:Ukrainian|ur:Urdu|ug:Uyghur|uz:Uzbek|vi:Vietnamese|" +
        "cy:Welsh|xh:Xhosa|yi:Yiddish|yo:Yoruba|zu:Zulu";

    /// <summary>Other names and codes, and codes the service may answer with.</summary>
    private const string Aliases =
        "zh-CN:Chinese|zh-CN:zh|zh-CN:cn|zh-CN:Mandarin|zh-CN:Simplified Chinese|zh-TW:Traditional Chinese|iw:he|jw:jv|tl:fil|tl:Tagalog|" +
        "uk:ua|ja:jp|cs:cz|el:gr|ko:kr|fa:Farsi|no:nb|my:Myanmar|ku:Kurmanji|ckb:Sorani|pt:Brazilian Portuguese|pt:pt-BR|en:en-US|en:en-GB";

    /// <summary>Built when the first translation is typed. Every code and name leads to the language's code.</summary>
    private static readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Codes;
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    static TranslationLanguages()
    {
        var codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Known.Split('|'))
        {
            var separator = entry.IndexOf(':');
            var (code, name) = (entry[..separator], entry[(separator + 1)..]);
            Names.Add(code, name);
            codes.Add(code, code);
            codes.Add(name, code);
        }

        foreach (var entry in Aliases.Split('|'))
        {
            var separator = entry.IndexOf(':');
            codes.Add(entry[(separator + 1)..], entry[..separator]);
        }

        Codes = codes.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public static bool TryFind(ReadOnlySpan<char> nameOrCode, out string code) => Codes.TryGetValue(nameOrCode.Trim(), out code!);

    /// <summary>The language's English name, or the code itself for one Keynova doesn't know.</summary>
    public static string NameOf(string code) => Codes.TryGetValue(code, out var known) ? Names[known] : code;
}

public enum TranslationQueryStatus
{
    /// <summary>Not a whole template yet.</summary>
    Incomplete,
    UnknownLanguage,
    TooLong,
    Ready,
}

/// <summary>
/// Reads what follows "!gt:": <c>"text" in language</c>, or <c>from language "text" in language</c>. The text runs from
/// the first quote to the last, so it may hold quotes itself; typographic quotes work too.
/// </summary>
public static class TranslationQuery
{
    public const int MaxTextLength = 1000;

    private const string Quotes = "\"“”„‟«»";

    /// <param name="unknown">The language that wasn't recognized, for <see cref="TranslationQueryStatus.UnknownLanguage"/>.</param>
    public static TranslationQueryStatus Parse(ReadOnlySpan<char> input, out TranslationRequest request, out string unknown)
    {
        request = default;
        unknown = string.Empty;
        var open = input.IndexOfAny(Quotes);
        var close = input.LastIndexOfAny(Quotes);
        if (open < 0 || close == open)
        {
            return TranslationQueryStatus.Incomplete;
        }

        var text = input[(open + 1)..close].Trim();
        var before = input[..open].Trim();
        if (text.IsEmpty || !TryReadLanguage(input[(close + 1)..], "in", out var to))
        {
            return TranslationQueryStatus.Incomplete;
        }

        string? from = null;
        if (!before.IsEmpty)
        {
            if (!TryReadLanguage(before, "from", out var typed))
            {
                return TranslationQueryStatus.Incomplete;
            }

            if (!TranslationLanguages.TryFind(typed, out from))
            {
                unknown = typed.ToString();
                return TranslationQueryStatus.UnknownLanguage;
            }
        }

        if (!TranslationLanguages.TryFind(to, out var target))
        {
            unknown = to.ToString();
            return TranslationQueryStatus.UnknownLanguage;
        }

        if (text.Length > MaxTextLength)
        {
            return TranslationQueryStatus.TooLong;
        }

        request = new TranslationRequest(text.ToString(), from, target);
        return TranslationQueryStatus.Ready;
    }

    /// <summary>"in Ukrainian" → "Ukrainian"; false until the word and something after it are there.</summary>
    private static bool TryReadLanguage(ReadOnlySpan<char> input, string word, out ReadOnlySpan<char> language)
    {
        input = input.Trim();
        language = default;
        if (input.Length <= word.Length || !input.StartsWith(word, StringComparison.OrdinalIgnoreCase) || !char.IsWhiteSpace(input[word.Length]))
        {
            return false;
        }

        language = input[word.Length..].Trim();
        return !language.IsEmpty;
    }
}

/// <summary>
/// Translates in the search box: <c>!gt: "good morning" in Ukrainian</c> detects the text's language,
/// <c>!gt: from English "good morning" in Ukrainian</c> names it. The answer is a card like the calculator's. Nothing is
/// sent until the template is complete and typing pauses (see <see cref="Translator"/>).
/// </summary>
public sealed class TranslateProvider(Translator translator, IClipboardService clipboard, IShellService shell, ISettingsService settings) : IUpdatingInlineResultProvider
{
    public const string ProviderId = "keynova.translate";
    public const string Keyword = "gt";
    public const string Trigger = "!gt:";
    private const string ItemId = "translation";
    private const string Usage = "Type “!gt: \"text\" in language” or “!gt: from language \"text\" in language”";

    public event EventHandler? ResultsChanged
    {
        add => translator.Changed += value;
        remove => translator.Changed -= value;
    }

    public string Id => ProviderId;

    public string Title => "Translate";

    public string Description => $"Type !gt: \"good morning\" in Ukrainian. The text is sent to {translator.SourceName} once the language is typed";

    public string IconKey => "globe";

    /// <summary>Whether <paramref name="query"/> is a translation, so fallbacks such as the web search can stay quiet.</summary>
    public static bool Handles(KeynovaSettings current, string query) =>
        IsTriggered(query)
        && !current.DisabledCommands.Contains(ProviderId, StringComparer.Ordinal)
        && !IsTaken(current);

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        // Every keystroke of every search comes through here: other text costs a comparison.
        if (query.Length == 0 || query[0] != SearchShortcuts.Bang)
        {
            translator.Cancel();
            return [];
        }

        if (!IsTriggered(query))
        {
            translator.Cancel();
            return Trigger.StartsWith(query, StringComparison.OrdinalIgnoreCase) && !IsTaken(settings.Current) ? [Hint("Translate", Usage, canEnter: true)] : [];
        }

        if (IsTaken(settings.Current))
        {
            translator.Cancel();
            return [];
        }

        var input = query.AsSpan(Trigger.Length).Trim();
        var status = TranslationQuery.Parse(input, out var request, out var unknown);
        if (status == TranslationQueryStatus.Ready)
        {
            return [Translate(request)];
        }

        translator.Cancel();
        return
        [
            status switch
            {
                TranslationQueryStatus.UnknownLanguage => Hint($"No language called “{Results.Shorten(unknown, 30)}”", "Use its English name or code, such as Ukrainian or uk"),
                TranslationQueryStatus.TooLong => Hint("The text is too long to translate here", $"Up to {TranslationQuery.MaxTextLength} characters"),
                _ => Hint("Translate", Usage, canEnter: input.IsEmpty),
            },
        ];
    }

    /// <summary>"!gt:" or, as for the search shortcuts, "!gt ".</summary>
    private static bool IsTriggered(string query) =>
        query.Length >= Trigger.Length
        && query[0] == SearchShortcuts.Bang
        && query[Trigger.Length - 1] is SearchShortcuts.Separator or ' '
        && query.AsSpan(1, Keyword.Length).Equals(Keyword, StringComparison.OrdinalIgnoreCase);

    /// <summary>The user gave "gt" to a search shortcut of their own, which then wins.</summary>
    private static bool IsTaken(KeynovaSettings current)
    {
        if (current.DisabledCommands.Contains(SearchShortcutProvider.ProviderId, StringComparer.Ordinal))
        {
            return false;
        }

        foreach (var shortcut in current.SearchShortcuts)
        {
            if (shortcut.Keyword.Equals(Keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private InlineResult Translate(TranslationRequest request)
    {
        var (result, error) = translator.Get(request);
        var to = TranslationLanguages.NameOf(request.To);
        var from = request.From is { } code ? TranslationLanguages.NameOf(code) : null;
        if (error is not null)
        {
            return Row(new ListItem
            {
                Id = ItemId,
                Title = "The text couldn't be translated",
                Subtitle = error,
                IconKey = "warning",
                Accessory = Title,
                Actions =
                [
                    new ItemAction("retry", "Try Again", "refresh", _ =>
                    {
                        translator.Retry();
                        return Task.FromResult(CommandResult.Done);
                    }, HidesLauncher: false),
                    OpenAction(request),
                ],
            });
        }

        if (result is null)
        {
            return Row(new ListItem
            {
                Id = ItemId,
                Title = "Translating…",
                Subtitle = $"{from ?? "Detect language"} → {to}",
                IconKey = IconKey,
                Accessory = Title,
                // The same card as the answer, so nothing below it moves when the translation arrives.
                Card = Card(request.Text, from ?? "Detect language", "…", to),
                Actions = [],
            });
        }

        from ??= $"{TranslationLanguages.NameOf(result.From)} (detected)";
        ItemAction[] actions =
        [
            new("copy-answer", "Copy Translation", "copy", ct => Results.CopyAsync(clipboard, result.Text, ct)),
            new("copy-both", "Copy Text and Translation", "copy", ct => Results.CopyAsync(clipboard, $"{request.Text} = {result.Text}", ct)),
            OpenAction(request),
        ];
        return Row(new ListItem
        {
            Id = ItemId,
            Title = result.Text,
            Subtitle = $"{from} → {to}",
            IconKey = IconKey,
            Accessory = Title,
            Card = Card(request.Text, from, result.Text, to),
            Actions = actions,
            // The card shows a few lines; the page shows all of a long translation.
            Detail = new DetailView
            {
                Title = "Translation",
                Text = result.Text,
                Metadata = [new DetailMetadata("From", from), new DetailMetadata("To", to), new DetailMetadata("Service", translator.SourceName)],
                Actions = actions,
            },
        });
    }

    private AnswerCard Card(string text, string from, string translation, string to) =>
        new(text, from, translation, to, translator.SourceName) { Heading = Title, IsText = true };

    private InlineResult Hint(string title, string subtitle, bool canEnter = false) => Row(new ListItem
    {
        Id = "translate-hint",
        Title = title,
        Subtitle = subtitle,
        IconKey = IconKey,
        Accessory = Trigger,
        Actions = canEnter
            ? [new ItemAction("enter-text", "Enter Text…", IconKey, _ => Task.FromResult(CommandResult.ReplaceQuery(Trigger + " \"")), HidesLauncher: false)]
            : [],
    });

    private ItemAction OpenAction(TranslationRequest request) =>
        new("open-source", $"Open {translator.SourceName}", "link", ct => Results.FromLaunch(shell.OpenUrlAsync(translator.PageFor(request), ct)));

    private static InlineResult Row(ListItem item) => new(item, InlinePlacement.Top);
}
