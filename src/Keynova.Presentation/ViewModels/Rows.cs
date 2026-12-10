using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Application.Actions;
using Keynova.Application.Search;

namespace Keynova.Presentation.ViewModels;

public abstract class LauncherRow : ObservableObject;

public sealed class GroupHeaderRow(string title) : LauncherRow
{
    public string Title { get; } = title;
}

public sealed partial class ResultRow : LauncherRow
{
    public ResultRow(SearchItem item, IReadOnlyList<int> highlights, string accessory, bool accessoryIsShortcut)
    {
        Item = item;
        Highlights = highlights;
        Accessory = accessory;
        AccessoryIsShortcut = accessoryIsShortcut;
    }

    public SearchItem Item { get; }

    public string Title => Item.Title;

    public string? Subtitle => Item.Subtitle;

    public bool HasSubtitle => !string.IsNullOrEmpty(Item.Subtitle);

    public IReadOnlyList<int> Highlights { get; }

    public string Accessory { get; }

    public bool AccessoryIsShortcut { get; }

    public string IconKey => Item.IconKey;

    public bool IsCommand => Item.Kind == SearchItemKind.Command;

    /// <summary>Position in <see cref="LauncherViewModel.Rows"/>; used to scroll the row into view.</summary>
    public int RowIndex { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    public partial IImage? Icon { get; set; }

    public bool HasIcon => Icon is not null;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>Labels as drawn on key caps: Enter becomes the return glyph, as on a physical keyboard.</summary>
public static class KeyCaps
{
    public static IReadOnlyList<string> From(IReadOnlyList<string> parts) =>
        parts.Select(p => p == "Enter" ? "↵" : p).ToArray();
}

public sealed partial class ActionRow(ResultAction action, IReadOnlyList<int> highlights, IReadOnlyList<string> shortcutKeys) : ObservableObject
{
    public ResultAction Action { get; } = action;

    public string Title => Action.Title;

    public string IconKey => Action.IconKey;

    public IReadOnlyList<int> Highlights { get; } = highlights;

    public IReadOnlyList<string> ShortcutKeys { get; } = shortcutKeys;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
