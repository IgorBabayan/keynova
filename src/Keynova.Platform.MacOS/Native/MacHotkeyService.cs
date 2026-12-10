using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.MacOS.Native;

/// <summary>macOS virtual key codes (ANSI layout positions) and Carbon modifier bits for shortcuts.</summary>
public static class MacKeys
{
    public const uint CommandKey = 0x0100;
    public const uint ShiftKey = 0x0200;
    public const uint OptionKey = 0x0800;
    public const uint ControlKey = 0x1000;

    private static readonly Dictionary<string, ushort> Codes = new(StringComparer.Ordinal)
    {
        ["A"] = 0x00, ["S"] = 0x01, ["D"] = 0x02, ["F"] = 0x03, ["H"] = 0x04, ["G"] = 0x05, ["Z"] = 0x06, ["X"] = 0x07,
        ["C"] = 0x08, ["V"] = 0x09, ["B"] = 0x0B, ["Q"] = 0x0C, ["W"] = 0x0D, ["E"] = 0x0E, ["R"] = 0x0F, ["Y"] = 0x10,
        ["T"] = 0x11, ["1"] = 0x12, ["2"] = 0x13, ["3"] = 0x14, ["4"] = 0x15, ["6"] = 0x16, ["5"] = 0x17, ["Equals"] = 0x18,
        ["Plus"] = 0x18, ["9"] = 0x19, ["7"] = 0x1A, ["Minus"] = 0x1B, ["8"] = 0x1C, ["0"] = 0x1D, ["BracketRight"] = 0x1E,
        ["O"] = 0x1F, ["U"] = 0x20, ["BracketLeft"] = 0x21, ["I"] = 0x22, ["P"] = 0x23, ["Enter"] = 0x24, ["L"] = 0x25,
        ["J"] = 0x26, ["Quote"] = 0x27, ["K"] = 0x28, ["Semicolon"] = 0x29, ["Backslash"] = 0x2A, ["Comma"] = 0x2B,
        ["Slash"] = 0x2C, ["N"] = 0x2D, ["M"] = 0x2E, ["Period"] = 0x2F, ["Tab"] = 0x30, ["Space"] = 0x31,
        ["Backtick"] = 0x32, ["Backspace"] = 0x33, ["Escape"] = 0x35, ["F17"] = 0x40, ["F18"] = 0x4F, ["F19"] = 0x50,
        ["F20"] = 0x5A, ["F5"] = 0x60, ["F6"] = 0x61, ["F7"] = 0x62, ["F3"] = 0x63, ["F8"] = 0x64, ["F9"] = 0x65,
        ["F11"] = 0x67, ["F13"] = 0x69, ["F16"] = 0x6A, ["F14"] = 0x6B, ["F10"] = 0x6D, ["F12"] = 0x6F, ["F15"] = 0x71,
        ["Insert"] = 0x72, ["Home"] = 0x73, ["PageUp"] = 0x74, ["Delete"] = 0x75, ["F4"] = 0x76, ["End"] = 0x77,
        ["F2"] = 0x78, ["PageDown"] = 0x79, ["F1"] = 0x7A, ["Left"] = 0x7B, ["Right"] = 0x7C, ["Down"] = 0x7D, ["Up"] = 0x7E,
    };

    /// <summary>The key's virtual key code, or null for keys a Mac keyboard doesn't have (F21–F24).</summary>
    public static ushort? KeyCode(string key) => Codes.TryGetValue(key, out var code) ? code : null;

    /// <summary>Meta is Command and Alt is Option on a Mac.</summary>
    public static uint Modifiers(ShortcutModifiers modifiers) =>
        (modifiers.HasFlag(ShortcutModifiers.Meta) ? CommandKey : 0)
        | (modifiers.HasFlag(ShortcutModifiers.Shift) ? ShiftKey : 0)
        | (modifiers.HasFlag(ShortcutModifiers.Alt) ? OptionKey : 0)
        | (modifiers.HasFlag(ShortcutModifiers.Control) ? ControlKey : 0);
}

