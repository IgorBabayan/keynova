using System.Globalization;
using System.Text;

namespace Keynova.Application.Settings;

/// <summary>Saved text pasted from the launcher, found by name or keyword. <see cref="Text"/> may hold placeholders (<see cref="SnippetTemplate"/>).</summary>
public sealed record Snippet
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>One lower-case word that finds the snippet, such as "sig" or ";addr".</summary>
    public string? Keyword { get; set; }

    public string Text { get; set; } = string.Empty;

    /// <summary>Lower-case, without spaces, at most <see cref="Snippets.MaxKeywordLength"/> characters; null when empty or unusable.</summary>
    public static string? NormalizeKeyword(string? keyword)
    {
        var trimmed = keyword?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > Snippets.MaxKeywordLength || trimmed.Any(char.IsWhiteSpace) ? null : trimmed;
    }
}

public static class Snippets
{
    public const int MaxNameLength = 80;
    public const int MaxKeywordLength = 32;
    public const int MaxTextLength = 20_000;

    /// <summary>What stops a snippet from being saved, or null. Shared by Create Snippet and Settings.</summary>
    /// <param name="editingId">The snippet being edited, whose own keyword doesn't count as taken.</param>
    public static string? Problem(IReadOnlyList<Snippet> existing, string? editingId, string name, string? keywordText, string? keyword, string text) =>
        name.Length == 0 ? "Enter a name."
        : string.IsNullOrEmpty(text) ? "Enter the text to paste."
        : !string.IsNullOrWhiteSpace(keywordText) && keyword is null ? $"Use one word (at most {MaxKeywordLength} characters) as the keyword, e.g. sig."
        : keyword is not null && existing.Any(s => s.Id != editingId && s.Keyword == keyword) ? $"“{keyword}” is already the keyword of another snippet."
        : SnippetTemplate.Validate(text);

    /// <summary>The first line, shortened, for a row's subtitle; " …" marks that more lines follow.</summary>
    public static string Preview(string text, int maxLength = 70)
    {
        var span = text.AsSpan().TrimStart();
        var newline = span.IndexOfAny('\r', '\n');
        var first = (newline < 0 ? span : span[..newline]).TrimEnd();
        return first.Length > maxLength
            ? string.Concat(first[..(maxLength - 1)], "…")
            : newline < 0 ? first.ToString() : string.Concat(first, " …");
    }

    /// <summary>Drops entries without a name or text, trims them and keeps each keyword on its first snippet only.</summary>
    public static Snippet[] Normalize(IReadOnlyList<Snippet>? snippets)
    {
        var keywords = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<Snippet>();
        foreach (var snippet in snippets ?? [])
        {
            if (snippet is null || string.IsNullOrWhiteSpace(snippet.Name) || string.IsNullOrEmpty(snippet.Text))
            {
                continue;
            }

            var keyword = Snippet.NormalizeKeyword(snippet.Keyword);
            var id = string.IsNullOrWhiteSpace(snippet.Id) || !ids.Add(snippet.Id) ? Guid.NewGuid().ToString("n") : snippet.Id;
            ids.Add(id);
            var name = snippet.Name.Trim();
            result.Add(snippet with
            {
                Id = id,
                Name = name.Length > MaxNameLength ? name[..MaxNameLength] : name,
                Keyword = keyword is not null && keywords.Add(keyword) ? keyword : null,
                Text = snippet.Text.Length > MaxTextLength ? snippet.Text[..MaxTextLength] : snippet.Text,
            });
        }

        return result.ToArray();
    }
}

/// <summary>
/// Placeholders in snippet text, filled in when the snippet is pasted or copied:
/// <c>{date}</c>, <c>{time}</c> and <c>{datetime}</c> in the user's format, or with a .NET format after a colon
/// (<c>{date:yyyy-MM-dd}</c>, <c>{time:HH:mm}</c>); <c>{clipboard}</c> for the copied text; <c>{uuid}</c> for a new
/// identifier. <c>{{</c> and <c>}}</c> write braces. Anything else in braces is kept as written.
/// </summary>
public static class SnippetTemplate
{
    /// <summary>Shown in Settings and the launcher as a reminder.</summary>
    public const string Help = "Placeholders: {date}, {time}, {datetime}, {date:yyyy-MM-dd}, {clipboard}, {uuid}. Write {{ for a brace.";

    /// <summary>Whether pasting has to read the clipboard first.</summary>
    public static bool UsesClipboard(string text) => text.Contains("{clipboard}", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the text has anything to fill in; plain text is pasted as it is.</summary>
    public static bool HasPlaceholders(string text) => text.AsSpan().IndexOfAny('{', '}') >= 0;

    /// <param name="now">The local time used for dates and times.</param>
    /// <param name="clipboard">The clipboard's text, read only when <see cref="UsesClipboard"/> says so.</param>
    public static string Expand(string text, DateTimeOffset now, CultureInfo culture, string? clipboard = null, Func<Guid>? newGuid = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!HasPlaceholders(text))
        {
            return text;
        }

        var result = new StringBuilder(text.Length + 16);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if ((c is '{' or '}') && i + 1 < text.Length && text[i + 1] == c)
            {
                result.Append(c);
                i += 2;
                continue;
            }

            if (c == '{' && TryRead(text, i, out var name, out var format, out var end)
                && Fill(name, format, now, culture, clipboard, newGuid) is { } value)
            {
                result.Append(value);
                i = end + 1;
                continue;
            }

            result.Append(c);
            i++;
        }

        return result.ToString();
    }

    /// <summary>The first placeholder that won't be filled in (unknown name or bad format), or null when all are fine.</summary>
    public static string? Validate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '{' && i + 1 < text.Length && text[i + 1] == '{')
            {
                i++;
                continue;
            }

            if (text[i] != '{')
            {
                continue;
            }

            if (!TryRead(text, i, out var name, out var format, out var end))
            {
                return "A “{” has no closing “}”. Write {{ for a brace.";
            }

            if (Fill(name, format, DateTimeOffset.UnixEpoch, CultureInfo.InvariantCulture, string.Empty, static () => Guid.Empty) is null)
            {
                return $"“{text[i..(end + 1)]}” isn't a placeholder Keynova knows. {Help}";
            }

            i = end;
        }

        return null;
    }

    private static bool TryRead(string text, int start, out string name, out string? format, out int end)
    {
        name = string.Empty;
        format = null;
        end = text.IndexOf('}', start + 1);
        if (end < 0 || end - start > 64)
        {
            return false;
        }

        var inner = text.AsSpan(start + 1, end - start - 1);
        var colon = inner.IndexOf(':');
        name = (colon < 0 ? inner : inner[..colon]).Trim().ToString();
        format = colon < 0 ? null : inner[(colon + 1)..].ToString();
        return name.Length > 0;
    }

    private static string? Fill(string name, string? format, DateTimeOffset now, CultureInfo culture, string? clipboard, Func<Guid>? newGuid)
    {
        var defaultFormat = name.ToLowerInvariant() switch
        {
            "date" => "d",
            "time" => "t",
            "datetime" => "g",
            _ => null,
        };

        if (defaultFormat is not null)
        {
            if (format is { Length: 0 })
            {
                return null;
            }

            try
            {
                return now.ToString(format ?? defaultFormat, culture);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        if (format is not null)
        {
            return null;
        }

        return name.ToLowerInvariant() switch
        {
            "clipboard" => clipboard ?? string.Empty,
            "uuid" => (newGuid ?? Guid.NewGuid)().ToString(),
            _ => null,
        };
    }
}
