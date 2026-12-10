using System.Text.RegularExpressions;

namespace Keynova.Application.Settings;

public enum WebSearchEngine
{
    Google,
    DuckDuckGo,
    Bing,
    Brave,
    Custom,
}

public sealed record WebSearchSettings
{
    public WebSearchEngine Engine { get; set; } = WebSearchEngine.Google;

    /// <summary>Used when <see cref="Engine"/> is <see cref="WebSearchEngine.Custom"/>; contains {query}.</summary>
    public string? CustomUrl { get; set; }

    public string Name => Engine switch
    {
        WebSearchEngine.Google => "Google",
        WebSearchEngine.DuckDuckGo => "DuckDuckGo",
        WebSearchEngine.Bing => "Bing",
        WebSearchEngine.Brave => "Brave Search",
        _ => CustomUrl is { } url && Uri.TryCreate(url.Replace(LinkTemplates.Placeholder, "x", StringComparison.OrdinalIgnoreCase), UriKind.Absolute, out var uri) ? uri.Host : "the web",
    };

    public string Template => Engine switch
    {
        WebSearchEngine.Google => "https://www.google.com/search?q={query}",
        WebSearchEngine.DuckDuckGo => "https://duckduckgo.com/?q={query}",
        WebSearchEngine.Bing => "https://www.bing.com/search?q={query}",
        WebSearchEngine.Brave => "https://search.brave.com/search?q={query}",
        _ => CustomUrl ?? string.Empty,
    };

    public WebSearchSettings Normalize() =>
        Engine == WebSearchEngine.Custom && (CustomUrl is null || !LinkTemplates.HasPlaceholder(CustomUrl) || LinkTemplates.Validate(CustomUrl) is not null)
            ? this with { Engine = WebSearchEngine.Google }
            : Enum.IsDefined(Engine) ? this : this with { Engine = WebSearchEngine.Google };
}

/// <summary>A saved link. With {query} in the URL it takes text: type the keyword, a space and the text.</summary>
public sealed record QuickLink
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    /// <summary>Single lower-case word typed before the text, such as "gh".</summary>
    public string? Keyword { get; set; }

    public bool TakesQuery => LinkTemplates.HasPlaceholder(Url);

    public static string? NormalizeKeyword(string? keyword)
    {
        var trimmed = keyword?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(trimmed) || trimmed.Any(char.IsWhiteSpace) ? null : trimmed;
    }
}

public sealed record FileSearchSettings
{
    /// <summary>Folders searched by Search Files. Empty means the user's home folders (Desktop, Documents, Downloads…).</summary>
    public IReadOnlyList<string> Folders { get; set; } = [];

    public bool IncludeHidden { get; set; }

    public FileSearchSettings Normalize() => this with
    {
        Folders = (Folders ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
    };
}

public sealed record ClipboardHistorySettings
{
    public const int MinEntries = 10;
    public const int MaxEntriesLimit = 500;

    /// <summary>Off by default: nothing is recorded until the user turns it on. History is kept in memory only.</summary>
    public bool Enabled { get; set; }

    public int MaxEntries { get; set; } = 50;

    /// <summary>Executable names (such as "KeePassXC.exe") whose copies are never recorded.</summary>
    public IReadOnlyList<string> ExcludedApplications { get; set; } = [];

    public ClipboardHistorySettings Normalize() => this with
    {
        MaxEntries = Math.Clamp(MaxEntries, MinEntries, MaxEntriesLimit),
        ExcludedApplications = (ExcludedApplications ?? []).Select(a => a.Trim()).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
    };
}

/// <summary>URL templates for web search and Quick Links.</summary>
public static partial class LinkTemplates
{
    public const string Placeholder = "{query}";

    // Schemes that could run code or open local files if a link were crafted badly.
    private static readonly string[] BlockedSchemes = ["file", "javascript", "data", "vbscript", "about", "blob"];

    public static bool HasPlaceholder(string template) => template.Contains(Placeholder, StringComparison.OrdinalIgnoreCase);

    /// <summary>Replaces {query} with the URL-encoded text. Null when the result isn't an allowed absolute URL.</summary>
    public static Uri? Build(string template, string? query)
    {
        var url = PlaceholderPattern().Replace(template.Trim(), _ => Uri.EscapeDataString(query ?? string.Empty));
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsAllowed(uri) ? uri : null;
    }

    /// <summary>A message describing what is wrong with <paramref name="template"/>, or null when it is usable.</summary>
    public static string? Validate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return "Enter a URL.";
        }

        if (!Uri.TryCreate(PlaceholderPattern().Replace(template.Trim(), "test"), UriKind.Absolute, out var uri))
        {
            return "Enter a full URL such as https://example.com/search?q={query}.";
        }

        return IsAllowed(uri) ? null : $"Links with \"{uri.Scheme}:\" can't be opened from Keynova.";
    }

    private static bool IsAllowed(Uri uri) =>
        uri.IsAbsoluteUri
        && !uri.IsFile
        && !uri.IsUnc
        && uri.Scheme.Length > 1 // "C:\..." parses as a scheme
        && !BlockedSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\{query\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();
}
