using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Keynova.Application.Settings;

namespace Keynova.Presentation.ViewModels.Settings;

public sealed record QuickLinkRow(string Id, string Name, string Url, string? Keyword)
{
    public bool HasKeyword => Keyword is not null;

    public bool TakesQuery => LinkTemplates.HasPlaceholder(Url);
}

/// <summary>A search shortcut as listed in Settings; <see cref="Detail"/> is the URL, or the provider and model it asks.</summary>
public sealed record SearchShortcutRow(string Id, string Name, string Keyword, string Trigger, string Detail, bool IsAi);

/// <summary>A snippet as listed in Settings: its name, keyword and the first line of its text.</summary>
public sealed record SnippetRow(string Id, string Name, string? Keyword, string Preview)
{
    public bool HasKeyword => Keyword is not null;
}

/// <summary>Settings of the built-in commands: web search, search shortcuts, Quick Links, snippets, Search Files and Clipboard History.</summary>
public sealed partial class CommandSettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly Func<string, Task<string?>> _pickFolder;
    private readonly Action<string, bool> _status;
    private string? _editingId;
    private string? _editingShortcutId;
    private string? _editingSnippetId;

    public CommandSettingsViewModel(ISettingsService settings, bool clipboardSupported, Func<string, Task<string?>> pickFolder, Action<string, bool> status)
    {
        _settings = settings;
        _pickFolder = pickFolder;
        _status = status;
        IsClipboardSupported = clipboardSupported;
        LinkName = string.Empty;
        LinkUrl = string.Empty;
        LinkKeyword = string.Empty;
        ShortcutName = string.Empty;
        ShortcutKeyword = string.Empty;
        ShortcutUrl = string.Empty;
        SnippetName = string.Empty;
        SnippetKeyword = string.Empty;
        SnippetText = string.Empty;
        CustomSearchUrl = settings.Current.WebSearch.CustomUrl ?? string.Empty;
        Load(settings.Current);
    }

    // ── Web search ────────────────────────────────────────────────────────────

    public IReadOnlyList<Choice<WebSearchEngine>> Engines { get; } =
    [
        new(WebSearchEngine.Google, "Google", "search"),
        new(WebSearchEngine.DuckDuckGo, "DuckDuckGo", "search"),
        new(WebSearchEngine.Bing, "Bing", "search"),
        new(WebSearchEngine.Brave, "Brave Search", "search"),
        new(WebSearchEngine.Custom, "Custom URL", "link"),
    ];

    public Choice<WebSearchEngine> SelectedEngine
    {
        get => Engines.First(e => e.Value == (IsCustomEngine ? WebSearchEngine.Custom : _settings.Current.WebSearch.Engine));
        set
        {
            if (value is null)
            {
                return;
            }

            if (value.Value == WebSearchEngine.Custom)
            {
                // Takes effect once a valid URL is saved.
                IsCustomEngine = true;
                return;
            }

            IsCustomEngine = false;
            CustomSearchError = null;
            Save(s => s with { WebSearch = s.WebSearch with { Engine = value.Value } });
        }
    }

    [ObservableProperty]
    public partial bool IsCustomEngine { get; private set; }

    [ObservableProperty]
    public partial string CustomSearchUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomSearchError))]
    public partial string? CustomSearchError { get; private set; }

    public bool HasCustomSearchError => CustomSearchError is not null;

    [RelayCommand]
    private void SaveCustomSearch()
    {
        var url = CustomSearchUrl.Trim();
        var error = LinkTemplates.Validate(url) ?? (LinkTemplates.HasPlaceholder(url) ? null : "Put {query} where the search text goes.");
        CustomSearchError = error;
        if (error is null)
        {
            Save(s => s with { WebSearch = new WebSearchSettings { Engine = WebSearchEngine.Custom, CustomUrl = url } });
            _status("Web search uses your URL.", false);
        }
    }

    // ── Search Shortcuts ──────────────────────────────────────────────────────

    public ObservableCollection<SearchShortcutRow> SearchShortcuts { get; } = [];

    public bool HasSearchShortcuts => SearchShortcuts.Count > 0;

    /// <summary>Default shortcuts that were removed or renamed away: "Restore Defaults" brings them back.</summary>
    public bool CanRestoreDefaultShortcuts =>
        Keynova.Application.Settings.SearchShortcuts.Defaults.Any(d => _settings.Current.SearchShortcuts.All(s => s.Id != d.Id));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortcutEditorTitle))]
    public partial bool IsEditingShortcut { get; private set; }

    /// <summary>AI shortcuts have no URL: only their name and keyword are edited.</summary>
    [ObservableProperty]
    public partial bool IsEditingAiShortcut { get; private set; }

    public string ShortcutEditorTitle => _editingShortcutId is null ? "New Search Shortcut" : "Edit Search Shortcut";

    [ObservableProperty]
    public partial string ShortcutName { get; set; }

    [ObservableProperty]
    public partial string ShortcutKeyword { get; set; }

    [ObservableProperty]
    public partial string ShortcutUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShortcutError))]
    public partial string? ShortcutError { get; private set; }

    public bool HasShortcutError => ShortcutError is not null;

    [RelayCommand]
    private void NewShortcut() => BeginShortcutEdit(null, string.Empty, string.Empty, "https://", isAi: false);

    [RelayCommand]
    private void EditShortcut(SearchShortcutRow row)
    {
        if (_settings.Current.SearchShortcuts.FirstOrDefault(s => s.Id == row.Id) is { } shortcut)
        {
            BeginShortcutEdit(shortcut.Id, shortcut.Name, shortcut.Keyword, shortcut.Url, shortcut.IsAi);
        }
    }

    [RelayCommand]
    private void CancelShortcut()
    {
        IsEditingShortcut = false;
        IsEditingAiShortcut = false;
        ShortcutError = null;
        _editingShortcutId = null;
    }

    [RelayCommand]
    private void SaveShortcut()
    {
        var name = ShortcutName.Trim();
        var url = ShortcutUrl.Trim();
        var keyword = SearchShortcut.NormalizeKeyword(ShortcutKeyword);
        var existing = _editingShortcutId is { } editing ? _settings.Current.SearchShortcuts.FirstOrDefault(s => s.Id == editing) : null;
        var isAi = existing?.IsAi ?? false;
        ShortcutError = name.Length == 0
            ? "Enter a name."
            : keyword is null
                ? $"Enter a keyword: one word of letters or digits (at most {Keynova.Application.Settings.SearchShortcuts.MaxKeywordLength}), e.g. g."
                : _settings.Current.SearchShortcuts.Any(s => s.Id != _editingShortcutId && s.Keyword == keyword)
                    ? $"“!{keyword}:” is already used by another shortcut."
                    : isAi
                        ? null
                        : LinkTemplates.Validate(url) ?? (LinkTemplates.HasPlaceholder(url) ? null : "Put {query} where the search text goes.");
        if (ShortcutError is not null)
        {
            return;
        }

        var shortcut = existing is not null
            ? existing with { Name = name, Keyword = keyword!, Url = isAi ? string.Empty : url }
            : new SearchShortcut { Id = Guid.NewGuid().ToString("n"), Name = name, Keyword = keyword!, Url = url };
        Save(s => s with
        {
            SearchShortcuts = s.SearchShortcuts.Any(x => x.Id == shortcut.Id)
                ? s.SearchShortcuts.Select(x => x.Id == shortcut.Id ? shortcut : x).ToArray()
                : [.. s.SearchShortcuts, shortcut],
        });
        _status($"Type “{shortcut.Trigger}” and the text in the launcher to use {name}.", false);
        CancelShortcut();
    }

    [RelayCommand]
    private void RemoveShortcut(SearchShortcutRow row)
    {
        if (_editingShortcutId == row.Id)
        {
            CancelShortcut();
        }

        Save(s => s with { SearchShortcuts = s.SearchShortcuts.Where(x => x.Id != row.Id).ToArray() });
    }

    /// <summary>Adds back the default shortcuts that are missing, unless their keyword is now used by another shortcut.</summary>
    [RelayCommand]
    private void RestoreDefaultShortcuts() => Save(s =>
    {
        var missing = Keynova.Application.Settings.SearchShortcuts.Defaults
            .Where(d => s.SearchShortcuts.All(x => x.Id != d.Id && x.Keyword != d.Keyword))
            .ToArray();
        return missing.Length == 0 ? s : s with { SearchShortcuts = [.. s.SearchShortcuts, .. missing] };
    });

    // ── Quick Links ───────────────────────────────────────────────────────────

    public ObservableCollection<QuickLinkRow> QuickLinks { get; } = [];

    public bool HasQuickLinks => QuickLinks.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinkEditorTitle))]
    public partial bool IsEditingLink { get; private set; }

    public string LinkEditorTitle => _editingId is null ? "New Quick Link" : "Edit Quick Link";

    [ObservableProperty]
    public partial string LinkName { get; set; }

    [ObservableProperty]
    public partial string LinkUrl { get; set; }

    [ObservableProperty]
    public partial string LinkKeyword { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLinkError))]
    public partial string? LinkError { get; private set; }

    public bool HasLinkError => LinkError is not null;

    [RelayCommand]
    private void NewLink() => BeginEdit(null, string.Empty, "https://", string.Empty);

    [RelayCommand]
    private void EditLink(QuickLinkRow row) => BeginEdit(row.Id, row.Name, row.Url, row.Keyword ?? string.Empty);

    [RelayCommand]
    private void CancelLink()
    {
        IsEditingLink = false;
        LinkError = null;
        _editingId = null;
    }

    [RelayCommand]
    private void SaveLink()
    {
        var name = LinkName.Trim();
        var url = LinkUrl.Trim();
        var keyword = QuickLink.NormalizeKeyword(LinkKeyword);
        LinkError = name.Length == 0
            ? "Enter a name."
            : LinkTemplates.Validate(url)
              ?? (LinkKeyword.Trim().Length > 0 && keyword is null ? "The keyword must be a single word." : null)
              ?? (keyword is not null && _settings.Current.QuickLinks.Any(l => l.Id != _editingId && l.Keyword == keyword)
                  ? $"\"{keyword}\" is already the keyword of another link."
                  : null);
        if (LinkError is not null)
        {
            return;
        }

        var id = _editingId ?? Guid.NewGuid().ToString("n");
        var link = new QuickLink { Id = id, Name = name, Url = url, Keyword = keyword };
        Save(s => s with
        {
            QuickLinks = s.QuickLinks.Any(l => l.Id == id)
                ? s.QuickLinks.Select(l => l.Id == id ? link : l).ToArray()
                : [.. s.QuickLinks, link],
        });
        _status(link.TakesQuery
            ? $"Type “{keyword ?? name.ToLowerInvariant()} ” and the text in the launcher to use {name}."
            : $"Find {name} in the launcher by its name.", false);
        CancelLink();
    }

    [RelayCommand]
    private void RemoveLink(QuickLinkRow row) => Save(s => s with { QuickLinks = s.QuickLinks.Where(l => l.Id != row.Id).ToArray() });

    // ── Snippets ──────────────────────────────────────────────────────────────

    public ObservableCollection<SnippetRow> Snippets { get; } = [];

    public bool HasSnippets => Snippets.Count > 0;

    public string SnippetHelp => SnippetTemplate.Help;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SnippetEditorTitle))]
    public partial bool IsEditingSnippet { get; private set; }

    public string SnippetEditorTitle => _editingSnippetId is null ? "New Snippet" : "Edit Snippet";

    [ObservableProperty]
    public partial string SnippetName { get; set; }

    [ObservableProperty]
    public partial string SnippetKeyword { get; set; }

    [ObservableProperty]
    public partial string SnippetText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSnippetError))]
    public partial string? SnippetError { get; private set; }

    public bool HasSnippetError => SnippetError is not null;

    [RelayCommand]
    private void NewSnippet() => BeginSnippetEdit(null, string.Empty, string.Empty, string.Empty);

    [RelayCommand]
    private void EditSnippet(SnippetRow row)
    {
        if (_settings.Current.Snippets.FirstOrDefault(s => s.Id == row.Id) is { } snippet)
        {
            BeginSnippetEdit(snippet.Id, snippet.Name, snippet.Keyword ?? string.Empty, snippet.Text);
        }
    }

    [RelayCommand]
    private void CancelSnippet()
    {
        IsEditingSnippet = false;
        SnippetError = null;
        _editingSnippetId = null;
    }

    [RelayCommand]
    private void SaveSnippet()
    {
        var name = SnippetName.Trim();
        var keyword = Snippet.NormalizeKeyword(SnippetKeyword);
        SnippetError = Keynova.Application.Settings.Snippets.Problem(_settings.Current.Snippets, _editingSnippetId, name, SnippetKeyword, keyword, SnippetText);
        if (SnippetError is not null)
        {
            return;
        }

        var existing = _editingSnippetId is { } editing ? _settings.Current.Snippets.FirstOrDefault(s => s.Id == editing) : null;
        var snippet = existing is not null
            ? existing with { Name = name, Keyword = keyword, Text = SnippetText }
            : new Snippet { Id = Guid.NewGuid().ToString("n"), Name = name, Keyword = keyword, Text = SnippetText };
        Save(s => s with
        {
            Snippets = s.Snippets.Any(x => x.Id == snippet.Id)
                ? s.Snippets.Select(x => x.Id == snippet.Id ? snippet : x).ToArray()
                : [.. s.Snippets, snippet],
        });
        _status(keyword is null ? $"Search for “{name}” in the launcher to paste it." : $"Type “{keyword}” in the launcher to paste {name}.", false);
        CancelSnippet();
    }

    [RelayCommand]
    private void RemoveSnippet(SnippetRow row)
    {
        if (_editingSnippetId == row.Id)
        {
            CancelSnippet();
        }

        Save(s => s with { Snippets = s.Snippets.Where(x => x.Id != row.Id).ToArray() });
    }

    // ── Search Files ──────────────────────────────────────────────────────────

    public ObservableCollection<string> FileSearchFolders { get; } = [];

    public bool UsesHomeFolder => FileSearchFolders.Count == 0;

    public bool IncludeHiddenFiles
    {
        get => _settings.Current.FileSearch.IncludeHidden;
        set => Save(s => s with { FileSearch = s.FileSearch with { IncludeHidden = value } });
    }

    public bool ShowFilesInMainSearch
    {
        get => _settings.Current.FileSearch.ShowInMainSearch;
        set => Save(s => s with { FileSearch = s.FileSearch with { ShowInMainSearch = value } });
    }

    public bool ShowFilePreview
    {
        get => _settings.Current.FileSearch.ShowPreview;
        set => Save(s => s with { FileSearch = s.FileSearch with { ShowPreview = value } });
    }

    [RelayCommand]
    private async Task AddFileSearchFolderAsync()
    {
        if (await _pickFolder("Choose a folder to search") is not { } folder)
        {
            return;
        }

        if (_settings.Current.FileSearch.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            _status("That folder is already in the list.", false);
            return;
        }

        Save(s => s with { FileSearch = s.FileSearch with { Folders = [.. s.FileSearch.Folders, folder] } });
    }

    [RelayCommand]
    private void RemoveFileSearchFolder(string folder) =>
        Save(s => s with { FileSearch = s.FileSearch with { Folders = s.FileSearch.Folders.Where(f => f != folder).ToArray() } });

    // ── Clipboard History ─────────────────────────────────────────────────────

    public bool IsClipboardSupported { get; }

    public bool ClipboardHistoryEnabled
    {
        get => _settings.Current.ClipboardHistory.Enabled;
        set => Save(s => s with { ClipboardHistory = s.ClipboardHistory with { Enabled = value } });
    }

    public decimal ClipboardMaxEntries
    {
        get => _settings.Current.ClipboardHistory.MaxEntries;
        set => Save(s => s with { ClipboardHistory = s.ClipboardHistory with { MaxEntries = (int)Math.Round(value) } });
    }

    public int ClipboardMinEntries => ClipboardHistorySettings.MinEntries;

    public int ClipboardMaxEntriesLimit => ClipboardHistorySettings.MaxEntriesLimit;

    public ObservableCollection<string> ExcludedApplications { get; } = [];

    public bool HasExcludedApplications => ExcludedApplications.Count > 0;

    [ObservableProperty]
    public partial string NewExcludedApplication { get; set; } = string.Empty;

    [RelayCommand]
    private void AddExcludedApplication()
    {
        var name = NewExcludedApplication.Trim();
        if (name.Length == 0)
        {
            return;
        }

        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && OperatingSystem.IsWindows() && !name.Contains('.', StringComparison.Ordinal))
        {
            name += ".exe";
        }

        NewExcludedApplication = string.Empty;
        Save(s => s with { ClipboardHistory = s.ClipboardHistory with { ExcludedApplications = [.. s.ClipboardHistory.ExcludedApplications, name] } });
    }

    [RelayCommand]
    private void RemoveExcludedApplication(string name) =>
        Save(s => s with { ClipboardHistory = s.ClipboardHistory with { ExcludedApplications = s.ClipboardHistory.ExcludedApplications.Where(a => a != name).ToArray() } });

    /// <summary>Reloads everything from the settings (called on every settings change).</summary>
    public void Load(KeynovaSettings settings)
    {
        if (settings.WebSearch.Engine == WebSearchEngine.Custom)
        {
            IsCustomEngine = true;
            CustomSearchUrl = settings.WebSearch.CustomUrl ?? CustomSearchUrl;
        }
        else if (!IsCustomEngine || CustomSearchError is null)
        {
            IsCustomEngine = IsCustomEngine && settings.WebSearch.Engine == WebSearchEngine.Custom;
        }

        Replace(QuickLinks, settings.QuickLinks.Select(l => new QuickLinkRow(l.Id, l.Name, l.Url, l.Keyword)));
        Replace(SearchShortcuts, settings.SearchShortcuts.Select(s => ShortcutRow(s, settings.Ai)));
        Replace(Snippets, settings.Snippets.Select(s => new SnippetRow(s.Id, s.Name, s.Keyword, Keynova.Application.Settings.Snippets.Preview(s.Text))));
        Replace(FileSearchFolders, settings.FileSearch.Folders);
        Replace(ExcludedApplications, settings.ClipboardHistory.ExcludedApplications);
        OnPropertyChanged(nameof(SelectedEngine));
        OnPropertyChanged(nameof(HasQuickLinks));
        OnPropertyChanged(nameof(HasSearchShortcuts));
        OnPropertyChanged(nameof(CanRestoreDefaultShortcuts));
        OnPropertyChanged(nameof(HasSnippets));
        OnPropertyChanged(nameof(UsesHomeFolder));
        OnPropertyChanged(nameof(IncludeHiddenFiles));
        OnPropertyChanged(nameof(ShowFilesInMainSearch));
        OnPropertyChanged(nameof(ShowFilePreview));
        OnPropertyChanged(nameof(ClipboardHistoryEnabled));
        OnPropertyChanged(nameof(ClipboardMaxEntries));
        OnPropertyChanged(nameof(HasExcludedApplications));
    }

    partial void OnLinkNameChanged(string value) => LinkError = null;

    partial void OnLinkUrlChanged(string value) => LinkError = null;

    partial void OnLinkKeywordChanged(string value) => LinkError = null;

    partial void OnCustomSearchUrlChanged(string value) => CustomSearchError = null;

    partial void OnShortcutNameChanged(string value) => ShortcutError = null;

    partial void OnShortcutKeywordChanged(string value) => ShortcutError = null;

    partial void OnShortcutUrlChanged(string value) => ShortcutError = null;

    partial void OnSnippetNameChanged(string value) => SnippetError = null;

    partial void OnSnippetKeywordChanged(string value) => SnippetError = null;

    partial void OnSnippetTextChanged(string value) => SnippetError = null;

    private void BeginSnippetEdit(string? id, string name, string keyword, string text)
    {
        _editingSnippetId = id;
        SnippetName = name;
        SnippetKeyword = keyword;
        SnippetText = text;
        SnippetError = null;
        IsEditingSnippet = true;
        OnPropertyChanged(nameof(SnippetEditorTitle));
    }

    private static SearchShortcutRow ShortcutRow(SearchShortcut shortcut, AiSettings ai) => new(
        shortcut.Id,
        shortcut.Name,
        shortcut.Keyword,
        shortcut.Trigger,
        shortcut.Ai is { } provider
            ? $"Asks {AiSettings.ProviderName(provider)} ({ai.For(provider).Model}){(ai.Enabled ? string.Empty : " once Ask AI is on")}"
            : shortcut.Url,
        shortcut.IsAi);

    private void BeginShortcutEdit(string? id, string name, string keyword, string url, bool isAi)
    {
        _editingShortcutId = id;
        ShortcutName = name;
        ShortcutKeyword = keyword;
        ShortcutUrl = url;
        ShortcutError = null;
        IsEditingAiShortcut = isAi;
        IsEditingShortcut = true;
        OnPropertyChanged(nameof(ShortcutEditorTitle));
    }

    private void BeginEdit(string? id, string name, string url, string keyword)
    {
        _editingId = id;
        LinkName = name;
        LinkUrl = url;
        LinkKeyword = keyword;
        LinkError = null;
        IsEditingLink = true;
        OnPropertyChanged(nameof(LinkEditorTitle));
    }

    private void Save(Func<KeynovaSettings, KeynovaSettings> change) =>
        _ = SaveAsync(change);

    private async Task SaveAsync(Func<KeynovaSettings, KeynovaSettings> change)
    {
        try
        {
            await _settings.UpdateAsync(change);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status($"Settings could not be saved: {ex.Message}", true);
        }
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        var list = items.ToList();
        if (target.SequenceEqual(list))
        {
            return;
        }

        target.Clear();
        foreach (var item in list)
        {
            target.Add(item);
        }
    }
}
