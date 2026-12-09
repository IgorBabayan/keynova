namespace Keynova.Application.Search;

/// <summary>Match strength, strongest last. Used to explain and order results.</summary>
public enum MatchKind
{
    None,
    /// <summary>Characters in order, starting mid-word.</summary>
    Fuzzy,
    /// <summary>The query appears as a substring starting mid-word.</summary>
    Contains,
    /// <summary>Characters in order, starting at a word boundary ("rd" in "Rider").</summary>
    WordFuzzy,
    Acronym,
    WordPrefix,
    Prefix,
    Exact,
}

public readonly record struct MatchResult(int Score, MatchKind Kind, int MatchedCount)
{
    public static MatchResult None { get; } = new(0, MatchKind.None, 0);

    public bool IsMatch => Kind != MatchKind.None;
}

/// <summary>
/// Allocation-free, case-insensitive matcher. Scores are deterministic and banded by
/// <see cref="MatchKind"/> so that exact and prefix matches always outrank weak fuzzy ones:
/// Exact 1000, Prefix 850–900, WordPrefix 750–800, Acronym 650–720, WordFuzzy 401–640, Contains 300–350, Fuzzy 1–250.
/// </summary>
public static class FuzzyMatcher
{
    public const int MaxQueryLength = 128;

    /// <summary>
    /// Matches <paramref name="query"/> against <paramref name="text"/>. Indices of matched characters in
    /// <paramref name="text"/> are written to <paramref name="positions"/> (which must hold at least
    /// <c>query.Length</c> items) for highlighting.
    /// </summary>
    public static MatchResult Match(ReadOnlySpan<char> query, ReadOnlySpan<char> text, Span<int> positions)
    {
        if (query.IsEmpty || text.IsEmpty || query.Length > text.Length)
        {
            return MatchResult.None;
        }

        if (positions.Length < query.Length)
        {
            throw new ArgumentException("The positions buffer is smaller than the query.", nameof(positions));
        }

        var n = query.Length;
        if (text.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            FillRange(positions, 0, n);
            return n == text.Length
                ? new MatchResult(1000, MatchKind.Exact, n)
                : new MatchResult(900 - Math.Min(text.Length - n, 50), MatchKind.Prefix, n);
        }

        for (var i = 1; i <= text.Length - n; i++)
        {
            if (IsWordStart(text, i) && text[i..].StartsWith(query, StringComparison.OrdinalIgnoreCase))
            {
                FillRange(positions, i, n);
                return new MatchResult(800 - Math.Min(i, 50), MatchKind.WordPrefix, n);
            }
        }

        var acronym = MatchAcronym(query, text, positions);
        if (acronym.IsMatch)
        {
            return acronym;
        }

        // A subsequence anchored at a word start ("rd" → "Rider") is a stronger signal than
        // the same letters appearing together mid-word ("rd" → "Discord").
        var fuzzy = MatchFuzzy(query, text, positions);
        if (fuzzy.Kind == MatchKind.WordFuzzy)
        {
            return fuzzy;
        }

        var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            FillRange(positions, index, n);
            return new MatchResult(350 - Math.Min(index, 50), MatchKind.Contains, n);
        }

        return fuzzy;
    }

    /// <summary>Convenience overload that allocates the positions array; for tests and non-hot paths.</summary>
    public static (MatchResult Result, int[] Positions) Match(string query, string text)
    {
        var length = Math.Min(query.Length, MaxQueryLength);
        Span<int> buffer = stackalloc int[Math.Max(length, 1)];
        var result = Match(query.AsSpan(0, length), text, buffer);
        return (result, result.IsMatch ? buffer[..result.MatchedCount].ToArray() : []);
    }

    internal static bool IsWordStart(ReadOnlySpan<char> text, int index)
    {
        if (index == 0)
        {
            return true;
        }

        var current = text[index];
        var previous = text[index - 1];
        if (!char.IsLetterOrDigit(previous))
        {
            return char.IsLetterOrDigit(current);
        }

        return (char.IsLower(previous) && char.IsUpper(current))
            || (char.IsLetter(previous) && char.IsDigit(current));
    }

    private static MatchResult MatchAcronym(ReadOnlySpan<char> query, ReadOnlySpan<char> text, Span<int> positions)
    {
        var matched = 0;
        var words = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (!IsWordStart(text, i))
            {
                continue;
            }

            words++;
            if (matched < query.Length && EqualsIgnoreCase(text[i], query[matched]))
            {
                positions[matched++] = i;
            }
        }

        if (matched != query.Length || query.Length < 2)
        {
            return MatchResult.None;
        }

        var score = 700 + (positions[0] == 0 ? 20 : 0) - Math.Min((words - matched) * 5, 50);
        return new MatchResult(score, MatchKind.Acronym, matched);
    }

    private static MatchResult MatchFuzzy(ReadOnlySpan<char> query, ReadOnlySpan<char> text, Span<int> positions)
    {
        var score = 100;
        var t = 0;
        for (var q = 0; q < query.Length; q++)
        {
            var found = -1;
            var firstAny = -1;
            for (var i = t; i < text.Length; i++)
            {
                if (!EqualsIgnoreCase(text[i], query[q]))
                {
                    continue;
                }

                if (firstAny < 0)
                {
                    firstAny = i;
                }

                // Prefer the next word start, unless the plain match keeps a run going.
                if (IsWordStart(text, i) || (q > 0 && i == positions[q - 1] + 1))
                {
                    found = i;
                    break;
                }
            }

            if (firstAny < 0)
            {
                return MatchResult.None;
            }

            if (found < 0)
            {
                found = firstAny;
            }

            if (IsWordStart(text, found))
            {
                score += 15;
            }

            if (q > 0 && found == positions[q - 1] + 1)
            {
                score += 10;
            }
            else
            {
                score -= Math.Min(found - t, 10);
            }

            positions[q] = found;
            t = found + 1;
        }

        score -= Math.Min((text.Length - query.Length) / 4, 20);
        if (IsWordStart(text, positions[0]))
        {
            return new MatchResult(Math.Clamp(score + 300, 401, 640), MatchKind.WordFuzzy, query.Length);
        }

        score -= Math.Min(positions[0], 20);
        return new MatchResult(Math.Clamp(score, 1, 250), MatchKind.Fuzzy, query.Length);
    }

    private static void FillRange(Span<int> positions, int start, int count)
    {
        for (var i = 0; i < count; i++)
        {
            positions[i] = start + i;
        }
    }

    private static bool EqualsIgnoreCase(char a, char b) =>
        a == b || char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
}