/// <summary>
/// Global shortcuts through Carbon's RegisterEventHotKey: only the registered combinations reach Keynova,
/// no other keystrokes, and no Accessibility or Input Monitoring permission is needed.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class MacHotkeyService : IGlobalHotkeyService
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint Signature = 0x4B4E5641; // 'KNVA'
    private const uint KeyboardClass = 0x6B657962; // 'keyb'
    private const uint HotKeyPressed = 5;
    private const uint ParamDirectObject = 0x2D2D2D2D; // '----'
    private const uint TypeHotKeyId = 0x686B6964; // 'hkid'
    private const int HotKeyExistsError = -9878;
    private const int HotKeyInvalidError = -9879;
    private const uint ExclusiveOption = 1;
    private static readonly TimeSpan MainThreadTimeout = TimeSpan.FromSeconds(2);

    private static readonly Dictionary<uint, Action> Callbacks = [];
    private static readonly Lock CallbackGate = new();
    private static nint _handler;
    private static uint _nextId;

    private readonly ILogger _logger;
    private readonly Dictionary<string, (nint Ref, uint Id)> _registered = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public MacHotkeyService(ILogger<MacHotkeyService>? logger = null)
    {
        _logger = logger ?? NullLogger<MacHotkeyService>.Instance;
    }

    public bool IsSupported => true;

    public HotkeyRegistration Register(string id, Shortcut shortcut, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        Unregister(id);
        if (MacKeys.KeyCode(shortcut.Key) is not { } keyCode)
        {
            return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Invalid, $"Mac keyboards have no {shortcut.Key} key.");
        }

        var modifiers = MacKeys.Modifiers(shortcut.Modifiers);
        var status = 0;
        nint hotKey = 0;
        uint hotKeyId = 0;
        var ran = MainThread.Invoke(
            abandoned =>
            {
                if (abandoned() || !EnsureHandler())
                {
                    status = int.MinValue;
                    return;
                }

                lock (CallbackGate)
                {
                    hotKeyId = ++_nextId;
                }

                var eventId = new EventHotKeyID { Signature = Signature, Id = hotKeyId };
                status = RegisterEventHotKey(keyCode, modifiers, eventId, GetApplicationEventTarget(), ExclusiveOption, out hotKey);
                if (status == 0 && abandoned())
                {
                    // The caller already gave up waiting and reported a failure; don't leave the key grabbed.
                    UnregisterEventHotKey(hotKey);
                    status = int.MinValue;
                }
                else if (status == 0)
                {
                    lock (CallbackGate)
                    {
                        Callbacks[hotKeyId] = callback;
                    }
                }
            },
            MainThreadTimeout);

        if (!ran)
        {
            _logger.LogWarning("The main thread didn't answer in time to register {Shortcut}", shortcut);
            return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Failed, $"{shortcut} couldn't be registered right now; Keynova will retry when settings change.");
        }

        switch (status)
        {
            case 0:
                lock (_gate)
                {
                    _registered[id] = (hotKey, hotKeyId);
                }

                return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Registered);
            case HotKeyExistsError:
                return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Conflict, $"{shortcut} is already used by another application.");
            case HotKeyInvalidError:
                return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Invalid, $"macOS doesn't accept {shortcut} as a global shortcut.");
            case int.MinValue:
                return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Failed, "Keynova couldn't listen for global shortcuts.");
            default:
                return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Failed, $"macOS refused {shortcut} (error {status}).");
        }
    }

    public bool Unregister(string id)
    {
        (nint Ref, uint Id) entry;
        lock (_gate)
        {
            if (!_registered.Remove(id, out entry))
            {
                return false;
            }
        }

        lock (CallbackGate)
        {
            Callbacks.Remove(entry.Id);
        }

        // If the main thread is busy the key stays grabbed a moment longer, but its callback is already gone.
        MainThread.Invoke(_ => UnregisterEventHotKey(entry.Ref), MainThreadTimeout);
        return true;
    }

    public void Dispose()
    {
        string[] ids;
        lock (_gate)
        {
            ids = [.. _registered.Keys];
        }

        foreach (var id in ids)
        {
            Unregister(id);
        }
    }

    /// <summary>One Carbon handler for the whole app, installed on first use (main thread only).</summary>
    private static bool EnsureHandler()
    {
        if (_handler != 0)
        {
            return true;
        }

        var spec = new EventTypeSpec { EventClass = KeyboardClass, EventKind = HotKeyPressed };
        var result = InstallEventHandler(GetApplicationEventTarget(), &OnHotKey, 1, &spec, 0, out var handler);
        if (result != 0)
        {
            return false;
        }

        _handler = handler;
        return true;
    }

    [UnmanagedCallersOnly]
    private static int OnHotKey(nint nextHandler, nint eventRef, nint userData)
    {
        EventHotKeyID id;
        if (GetEventParameter(eventRef, ParamDirectObject, TypeHotKeyId, 0, (nuint)sizeof(EventHotKeyID), 0, &id) != 0 || id.Signature != Signature)
        {
            return -9874; // eventNotHandledErr: let others see it.
        }

        Action? callback;
        lock (CallbackGate)
        {
            Callbacks.TryGetValue(id.Id, out callback);
        }

        try
        {
            callback?.Invoke();
        }
        catch (Exception)
        {
            // Never let an exception unwind into Carbon.
        }

        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventHotKeyID
    {
        public uint Signature;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTypeSpec
    {
        public uint EventClass;
        public uint EventKind;
    }

    [LibraryImport(Carbon)]
    private static partial nint GetApplicationEventTarget();

    [LibraryImport(Carbon)]
    private static partial int RegisterEventHotKey(uint keyCode, uint modifiers, EventHotKeyID id, nint target, uint options, out nint hotKey);

    [LibraryImport(Carbon)]
    private static partial int UnregisterEventHotKey(nint hotKey);

    [LibraryImport(Carbon)]
    private static partial int InstallEventHandler(nint target, delegate* unmanaged<nint, nint, nint, int> handler, nuint typeCount, EventTypeSpec* types, nint userData, out nint handlerRef);

    [LibraryImport(Carbon)]
    private static partial int GetEventParameter(nint eventRef, uint name, uint desiredType, nint actualType, nuint bufferSize, nint actualSize, void* data);
}
