using Keynova.Domain.Input;

namespace Keynova.Platform.Windows.Native;

/// <summary>What the low-level keyboard hook does with a key event.</summary>
internal enum MetaKeyAction
{
    /// <summary>Not ours: hand it on to Windows and other applications.</summary>
    Pass,

    /// <summary>Hide it from Windows (the repeat or release of a key that triggered a shortcut).</summary>
    Swallow,

    /// <summary>A registered Win shortcut was pressed: run it and hide the key from Windows.</summary>
    Fire,

    /// <summary>A Win combination was pressed while recording a shortcut: report it and hide it from Windows.</summary>
    Capture,
}

/// <summary>
/// Decides, for every key event the low-level keyboard hook sees, whether it completes a Win shortcut.
/// Windows reserves many Win combinations for itself (Win+Space switches the keyboard layout), so
/// RegisterHotKey refuses them; the hook takes them before the shell does.
/// <para>
/// Runs on the hook thread for every keystroke in the system, so the common case — a key no shortcut uses —
/// is a single array read without allocations or locks. Only touched from the hook thread.
/// </para>
/// </summary>
internal sealed class MetaKeyRouter
{
    private const uint NoKey = uint.MaxValue;

    // How many registered shortcuts end in each virtual key: the fast "not ours" test.
    private readonly int[] _keyUse = new int[256];
    private readonly Dictionary<int, int> _nativeIdByCombo = [];
    private readonly Dictionary<int, int> _comboByNativeId = [];
    private uint _consumedKey = NoKey;

    /// <summary>True while a shortcut is being recorded: every Win combination is reported instead of run.</summary>
    public bool Capturing { get; set; }

    /// <summary>Whether the hook is needed at all. Without Win shortcuts it is not installed.</summary>
    public bool IsActive => _nativeIdByCombo.Count > 0 || Capturing;

    public int Count => _nativeIdByCombo.Count;

    /// <summary>The registered shortcuts, for the administrator helper. Not used on the hook path.</summary>
    public AdminShortcut[] Snapshot() =>
        [.. _nativeIdByCombo.Select(e => new AdminShortcut((byte)(e.Key & 0xFF), (ShortcutModifiers)(e.Key >> 8), e.Value))];

    /// <summary>Whether <paramref name="virtualKey"/> ran a shortcut and has not been released yet.</summary>
    public bool IsConsumed(uint virtualKey) => virtualKey == _consumedKey;

    public void Add(uint virtualKey, ShortcutModifiers modifiers, int nativeId)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(virtualKey, 256u);
        Remove(nativeId);
        var combo = Combo(virtualKey, modifiers);
        if (_nativeIdByCombo.Remove(combo, out var replaced))
        {
            // The same combination registered twice: the newer registration wins.
            _comboByNativeId.Remove(replaced);
            _keyUse[virtualKey]--;
        }

        _nativeIdByCombo[combo] = nativeId;
        _comboByNativeId[nativeId] = combo;
        _keyUse[virtualKey]++;
    }

    public bool Remove(int nativeId)
    {
        if (!_comboByNativeId.Remove(nativeId, out var combo))
        {
            return false;
        }

        _nativeIdByCombo.Remove(combo);
        _keyUse[combo & 0xFF]--;
        return true;
    }

    /// <summary>Cheap pre-check, so the hook reads the modifier state only for keys that may matter.</summary>
    public bool MayHandle(uint virtualKey) =>
        virtualKey < 256 && (virtualKey == _consumedKey || _keyUse[virtualKey] > 0 || (Capturing && !WindowsVirtualKeys.IsModifier(virtualKey)));

    /// <param name="virtualKey">The key of the event.</param>
    /// <param name="down">Key down (including auto-repeat) rather than key up.</param>
    /// <param name="held">Modifiers held when the event happened.</param>
    /// <param name="captureHere">Whether a recording may take this event (Keynova's own window is in front).</param>
    /// <param name="nativeId">The shortcut to run when the result is <see cref="MetaKeyAction.Fire"/>.</param>
    public MetaKeyAction OnKey(uint virtualKey, bool down, ShortcutModifiers held, bool captureHere, out int nativeId)
    {
        nativeId = 0;
        if (virtualKey >= 256)
        {
            return MetaKeyAction.Pass;
        }

        if (virtualKey == _consumedKey)
        {
            // Auto-repeat and the release of a key that ran a shortcut never reach Windows either, the way
            // MOD_NOREPEAT behaves for RegisterHotKey.
            if (!down)
            {
                _consumedKey = NoKey;
            }

            return MetaKeyAction.Swallow;
        }

        if (!down || (held & ShortcutModifiers.Meta) == 0 || WindowsVirtualKeys.IsModifier(virtualKey))
        {
            return MetaKeyAction.Pass;
        }

        if (Capturing)
        {
            if (!captureHere || !WindowsVirtualKeys.TryGetKeyName(virtualKey, out _))
            {
                return MetaKeyAction.Pass;
            }

            _consumedKey = virtualKey;
            return MetaKeyAction.Capture;
        }

        if (_keyUse[virtualKey] > 0 && _nativeIdByCombo.TryGetValue(Combo(virtualKey, held), out nativeId))
        {
            _consumedKey = virtualKey;
            return MetaKeyAction.Fire;
        }

        return MetaKeyAction.Pass;
    }

    private static int Combo(uint virtualKey, ShortcutModifiers modifiers) => (int)virtualKey | ((int)modifiers << 8);
}
