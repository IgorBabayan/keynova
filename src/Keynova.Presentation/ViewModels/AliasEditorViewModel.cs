using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Application.Search;
using Keynova.Application.Storage;

namespace Keynova.Presentation.ViewModels;

/// <summary>Edits the search alias of one result ("ff" for Firefox). An empty alias removes it.</summary>
public sealed partial class AliasEditorViewModel(IAliasStore aliases) : ObservableObject
{
    private SearchItem? _item;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(Error);

    public SearchItem? Item => _item;

    public void Begin(SearchItem item)
    {
        _item = item;
        Title = $"Alias for {item.Title}";
        Text = aliases.Snapshot.GetValueOrDefault(item.Id) ?? string.Empty;
        Error = null;
        IsOpen = true;
    }

    public void Cancel()
    {
        IsOpen = false;
        _item = null;
    }

    /// <returns>A confirmation for the launcher, or null when the editor stays open with an error.</returns>
    public async Task<string?> SaveAsync()
    {
        if (_item is not { } item)
        {
            return null;
        }

        var alias = UsageRanking.NormalizeAlias(Text);
        if (alias is not null && alias.Any(char.IsWhiteSpace))
        {
            Error = "An alias is a single word, without spaces.";
            return null;
        }

        try
        {
            await aliases.SetAsync(item.Id, alias);
        }
        catch (InvalidOperationException ex)
        {
            Error = ex.Message;
            return null;
        }

        Cancel();
        return alias is null ? $"Removed the alias of {item.Title}." : $"Type \"{alias}\" to find {item.Title}.";
    }

    partial void OnTextChanged(string value) => Error = null;
}
