using System.Globalization;
using Keynova.Application.Settings;
using Keynova.Application.Storage;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>An emoji or character: its glyph, group, name and the lower-case words it is found by.</summary>
public sealed class EmojiEntry
{
    public EmojiEntry(string glyph, int group, string name, string keywords, int order, string shortcodes = "")
    {
        Glyph = glyph;
        Group = group;
        Name = name;
        Keywords = keywords;
        Order = order;
        var codes = shortcodes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Shortcodes = codes;
        Words = Split(name, keywords, codes, out var nameWords);
        NameWordCount = nameWords;
    }

    public string Glyph { get; }

    public int Group { get; }

    public string Name { get; }

    public string Keywords { get; }

    /// <summary>Position in the data: emoji order, then the characters.</summary>
    public int Order { get; }

    /// <summary>The names chat apps use between colons ("heart", "+1", "tada"); an exact one ranks first.</summary>
    public IReadOnlyList<string> Shortcodes { get; }

    /// <summary>Words of the name first (<see cref="NameWordCount"/> of them), then the keywords; all lower-case.</summary>
    internal string[] Words { get; }

    internal int NameWordCount { get; }

    /// <summary>"Smiling face with sunglasses": the name as a title.</summary>
    public string Title => Name.Length == 0 ? Name : string.Concat(char.ToUpperInvariant(Name[0]).ToString(), Name.AsSpan(1));

    private static string[] Split(string name, string keywords, string[] shortcodes, out int nameWords)
    {
        var fromName = name.ToLowerInvariant().Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries);
        nameWords = fromName.Length;
        return [.. fromName, .. keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries), .. shortcodes];
    }
}

/// <summary>
/// The emoji and characters Keynova offers: Unicode emoji with CLDR names and keywords, plus hand-picked arrows, math,
/// currency, typography and keyboard characters. Searching is in memory and allocates only for the results.
/// </summary>
public sealed class EmojiCatalog
{
    public const int CharactersGroup = 10;
    public const int MaxQueryLength = 64;
    private const int MaxTokens = 8;

    public static IReadOnlyList<string> GroupNames { get; } =
    [
        "Smileys & Emotion", "People & Body", "Components", "Animals & Nature", "Food & Drink", "Travel & Places",
        "Activities", "Objects", "Symbols", "Flags", "Characters",
    ];

    private readonly EmojiEntry[] _entries;
    private readonly Dictionary<string, EmojiEntry> _byGlyph;

    public EmojiCatalog(IEnumerable<EmojiEntry> entries)
    {
        _entries = entries.ToArray();
        _byGlyph = new Dictionary<string, EmojiEntry>(_entries.Length, StringComparer.Ordinal);
        foreach (var entry in _entries)
        {
            _byGlyph.TryAdd(entry.Glyph, entry);
        }
    }

    public IReadOnlyList<EmojiEntry> Entries => _entries;

    public EmojiEntry? Find(string glyph) => _byGlyph.GetValueOrDefault(glyph);

    /// <summary>Reads "glyph TAB group TAB name TAB keywords TAB shortcodes" lines (the last two optional); "#" starts a comment, bad lines are skipped.</summary>
    public static EmojiCatalog Parse(TextReader reader)
    {
        var entries = new List<EmojiEntry>(2100);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var parts = line.Split('\t');
            if (parts.Length < 3 || parts[0].Length == 0 || parts[2].Length == 0
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var group) || group < 0 || group >= GroupNames.Count)
            {
                continue;
            }

