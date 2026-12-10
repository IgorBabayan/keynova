using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Keynova.Application.Settings;

namespace Keynova.Presentation.ViewModels.Settings;

public sealed record EngineChoice(WebSearchEngine Engine, string Name);

public sealed record QuickLinkRow(string Id, string Name, string Url, string? Keyword)
{
    public bool HasKeyword => Keyword is not null;

    public bool TakesQuery => LinkTemplates.HasPlaceholder(Url);
}

/// <summary>Settings of the built-in commands: web search, Quick Links, Search Files and Clipboard History.</summary>
public sealed partial class CommandSettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly Func<string, Task<string?>> _pickFolder;
    private readonly Action<string, bool> _status;
    private string? _editingId;

    public CommandSettingsViewModel(ISettingsService settings, bool clipboardSupported, Func<string, Task<string?>> pickFolder, Action<string, bool> status)
    {
        _settings = settings;
        _pickFolder = pickFolder;
        _status = status;
        IsClipboardSupported = clipboardSupported;
        LinkName = string.Empty;
        LinkUrl = string.Empty;
        LinkKeyword = string.Empty;
        CustomSearchUrl = settings.Current.WebSearch.CustomUrl ?? string.Empty;
        Load(settings.Current);
    }

    // ── Web search ────────────────────────────────────────────────────────────

    public IReadOnlyList<EngineChoice> Engines { get; } =
    [
        new(WebSearchEngine.Google, "Google"),
        new(WebSearchEngine.DuckDuckGo, "DuckDuckGo"),
        new(WebSearchEngine.Bing, "Bing"),
        new(WebSearchEngine.Brave, "Brave Search"),
        new(WebSearchEngine.Custom, "Custom URL"),
    ];

    public EngineChoice SelectedEngine
    {
        get => Engines.First(e => e.Engine == (IsCustomEngine ? WebSearchEngine.Custom : _settings.Current.WebSearch.Engine));
        set
        {
            if (value is null)
            {
                return;
            }

            if (value.Engine == WebSearchEngine.Custom)
            {
                // Takes effect once a valid URL is saved.
                IsCustomEngine = true;
                return;
            }

            IsCustomEngine = false;
            CustomSearchError = null;
            Save(s => s with { WebSearch = s.WebSearch with { Engine = value.Engine } });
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

    // ── Search Files ──────────────────────────────────────────────────────────

    public ObservableCollection<string> FileSearchFolders { get; } = [];

    public bool UsesHomeFolder => FileSearchFolders.Count == 0;

    public bool IncludeHiddenFiles
    {
        get => _settings.Current.FileSearch.IncludeHidden;
        set => Save(s => s with { FileSearch = s.FileSearch with { IncludeHidden = value } });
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
        Replace(FileSearchFolders, settings.FileSearch.Folders);
        Replace(ExcludedApplications, settings.ClipboardHistory.ExcludedApplications);
        OnPropertyChanged(nameof(SelectedEngine));
        OnPropertyChanged(nameof(HasQuickLinks));
        OnPropertyChanged(nameof(UsesHomeFolder));
        OnPropertyChanged(nameof(IncludeHiddenFiles));
        OnPropertyChanged(nameof(ClipboardHistoryEnabled));
        OnPropertyChanged(nameof(ClipboardMaxEntries));
        OnPropertyChanged(nameof(HasExcludedApplications));
    }

    partial void OnLinkNameChanged(string value) => LinkError = null;

    partial void OnLinkUrlChanged(string value) => LinkError = null;

    partial void OnLinkKeywordChanged(string value) => LinkError = null;

    partial void OnCustomSearchUrlChanged(string value) => CustomSearchError = null;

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
