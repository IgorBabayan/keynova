using Keynova.Application.Catalog;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>Recognises web addresses and local paths typed into the search box.</summary>
public static class TypedTargets
{
    // Generic and popular country domains. Two-letter endings that are common file extensions
    // (.md, .py, .sh, .rs, .cs, .ps, .pl…) are left out so "readme.md" is not taken for a website.
    private static readonly HashSet<string> TopLevelDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "org", "net", "io", "dev", "app", "ai", "co", "me", "info", "biz", "edu", "gov", "mil", "int",
        "xyz", "site", "online", "tech", "blog", "cloud", "page", "news", "shop", "store", "live", "tv", "fm",
        "gg", "so", "ua", "uk", "de", "fr", "it", "es", "nl", "be", "ch", "at", "se", "no", "dk", "fi",
        "ie", "cz", "sk", "hu", "ro", "bg", "gr", "lt", "lv", "ee", "ca", "us", "mx", "br", "ar", "cl", "au",
        "nz", "jp", "kr", "cn", "tw", "hk", "sg", "in", "id", "th", "vn", "tr", "il", "za", "eu", "ru", "by",
        "kz", "ge", "am", "az", "ly", "to", "cc", "ws", "is", "lu", "pt", "su",
    };

    /// <summary>A web address: with http(s)://, or a bare host such as "github.com/x" or "localhost:3000".</summary>
    public static Uri? ParseWebAddress(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length is 0 or > 2048 || trimmed.Any(char.IsWhiteSpace))
        {
            return null;
        }

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(trimmed, UriKind.Absolute, out var full) && full.Host.Length > 0 ? full : null;
        }

        if (trimmed.Contains("://", StringComparison.Ordinal) || trimmed.StartsWith('/') || trimmed.StartsWith('\\'))
        {
            return null;
        }

        if (!Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            return null;
        }

        var host = uri.Host;
        var hasMore = uri.AbsolutePath.Length > 1 || !uri.IsDefaultPort || uri.Query.Length > 0;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return hasMore || trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? new Uri("http://" + trimmed) : null;
        }

        if (uri.HostNameType == UriHostNameType.IPv4)
        {
            // "1.5" is a number (.NET would read it as 1.0.0.5), "192.168.1.1" is an address: count what was typed.
            var typedHost = trimmed.Split('/', ':', '?', '#')[0];
            return typedHost.Count(c => c == '.') == 3 ? new Uri("http://" + trimmed) : null;
        }

        var lastDot = host.LastIndexOf('.');
        if (uri.HostNameType != UriHostNameType.Dns || lastDot <= 0)
        {
            return null;
        }

        var tld = host[(lastDot + 1)..];
        return TopLevelDomains.Contains(tld) || (hasMore && tld.Length >= 2 && tld.All(char.IsAsciiLetter)) || host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            ? uri
            : null;
    }

    /// <summary>
    /// An absolute local path ("C:\Users", "/etc", "~/Downloads") that exists, with "~" expanded.
    /// Network paths are ignored so typing never waits on a slow share.
    /// </summary>
    public static string? ParseExistingPath(string text, string? home = null)
    {
        var trimmed = text.Trim().Trim('"');
        if (trimmed.Length is < 1 or > 1024 || trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (trimmed == "~")
        {
            trimmed = home;
        }
        else if (trimmed.StartsWith("~/", StringComparison.Ordinal) || trimmed.StartsWith(@"~\", StringComparison.Ordinal))
        {
            trimmed = Path.Combine(home, trimmed[2..]);
        }

        var looksAbsolute = OperatingSystem.IsWindows()
            ? trimmed.Length >= 3 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':' && trimmed[2] is '\\' or '/'
            : trimmed.StartsWith('/');
        if (!looksAbsolute || trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return null;
        }

        try
        {
            if (OperatingSystem.IsWindows() && new DriveInfo(trimmed[..1]).DriveType is DriveType.Network or DriveType.NoRootDirectory)
            {
                return null;
            }

            return File.Exists(trimmed) || Directory.Exists(trimmed) ? trimmed : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Opens a typed web address, file or folder.</summary>
public sealed class OpenTypedTargetProvider(IShellService shell, IClipboardService clipboard) : IInlineResultProvider
{
    public const string ProviderId = "keynova.open-url";

    public string Id => ProviderId;

    public string Title => "Open URL and Paths";

    public string Description => "Type a web address (github.com) or a path (C:\\Users, ~/Downloads)";

    public string IconKey => "globe";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        if (TypedTargets.ParseWebAddress(query) is { } url)
        {
            return
            [
                new InlineResult(new ListItem
                {
                    Id = "open-url",
                    Title = $"Open {url.Host}{(url.AbsolutePath.Length > 1 ? url.AbsolutePath : string.Empty)}",
                    Subtitle = url.AbsoluteUri,
                    IconKey = "globe",
                    Accessory = "Open URL",
                    Actions =
                    [
                        new ItemAction("open-url", "Open in Browser", "globe", ct => Results.FromLaunch(shell.OpenUrlAsync(url, ct))),
                        new ItemAction("copy-url", "Copy URL", "copy", ct => Results.CopyAsync(clipboard, url.AbsoluteUri, ct)),
                    ],
                }, InlinePlacement.Top),
            ];
        }

        if (TypedTargets.ParseExistingPath(query) is { } path)
        {
            return [new InlineResult(FileItems.Create(path, Directory.Exists(path), shell, clipboard, home: null), InlinePlacement.Top)];
        }

        return [];
    }
}

/// <summary>"Search Google for …" at the bottom of every search.</summary>
public sealed class WebSearchProvider(IShellService shell, ISettingsService settings) : IInlineResultProvider
{
    public const string ProviderId = "keynova.web-search";

    public string Id => ProviderId;

    public string Title => "Search the Web";

    public string Description => "Offers a web search for whatever you type";

    public string IconKey => "search";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        var current = settings.Current;
        var engine = current.WebSearch;
        if (SearchShortcutProvider.Handles(current, query) || LinkTemplates.Build(engine.Template, query) is not { } url)
        {
            return [];
        }

        return
        [
            new InlineResult(new ListItem
            {
                Id = "web-search",
                Title = $"Search {engine.Name} for “{Results.Shorten(query)}”",
                IconKey = IconKey,
                Accessory = Title,
                Actions = [new ItemAction("search-web", $"Search {engine.Name}", "search", ct => Results.FromLaunch(shell.OpenUrlAsync(url, ct)))],
            }, InlinePlacement.Fallback),
        ];
    }
}

/// <summary>Quick Links in the main search index, found by name or keyword like applications.</summary>
public sealed class QuickLinkSource : IItemSource, IDisposable
{
    private readonly IShellService _shell;
    private readonly IClipboardService _clipboard;
    private readonly ISettingsService _settings;
    private IReadOnlyList<QuickLink> _links;

    public QuickLinkSource(IShellService shell, IClipboardService clipboard, ISettingsService settings)
    {
        _shell = shell;
        _clipboard = clipboard;
        _settings = settings;
        _links = settings.Current.QuickLinks;
        settings.Changed += OnSettingsChanged;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<ListItem> GetItems() =>
        _settings.Current.QuickLinks.Select(link => new ListItem
        {
            Id = link.Id,
            Title = link.Name,
            Subtitle = link.TakesQuery ? $"Type “{QuickLinks.Trigger(link)} ” and the text" : QuickLinks.Display(link.Url),
            IconKey = "link",
            Keywords = link.Keyword is { } keyword ? [keyword] : [],
            Actions = link.TakesQuery
                ? [new ItemAction("enter-text", "Enter Text…", "link", _ => Task.FromResult(CommandResult.ReplaceQuery(QuickLinks.Trigger(link) + " ")), HidesLauncher: false)]
                : QuickLinks.Actions(link, null, _shell, _clipboard),
        }).ToArray();

    public void Dispose() => _settings.Changed -= OnSettingsChanged;

    private void OnSettingsChanged(object? sender, KeynovaSettings settings)
    {
        // Settings are normalized into new lists on every change: compare the links themselves.
        if (!settings.QuickLinks.SequenceEqual(_links))
        {
            _links = settings.QuickLinks;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>Quick Links that take text: "gh keynova" opens the GitHub search; they also offer themselves as fallbacks.</summary>
public sealed class QuickLinkQueryProvider(IShellService shell, IClipboardService clipboard, ISettingsService settings) : IInlineResultProvider
{
    public const string ProviderId = "keynova.quick-links";

    public string Id => ProviderId;

    public string Title => "Quick Links";

    public string Description => "Saved links; with {query} in the URL, type the keyword, a space and the text";

    public string IconKey => "link";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        var current = settings.Current;
        var links = current.QuickLinks;
        if (links.Count == 0)
        {
            return [];
        }

        // "!g:…" belongs to the search shortcuts: no "Search <link> for “!g:…”" fallbacks.
        var offerFallbacks = !SearchShortcutProvider.Handles(current, query);
        var results = new List<InlineResult>();
        foreach (var link in links)
        {
            if (!link.TakesQuery)
            {
                continue;
            }

            var trigger = QuickLinks.Trigger(link);
            if (query.Length > trigger.Length + 1
                && query.StartsWith(trigger, StringComparison.OrdinalIgnoreCase)
                && query[trigger.Length] == ' ')
            {
                var text = query[(trigger.Length + 1)..].Trim();
                if (text.Length > 0 && Item(link, text, "keyword") is { } keywordItem)
                {
                    results.Insert(0, new InlineResult(keywordItem, InlinePlacement.Top));
                }
            }
            else if (offerFallbacks && Item(link, query, "fallback") is { } fallback)
            {
                results.Add(new InlineResult(fallback, InlinePlacement.Fallback));
            }
        }

        return results;
    }

    private ListItem? Item(QuickLink link, string text, string kind) =>
        LinkTemplates.Build(link.Url, text) is null
            ? null
            : new ListItem
            {
                Id = $"quick-link-{kind}-{link.Id}",
                Title = $"Search {link.Name} for “{Results.Shorten(text)}”",
                IconKey = "link",
                Accessory = "Quick Link",
                Actions = QuickLinks.Actions(link, text, shell, clipboard),
            };
}

internal static class QuickLinks
{
    /// <summary>What is typed before the text: the keyword, or the name when there is none.</summary>
    public static string Trigger(QuickLink link) => link.Keyword ?? link.Name.ToLowerInvariant();

    public static string Display(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host + (uri.AbsolutePath.Length > 1 ? uri.AbsolutePath : string.Empty) : url;

    public static IReadOnlyList<ItemAction> Actions(QuickLink link, string? text, IShellService shell, IClipboardService clipboard)
    {
        var url = LinkTemplates.Build(link.Url, text);
        if (url is null)
        {
            return [new ItemAction("open-link", "Open Link", "link", _ => Task.FromResult(CommandResult.Failed($"The link of {link.Name} is not a valid URL.")))];
        }

        return
        [
            new ItemAction("open-link", "Open Link", "link", ct => Results.FromLaunch(shell.OpenUrlAsync(url, ct))),
            new ItemAction("copy-url", "Copy URL", "copy", ct => Results.CopyAsync(clipboard, url.AbsoluteUri, ct)),
        ];
    }
}

internal static class Results
{
    public static async Task<CommandResult> FromLaunch(Task<LaunchResult> launch)
    {
        var result = await launch.ConfigureAwait(false);
        return result.Status switch
        {
            LaunchStatus.Success => CommandResult.Done,
            LaunchStatus.Cancelled => new CommandResult(CommandStatus.Cancelled),
            _ => CommandResult.Failed(result.Error ?? "It couldn't be opened."),
        };
    }

    public static async Task<CommandResult> CopyAsync(IClipboardService clipboard, string text, CancellationToken cancellationToken)
    {
        await clipboard.SetTextAsync(text, cancellationToken).ConfigureAwait(false);
        return CommandResult.Done;
    }

    public static string Shorten(string text, int max = 60)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : string.Concat(trimmed.AsSpan(0, max - 1), "…");
    }
}
