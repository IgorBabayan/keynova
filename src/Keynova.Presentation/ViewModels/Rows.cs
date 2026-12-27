using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Application.Actions;
using Keynova.Application.Search;
using Keynova.Extensions.Abstractions;

namespace Keynova.Presentation.ViewModels;

public abstract class LauncherRow : ObservableObject;

public sealed class GroupHeaderRow(string title) : LauncherRow
{
    public string Title { get; } = title;
}

public partial class ResultRow : LauncherRow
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

    public string? Caption => Item.Caption;

    public bool HasCaption => !string.IsNullOrEmpty(Item.Caption);

    public IReadOnlyList<int> Highlights { get; }

    public string Accessory { get; }

    public bool AccessoryIsShortcut { get; }

    public string IconKey => Item.IconKey;

    /// <summary>The color tile drawn in place of the icon, when the result is a color; made once per row.</summary>
    public IBrush? SwatchBrush => _swatch ??= Item.Swatch is { } swatch && TryParseSwatch(swatch, out var color) ? new ImmutableSolidColorBrush(color) : null;

    /// <summary>
    /// "#RRGGBB" or CSS-style "#RRGGBBAA". Avalonia's own parser reads eight digits as #AARRGGBB, which would turn
    /// orange purple, so the CSS order is read here.
    /// </summary>
    public static bool TryParseSwatch(string text, out Color color)
    {
        color = default;
        var hex = text.AsSpan();
        if (hex.Length is not (7 or 9) || hex[0] != '#'
            || !uint.TryParse(hex[1..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        var rgba = hex.Length == 7 ? (value << 8) | 0xFF : value;
        color = Color.FromArgb((byte)rgba, (byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8));
        return true;
    }

    public bool HasSwatch => SwatchBrush is not null;

    /// <summary>The icon-set glyph shows when there is neither an application icon nor a swatch.</summary>
    public bool ShowsGlyph => !HasIcon && !HasSwatch;

    public bool IsCommand => Item.Kind == SearchItemKind.Command;

    /// <summary>Position in <see cref="LauncherViewModel.Rows"/>; used to scroll the row into view.</summary>
    public int RowIndex { get; internal set; }

    private IBrush? _swatch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    [NotifyPropertyChangedFor(nameof(ShowsGlyph))]
    public partial IImage? Icon { get; set; }

    public bool HasIcon => Icon is not null;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>A result drawn as a large question-and-answer card (a calculation, a conversion). It behaves like any other row.</summary>
public sealed class AnswerRow(SearchItem item, AnswerCard card, string accessory) : ResultRow(item, [], accessory, false)
{
    /// <summary>Longer questions are drawn smaller, and cut with an ellipsis when even that doesn't fit.</summary>
    private const int LongQuestion = 20;

    /// <summary>Text on one line up to here; longer text wraps.</summary>
    private const int LongText = 20;

    public AnswerCard Card { get; } = card;

    public bool IsLongQuestion => Card.Question.Length > LongQuestion;

    public bool WrapsQuestion => Card.IsText && Card.Question.Length > LongText;

    public bool WrapsAnswer => Card.IsText && Card.Answer.Length > LongText;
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
