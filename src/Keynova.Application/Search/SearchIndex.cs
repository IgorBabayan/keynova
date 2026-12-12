namespace Keynova.Application.Search;

public enum SearchItemKind
{
    Application,
    Command,

    /// <summary>A transient row from a list command or an inline provider; the payload is a <c>ListItem</c>.</summary>
    Result,

    /// <summary>A saved link (Quick Link) from an <c>IItemSource</c>; the payload is a <c>ListItem</c>.</summary>
    Link,

    /// <summary>A page of the system settings app from an <c>IItemSource</c>; the payload is a <c>ListItem</c>.</summary>
    Setting,
}

/// <summary>An immutable searchable entry. The payload is the <c>AppEntry</c> or <c>IKeynovaCommand</c>.</summary>
public sealed class SearchItem
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public string? Subtitle { get; init; }

    /// <summary>A second line under the title, e.g. a Linux application's Comment.</summary>
    public string? Caption { get; init; }

    public required SearchItemKind Kind { get; init; }

    public required object Payload { get; init; }

    public string? Alias { get; init; }

    public string? ExecutableName { get; init; }

    public string? Description { get; init; }

    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>Added to every match score; favorites use it to float upwards.</summary>
    public int Boost { get; init; }

    public string IconKey { get; init; } = "app";

    /// <summary>A color tile shown in place of the icon ("#RRGGBB" or "#RRGGBBAA").</summary>
    public string? Swatch { get; init; }
}

public static class SearchItems
{
    public const string ResultIdPrefix = "result:";

    /// <summary>Wraps a list or inline row so it can be shown and acted on like any other result.</summary>
    public static SearchItem FromListItem(Keynova.Extensions.Abstractions.ListItem item) => new()
    {
        Id = ResultIdPrefix + item.Id,
        Title = item.Title,
        Subtitle = item.Subtitle,
        Kind = SearchItemKind.Result,
        Payload = item,
        IconKey = item.IconKey,
        Swatch = item.Swatch,
    };
}

/// <param name="Highlights">Indices of matched characters in <see cref="SearchItem.Title"/>.</param>
public sealed record SearchHit(SearchItem Item, int Score, MatchKind Kind, int[] Highlights);

/// <summary>
/// Immutable in-memory index. Searching is a single linear pass with no allocations per item;
/// only the returned top results allocate. Thread-safe because nothing mutates after construction.
/// </summary>
public sealed class SearchIndex
{
    private readonly SearchItem[] _items;

    public SearchIndex(IEnumerable<SearchItem> items)
    {
        _items = items.ToArray();
        Version = Interlocked.Increment(ref _nextVersion);
    }

    private static long _nextVersion;

    public static SearchIndex Empty { get; } = new([]);

    /// <summary>Unique per instance; lets consumers cache derived data.</summary>
    public long Version { get; }

    public IReadOnlyList<SearchItem> Items => _items;

    public int Count => _items.Length;

    public IReadOnlyList<SearchHit> Search(string? query, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var trimmed = (query ?? string.Empty).AsSpan().Trim();
        if (trimmed.IsEmpty || _items.Length == 0)
        {
            return [];
        }

        if (trimmed.Length > FuzzyMatcher.MaxQueryLength)
        {
            trimmed = trimmed[..FuzzyMatcher.MaxQueryLength];
        }

        Span<int> positions = stackalloc int[trimmed.Length];
        var candidates = new List<(int Score, int Index, MatchKind Kind)>();
        for (var i = 0; i < _items.Length; i++)
        {
            if ((i & 127) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var (score, kind) = ScoreItem(_items[i], trimmed, positions);
            if (kind != MatchKind.None)
            {
                candidates.Add((score + _items[i].Boost, i, kind));
            }
        }

        candidates.Sort((a, b) => Compare(a, b));
        var count = Math.Min(limit, candidates.Count);
        var hits = new SearchHit[count];
        for (var i = 0; i < count; i++)
        {
            var (score, index, kind) = candidates[i];
            var item = _items[index];
            var title = FuzzyMatcher.Match(trimmed, item.Title, positions);
            hits[i] = new SearchHit(item, score, kind, title.IsMatch ? positions[..title.MatchedCount].ToArray() : []);
        }

        return hits;
    }

    private int Compare((int Score, int Index, MatchKind Kind) a, (int Score, int Index, MatchKind Kind) b)
    {
        var byScore = b.Score.CompareTo(a.Score);
        if (byScore != 0)
        {
            return byScore;
        }

        var x = _items[a.Index];
        var y = _items[b.Index];
        var byLength = x.Title.Length.CompareTo(y.Title.Length);
        if (byLength != 0)
        {
            return byLength;
        }

        var byTitle = string.Compare(x.Title, y.Title, StringComparison.OrdinalIgnoreCase);
        return byTitle != 0 ? byTitle : string.CompareOrdinal(x.Id, y.Id);
    }

    private static (int Score, MatchKind Kind) ScoreItem(SearchItem item, ReadOnlySpan<char> query, Span<int> positions)
    {
        var best = 0;
        var bestKind = MatchKind.None;

        void Consider(int score, MatchKind kind)
        {
            if (score > best)
            {
                best = score;
                bestKind = kind;
            }
        }

        if (item.Alias is { Length: > 0 } alias)
        {
            if (alias.AsSpan().Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                Consider(1100, MatchKind.Exact);
            }
            else if (alias.AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase))
            {
                Consider(950, MatchKind.Prefix);
            }
        }

        var title = FuzzyMatcher.Match(query, item.Title, positions);
        if (title.IsMatch)
        {
            Consider(title.Score, title.Kind);
        }

        foreach (var keyword in item.Keywords)
        {
            var match = FuzzyMatcher.Match(query, keyword, positions);
            if (match.Kind >= MatchKind.WordPrefix)
            {
                Consider(match.Score * 3 / 4, match.Kind);
            }
        }

        if (item.ExecutableName is { Length: > 0 } executable)
        {
            var match = FuzzyMatcher.Match(query, executable, positions);
            if (match.Kind >= MatchKind.Prefix)
            {
                Consider(match.Score * 7 / 10, match.Kind);
            }
        }

        if (query.Length >= 3 && item.Description is { Length: > 0 } description
            && description.AsSpan().IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            Consider(150, MatchKind.Contains);
        }

        return (best, bestKind);
    }
}
