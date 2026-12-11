using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Keynova.Domain.Input;

namespace Keynova.Platform.Windows.Native;

/// <summary>Maps canonical Keynova key names and modifiers to Win32 virtual-key codes.</summary>
internal static class WindowsVirtualKeys
{
    private static readonly FrozenDictionary<string, uint> Keys = Build();
    private static readonly string?[] Names = BuildNames();

    public static bool TryGetVirtualKey(string key, out uint virtualKey) => Keys.TryGetValue(key, out virtualKey);

    /// <summary>Canonical key name for a virtual-key code, e.g. 0x20 → "Space". 0xBB reads as "Equals".</summary>
    public static bool TryGetKeyName(uint virtualKey, [NotNullWhen(true)] out string? key)
    {
        key = virtualKey < (uint)Names.Length ? Names[virtualKey] : null;
        return key is not null;
    }

    /// <summary>Shift, Ctrl, Alt and the Windows keys, in their generic and left/right forms.</summary>
    public static bool IsModifier(uint virtualKey) => virtualKey is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    public static uint ToModifierFlags(ShortcutModifiers modifiers)
    {
        uint flags = 0;
        if (modifiers.HasFlag(ShortcutModifiers.Alt)) flags |= 0x0001;
        if (modifiers.HasFlag(ShortcutModifiers.Control)) flags |= 0x0002;
        if (modifiers.HasFlag(ShortcutModifiers.Shift)) flags |= 0x0004;
        if (modifiers.HasFlag(ShortcutModifiers.Meta)) flags |= 0x0008;
        return flags;
    }

    private static FrozenDictionary<string, uint> Build()
    {
        var map = new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            ["Space"] = 0x20, ["Enter"] = 0x0D, ["Tab"] = 0x09, ["Escape"] = 0x1B, ["Backspace"] = 0x08,
            ["Delete"] = 0x2E, ["Insert"] = 0x2D, ["Home"] = 0x24, ["End"] = 0x23,
            ["PageUp"] = 0x21, ["PageDown"] = 0x22,
            ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
            ["Semicolon"] = 0xBA, ["Equals"] = 0xBB, ["Plus"] = 0xBB, ["Comma"] = 0xBC, ["Minus"] = 0xBD,
            ["Period"] = 0xBE, ["Slash"] = 0xBF, ["Backtick"] = 0xC0, ["BracketLeft"] = 0xDB,
            ["Backslash"] = 0xDC, ["BracketRight"] = 0xDD, ["Quote"] = 0xDE,
        };

        for (var c = 'A'; c <= 'Z'; c++)
        {
            map[c.ToString()] = c;
        }

        for (var c = '0'; c <= '9'; c++)
        {
            map[c.ToString()] = c;
        }

        for (uint i = 1; i <= 24; i++)
        {
            map[$"F{i}"] = 0x6F + i;
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static string?[] BuildNames()
    {
        var names = new string?[256];
        foreach (var (name, virtualKey) in Keys)
        {
            // "Plus" shares the =/+ key with "Equals"; the unshifted name is the canonical one.
            if (name != "Plus")
            {
                names[virtualKey] = name;
            }
        }

        return names;
    }
}
