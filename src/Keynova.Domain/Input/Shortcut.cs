using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Keynova.Domain.Input;

[Flags]
public enum ShortcutModifiers
{
    None = 0,
    Control = 1,
    Alt = 2,
    Shift = 4,
    /// <summary>Windows key, Super, or Command depending on the platform.</summary>
    Meta = 8,
}

/// <summary>Operating system used to choose human-readable key labels.</summary>
public enum KeyLabelPlatform
{
    Windows,
    Linux,
    MacOS,
}

/// <summary>
/// A normalized keyboard shortcut: modifier flags plus exactly one key, e.g. <c>Ctrl+Alt+R</c>.
/// Two shortcuts written differently ("alt + space", "Option+Space") compare equal after parsing.
/// </summary>
public readonly record struct Shortcut
{
    private static readonly FrozenDictionary<string, string> KeyAliases = BuildKeyAliases();

    public Shortcut(ShortcutModifiers modifiers, string key)
    {
        if (!TryNormalizeKey(key, out var normalized))
        {
            throw new ArgumentException($"'{key}' is not a supported key.", nameof(key));
        }

        Modifiers = modifiers;
        Key = normalized;
    }

    public ShortcutModifiers Modifiers { get; }

    /// <summary>Canonical key name: "A", "7", "F5", "Space", "Enter", "Comma", …</summary>
    public string Key { get; }

    public static IReadOnlyCollection<string> SupportedKeys => KeyAliases.Values.Distinct(StringComparer.Ordinal).ToArray();

    public static KeyLabelPlatform CurrentPlatform =>
        OperatingSystem.IsMacOS() ? KeyLabelPlatform.MacOS
        : OperatingSystem.IsWindows() ? KeyLabelPlatform.Windows
        : KeyLabelPlatform.Linux;

    public static Shortcut Parse(string text) =>
        TryParse(text, out var shortcut) ? shortcut : throw new FormatException($"'{text}' is not a valid shortcut.");

    public static bool TryParse([NotNullWhen(true)] string? text, out Shortcut shortcut)
    {
        shortcut = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // Whitespace is only ever a separator ("Ctrl + Alt + R"); key names never contain it.
        var compact = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        var plusIsKey = false;
        if (compact == "+")
        {
            plusIsKey = true;
            compact = string.Empty;
        }
        else if (compact.EndsWith("++", StringComparison.Ordinal))
        {
            plusIsKey = true;
            compact = compact[..^2];
        }

        var parts = new List<string>(compact.Length == 0 ? [] : compact.Split('+'));
        if (parts.Any(p => p.Length == 0))
        {
            return false;
        }

        if (plusIsKey)
        {
            parts.Add("+");
        }

        var modifiers = ShortcutModifiers.None;
        string? key = null;
        foreach (var part in parts)
        {
            var modifier = ParseModifier(part);
            if (modifier != ShortcutModifiers.None)
            {
                if ((modifiers & modifier) != 0)
                {
                    return false;
                }

                modifiers |= modifier;
                continue;
            }

            if (key is not null || !TryNormalizeKey(part, out var normalized))
            {
                return false;
            }

            key = normalized;
        }

        if (key is null)
        {
            return false;
        }

        shortcut = new Shortcut(modifiers, key);
        return true;
    }

    /// <summary>
    /// Global shortcuts need at least one modifier, except for function keys, so that
    /// ordinary typing is never captured.
    /// </summary>
    public bool IsValidGlobalShortcut =>
        !string.IsNullOrEmpty(Key)
        && (Modifiers != ShortcutModifiers.None || IsFunctionKey(Key))
        && !(Modifiers == ShortcutModifiers.Shift && !IsFunctionKey(Key));

    /// <summary>Canonical, culture-invariant form used for storage, e.g. <c>Ctrl+Alt+R</c>.</summary>
    public override string ToString()
    {
        if (string.IsNullOrEmpty(Key))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        if (Modifiers.HasFlag(ShortcutModifiers.Control)) builder.Append("Ctrl+");
        if (Modifiers.HasFlag(ShortcutModifiers.Alt)) builder.Append("Alt+");
        if (Modifiers.HasFlag(ShortcutModifiers.Shift)) builder.Append("Shift+");
        if (Modifiers.HasFlag(ShortcutModifiers.Meta)) builder.Append("Meta+");
        builder.Append(Key);
        return builder.ToString();
    }

    /// <summary>Individual labels in platform order, e.g. ["Ctrl", "Alt", "R"] or ["⌥", "Space"].</summary>
    public IReadOnlyList<string> ToDisplayParts(KeyLabelPlatform platform)
    {
        if (string.IsNullOrEmpty(Key))
        {
            return [];
        }

        var parts = new List<string>(5);
        if (platform == KeyLabelPlatform.MacOS)
        {
            if (Modifiers.HasFlag(ShortcutModifiers.Control)) parts.Add("⌃");
            if (Modifiers.HasFlag(ShortcutModifiers.Alt)) parts.Add("⌥");
            if (Modifiers.HasFlag(ShortcutModifiers.Shift)) parts.Add("⇧");
            if (Modifiers.HasFlag(ShortcutModifiers.Meta)) parts.Add("⌘");
        }
        else
        {
            if (Modifiers.HasFlag(ShortcutModifiers.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ShortcutModifiers.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(ShortcutModifiers.Shift)) parts.Add("Shift");
            if (Modifiers.HasFlag(ShortcutModifiers.Meta)) parts.Add(platform == KeyLabelPlatform.Windows ? "Win" : "Super");
        }

        parts.Add(KeyLabel(Key, platform));
        return parts;
    }

    public string ToDisplayString(KeyLabelPlatform platform) =>
        string.Join(platform == KeyLabelPlatform.MacOS ? " " : " + ", ToDisplayParts(platform));

    private static string KeyLabel(string key, KeyLabelPlatform platform) => key switch
    {
        "Enter" => platform == KeyLabelPlatform.MacOS ? "↩" : "Enter",
        "Escape" => "Esc",
        "Up" => "↑",
        "Down" => "↓",
        "Left" => "←",
        "Right" => "→",
        "PageUp" => "PgUp",
        "PageDown" => "PgDn",
        "Comma" => ",",
        "Period" => ".",
        "Slash" => "/",
        "Backslash" => "\\",
        "Semicolon" => ";",
        "Quote" => "'",
        "BracketLeft" => "[",
        "BracketRight" => "]",
        "Minus" => "-",
        "Plus" => "+",
        "Equals" => "=",
        "Backtick" => "`",
        _ => key,
    };

    private static ShortcutModifiers ParseModifier(string part) => part.ToUpperInvariant() switch
    {
        "CTRL" or "CONTROL" or "CTL" or "⌃" => ShortcutModifiers.Control,
        "ALT" or "OPTION" or "OPT" or "⌥" => ShortcutModifiers.Alt,
        "SHIFT" or "⇧" => ShortcutModifiers.Shift,
        "META" or "WIN" or "WINDOWS" or "SUPER" or "CMD" or "COMMAND" or "⌘" => ShortcutModifiers.Meta,
        _ => ShortcutModifiers.None,
    };

    private static bool IsFunctionKey(string key) =>
        key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key.AsSpan(1), out var n) && n is >= 1 and <= 24;

    private static bool TryNormalizeKey(string? key, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var trimmed = key.Trim();
        if (trimmed.Length == 1 && char.IsAsciiLetterOrDigit(trimmed[0]))
        {
            normalized = char.ToUpperInvariant(trimmed[0]).ToString();
            return true;
        }

        return KeyAliases.TryGetValue(trimmed, out normalized);
    }

    private static FrozenDictionary<string, string> BuildKeyAliases()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Space"] = "Space", ["Spacebar"] = "Space",
            ["Enter"] = "Enter", ["Return"] = "Enter", ["↩"] = "Enter",
            ["Tab"] = "Tab",
            ["Escape"] = "Escape", ["Esc"] = "Escape",
            ["Backspace"] = "Backspace", ["Back"] = "Backspace",
            ["Delete"] = "Delete", ["Del"] = "Delete",
            ["Insert"] = "Insert", ["Ins"] = "Insert",
            ["Home"] = "Home", ["End"] = "End",
            ["PageUp"] = "PageUp", ["PgUp"] = "PageUp", ["Prior"] = "PageUp",
            ["PageDown"] = "PageDown", ["PgDn"] = "PageDown", ["Next"] = "PageDown",
            ["Up"] = "Up", ["↑"] = "Up", ["Down"] = "Down", ["↓"] = "Down",
            ["Left"] = "Left", ["←"] = "Left", ["Right"] = "Right", ["→"] = "Right",
            [","] = "Comma", ["Comma"] = "Comma",
            ["."] = "Period", ["Period"] = "Period",
            ["/"] = "Slash", ["Slash"] = "Slash",
            ["\\"] = "Backslash", ["Backslash"] = "Backslash",
            [";"] = "Semicolon", ["Semicolon"] = "Semicolon",
            ["'"] = "Quote", ["Quote"] = "Quote",
            ["["] = "BracketLeft", ["BracketLeft"] = "BracketLeft",
            ["]"] = "BracketRight", ["BracketRight"] = "BracketRight",
            ["-"] = "Minus", ["Minus"] = "Minus",
            ["+"] = "Plus", ["Plus"] = "Plus",
            ["="] = "Equals", ["Equals"] = "Equals",
            ["`"] = "Backtick", ["Backtick"] = "Backtick",
        };

        for (var i = 1; i <= 24; i++)
        {
            map[$"F{i}"] = $"F{i}";
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
