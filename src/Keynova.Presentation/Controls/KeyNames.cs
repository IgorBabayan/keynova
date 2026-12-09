using Avalonia.Input;
using Keynova.Domain.Input;

namespace Keynova.Presentation.Controls;

/// <summary>Maps Avalonia keys to Keynova's canonical shortcut key names.</summary>
public static class KeyNames
{
    public static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    public static ShortcutModifiers ToModifiers(KeyModifiers modifiers)
    {
        var result = ShortcutModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Control)) result |= ShortcutModifiers.Control;
        if (modifiers.HasFlag(KeyModifiers.Alt)) result |= ShortcutModifiers.Alt;
        if (modifiers.HasFlag(KeyModifiers.Shift)) result |= ShortcutModifiers.Shift;
        if (modifiers.HasFlag(KeyModifiers.Meta)) result |= ShortcutModifiers.Meta;
        return result;
    }

    /// <summary>The modifier a modifier key itself stands for (its own key-down may not report it yet).</summary>
    public static ShortcutModifiers ModifierOf(Key key) => key switch
    {
        Key.LeftCtrl or Key.RightCtrl => ShortcutModifiers.Control,
        Key.LeftAlt or Key.RightAlt => ShortcutModifiers.Alt,
        Key.LeftShift or Key.RightShift => ShortcutModifiers.Shift,
        Key.LWin or Key.RWin => ShortcutModifiers.Meta,
        _ => ShortcutModifiers.None,
    };

    public static string? ToShortcutKey(Key key) => key switch
    {
        >= Key.A and <= Key.Z => ((char)('A' + (key - Key.A))).ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => ((char)('0' + (key - Key.NumPad0))).ToString(),
        >= Key.F1 and <= Key.F24 => "F" + (key - Key.F1 + 1),
        Key.Space => "Space",
        Key.Enter => "Enter",
        Key.Tab => "Tab",
        Key.Escape => "Escape",
        Key.Back => "Backspace",
        Key.Delete => "Delete",
        Key.Insert => "Insert",
        Key.Home => "Home",
        Key.End => "End",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Up => "Up",
        Key.Down => "Down",
        Key.Left => "Left",
        Key.Right => "Right",
        Key.OemComma => "Comma",
        Key.OemPeriod => "Period",
        Key.OemMinus => "Minus",
        Key.OemPlus => "Equals",
        Key.OemQuestion => "Slash",
        Key.OemSemicolon => "Semicolon",
        Key.OemQuotes => "Quote",
        Key.OemOpenBrackets => "BracketLeft",
        Key.OemCloseBrackets => "BracketRight",
        Key.OemPipe or Key.OemBackslash => "Backslash",
        Key.OemTilde => "Backtick",
        _ => null,
    };
}