            entries.Add(new EmojiEntry(parts[0], group, parts[2], parts.Length > 3 ? parts[3] : string.Empty, entries.Count, parts.Length > 4 ? parts[4] : string.Empty));
        }

        return new EmojiCatalog(entries);
    }

    /// <summary>The bundled data (about 2,000 entries, 110 KB).</summary>
    public static EmojiCatalog LoadBuiltIn()
    {
        using var stream = typeof(EmojiCatalog).Assembly.GetManifestResourceStream("Keynova.Emoji.tsv")
            ?? throw new InvalidOperationException("The emoji data is missing from Keynova.Extensions.BuiltIn.");
        using var reader = new StreamReader(stream);
        return Parse(reader);
    }

    /// <summary>
    /// Entries where every word typed starts one of their words ("red he" finds "red heart"), best first: exact
    /// shortcodes ("heart" is ❤️), exact names, names starting with the text, then name words before keywords; ties go to
    /// the shorter name, then the Unicode order. Typing the glyph itself finds it too.
    /// </summary>
    public IReadOnlyList<EmojiEntry> Search(ReadOnlySpan<char> query, int limit)
    {
        query = query.Trim();
        if (query.IsEmpty || limit <= 0)
        {
            return [];
        }

        if (query.Length > MaxQueryLength)
        {
            query = query[..MaxQueryLength];
        }

        Span<char> lower = stackalloc char[query.Length];
        query.ToLowerInvariant(lower);
        Span<Range> tokens = stackalloc Range[MaxTokens];
        var count = ((ReadOnlySpan<char>)lower).SplitAny(tokens, " -_", StringSplitOptions.RemoveEmptyEntries);
        if (count == 0)
        {
            return [];
        }

        var scored = new List<(int Score, int Length, int Order)>();
        for (var i = 0; i < _entries.Length; i++)
        {
            var score = Score(_entries[i], query, lower, tokens[..count]);
            if (score > 0)
            {
                scored.Add((score, _entries[i].Name.Length, i));
            }
        }

        // Equal matches: the shorter name is the more general one ("red heart" before "heart with arrow").
        scored.Sort(static (a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Length != b.Length ? a.Length.CompareTo(b.Length) : a.Order.CompareTo(b.Order));
        var take = Math.Min(limit, scored.Count);
        var result = new EmojiEntry[take];
        for (var i = 0; i < take; i++)
        {
            result[i] = _entries[scored[i].Order];
        }

        return result;
    }

    private static int Score(EmojiEntry entry, ReadOnlySpan<char> typed, ReadOnlySpan<char> query, ReadOnlySpan<Range> tokens)
    {
        // The glyph as typed: lower-casing would turn "Ω" into "ω".
        if (typed.SequenceEqual(entry.Glyph))
        {
            return 10_000;
        }

        var total = 0;
        foreach (var range in tokens)
        {
            var token = query[range];
            var best = 0;
            var words = entry.Words;
            for (var w = 0; w < words.Length && best < 4; w++)
            {
                var word = words[w].AsSpan();
                if (!word.StartsWith(token, StringComparison.Ordinal))
                {
                    continue;
                }

                // Name words count more than keywords; whole words more than beginnings.
                var isName = w < entry.NameWordCount;
                best = Math.Max(best, (word.Length == token.Length ? 2 : 1) + (isName ? 2 : 0));
            }

            if (best == 0)
            {
                return 0;
            }

            total += best;
        }

        foreach (var shortcode in entry.Shortcodes)
        {
            if (IsShortcode(query, shortcode))
            {
                total += 150;
                break;
            }
        }

        if (entry.Name.AsSpan().Equals(query, StringComparison.OrdinalIgnoreCase))
        {
            total += 100;
        }
        else if (entry.Name.AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            total += 50;
        }

        return total;
    }

    /// <summary>"thumbs up" and "thumbs_up" both name the shortcode "thumbs_up".</summary>
    private static bool IsShortcode(ReadOnlySpan<char> query, string shortcode)
    {
        if (query.Length != shortcode.Length)
        {
            return false;
        }

        for (var i = 0; i < query.Length; i++)
        {
            var c = query[i] is ' ' or '-' ? '_' : query[i];
            var d = shortcode[i] == '-' ? '_' : shortcode[i];
            if (c != d)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Loads the emoji data once, in the background, the first time anything asks for it; nothing is read at startup.
/// Pastes or copies an emoji and remembers it for "Recently Used" (when usage tracking is on; it stays on this computer).
/// </summary>
public sealed class EmojiLibrary(
    IClipboardService clipboard,
    ISettingsService settings,
    IPasteService? paste = null,
    IUsageStore? usage = null,
    TimeProvider? time = null,
    Func<EmojiCatalog>? load = null)
{
    public const string UsagePrefix = "emoji:";

    private readonly Lock _gate = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private Task<EmojiCatalog>? _loading;

    /// <summary>Raised on a background thread once the data is loaded.</summary>
    public event EventHandler? Loaded;

    /// <summary>The data, or null until it is loaded; asking starts the load.</summary>
    public EmojiCatalog? Catalog
    {
        get
        {
            var loading = LoadAsync();
            return loading.IsCompletedSuccessfully ? loading.Result : null;
        }
    }

    public bool CanPaste => paste is { IsSupported: true };

    public Task<EmojiCatalog> LoadAsync()
    {
        lock (_gate)
        {
            if (_loading is null)
            {
                _loading = Task.Run(load ?? EmojiCatalog.LoadBuiltIn);

                // After the task completes, so listeners asking for Catalog get it.
                _loading.ContinueWith(_ => Loaded?.Invoke(this, EventArgs.Empty), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            }

            return _loading;
        }
    }

    /// <summary>The emoji used most recently first, when usage tracking is on.</summary>
    public IReadOnlyList<EmojiEntry> Recent(EmojiCatalog catalog, int limit)
    {
        if (usage is null || !settings.Current.General.TrackUsage)
        {
            return [];
        }

        return usage.Snapshot
            .Where(p => p.Key.StartsWith(UsagePrefix, StringComparison.Ordinal))
            .OrderByDescending(p => p.Value.LastUsed)
            .Select(p => catalog.Find(p.Key[UsagePrefix.Length..]))
            .OfType<EmojiEntry>()
            .Take(limit)
            .ToArray();
    }

    /// <summary>Paste into the app that was in front (when the platform can), then copy and copy the name.</summary>
    public IReadOnlyList<ItemAction> Actions(EmojiEntry entry)
    {
        var actions = new List<ItemAction>(3);
        if (CanPaste)
        {
            actions.Add(new ItemAction("paste", "Paste", "clipboard", async ct =>
            {
                Remember(entry);
                await clipboard.SetTextAsync(entry.Glyph, ct).ConfigureAwait(false);
                return await Results.FromLaunch(paste!.PasteAsync(ct)).ConfigureAwait(false);
            }, HidesLauncher: true, AlwaysHidesLauncher: true));
        }

        actions.Add(new ItemAction("copy", "Copy to Clipboard", "copy", ct =>
        {
            Remember(entry);
            return Results.CopyAsync(clipboard, entry.Glyph, ct);
        }));
        actions.Add(new ItemAction("copy-name", "Copy Name", "copy", ct => Results.CopyAsync(clipboard, entry.Name, ct)));
        return actions;
    }

    public ListItem Item(EmojiEntry entry, string idPrefix = "emoji-") => new()
    {
        Id = idPrefix + entry.Glyph,
        Title = $"{entry.Glyph}   {entry.Title}",
        Subtitle = entry.Keywords.Length == 0 ? null : Results.Shorten(entry.Keywords, 60),
        IconKey = entry.Group == EmojiCatalog.CharactersGroup ? "text-size" : "sparkle",
        Accessory = EmojiCatalog.GroupNames[entry.Group],
        Actions = Actions(entry),
    };

    private void Remember(EmojiEntry entry)
    {
        if (usage is not null && settings.Current.General.TrackUsage)
        {
            usage.Record(UsagePrefix + entry.Glyph, _time.GetUtcNow());
        }
    }
}

/// <summary>Searches emoji and characters by name or keyword; with nothing typed, shows recent ones and every group.</summary>
public sealed class SearchEmojiCommand(EmojiLibrary library) : IListCommand
{
    public const string CommandId = "keynova.search-emoji";
    public const int ResultLimit = 120;
    public const int RecentLimit = 24;

    private ListItem[]? _all;

    public string Id => CommandId;

    public string Title => "Search Emoji & Symbols";

    public string? Subtitle => "Emoji";

    public IReadOnlyList<string> Keywords { get; } = ["emoji", "emojis", "symbol", "symbols", "character", "unicode", "smiley", "arrow", "special characters"];

    public string IconKey => "sparkle";

    public bool HidesLauncher => false;

    public string Placeholder => "Search emoji and symbols…";

    public string EmptyMessage => "No emoji or symbols match.";

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Search Emoji & Symbols opens in the launcher."));

    public ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var loading = library.LoadAsync();
        return loading.IsCompletedSuccessfully
            ? ValueTask.FromResult(Build(loading.Result, query))
            : new ValueTask<IReadOnlyList<ListSection>>(BuildAsync(loading, query, cancellationToken));
    }

    /// <summary>The rows built for browsing are only kept while the list is open.</summary>
    public void OnClosed() => _all = null;

    private async Task<IReadOnlyList<ListSection>> BuildAsync(Task<EmojiCatalog> loading, string query, CancellationToken cancellationToken) =>
        Build(await loading.WaitAsync(cancellationToken).ConfigureAwait(false), query);

    private IReadOnlyList<ListSection> Build(EmojiCatalog catalog, string query)
    {
        if (!string.IsNullOrWhiteSpace(query))
        {
            var found = catalog.Search(query, ResultLimit);
            return found.Count == 0 ? [] : [new ListSection(null, found.Select(e => library.Item(e)).ToArray())];
        }

        var sections = new List<ListSection>();
        var recent = library.Recent(catalog, RecentLimit);
        if (recent.Count > 0)
        {
            sections.Add(new ListSection("Recently Used", recent.Select(e => library.Item(e, "recent-")).ToArray()));
        }

        // Browsing builds a row for every entry once per opening; typing then only builds the matches.
        var all = _all ??= catalog.Entries.Select(e => library.Item(e)).ToArray();
        var start = 0;
        while (start < all.Length)
        {
            var group = catalog.Entries[start].Group;
            var end = start;
            while (end < all.Length && catalog.Entries[end].Group == group)
            {
                end++;
            }

            sections.Add(new ListSection(EmojiCatalog.GroupNames[group], all[start..end]));
            start = end;
        }

        return sections;
    }
}

/// <summary>
/// ":fire" in the main search offers the best matching emoji above the other results, like typing them in a chat app.
/// The data loads the first time ":" and a word are typed; the results show by themselves once it has.
/// </summary>
public sealed class EmojiShortcodeProvider(EmojiLibrary library) : IUpdatingInlineResultProvider
{
    public const string ProviderId = "keynova.emoji-shortcodes";
    public const char Trigger = ':';
    public const int MaxResults = 3;

    public event EventHandler? ResultsChanged
    {
        add => library.Loaded += value;
        remove => library.Loaded -= value;
    }

    public string Id => ProviderId;

    public string Title => "Emoji Shortcodes";

    public string Description => "Type “:” and a name, such as :fire or :thumbs up, to paste an emoji";

    public string IconKey => "sparkle";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        // Only ":" followed by a letter: ordinary typing, times ("10:30") and ports never get here.
        if (query.Length < 3 || query[0] != Trigger || !char.IsLetter(query[1]))
        {
            return [];
        }

        if (library.Catalog is not { } catalog)
        {
            return [];
        }

        var text = query.AsSpan(1).TrimEnd(Trigger);
        var found = catalog.Search(text, MaxResults);
        var results = new InlineResult[found.Count];
        for (var i = 0; i < found.Count; i++)
        {
            results[i] = new InlineResult(library.Item(found[i], "emoji-inline-"), InlinePlacement.Top);
        }

        return results;
    }
}
