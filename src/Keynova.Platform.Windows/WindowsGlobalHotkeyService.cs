using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.Logging;
using static Keynova.Platform.Windows.Native.NativeMethods;

namespace Keynova.Platform.Windows;

/// <summary>
/// Global shortcuts on a dedicated message-loop thread.
/// <para>
/// Shortcuts without the Win key use RegisterHotKey: Windows delivers WM_HOTKEY only for the registered
/// combinations, so no other keystrokes are observed. Windows reserves many Win combinations for itself
/// (Win+Space switches the keyboard layout) and refuses to register them, so shortcuts with the Win key use a
/// low-level keyboard hook instead, which sees a key before the shell does. The hook is installed only while
/// a Win shortcut is registered or one is being recorded, and ignores every key that no shortcut ends with
/// after a single array read.
/// </para>
/// <para>
/// Windows hides keys typed into apps running as administrator from that hook. When the user turned on the
/// administrator helper, it watches for the same Win shortcuts while such an app is in front and reports
/// them through <see cref="AdminShortcutBridge"/>.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsGlobalHotkeyService : IGlobalHotkeyService
{
    private const uint WmRunQueued = WM_APP + 1;
    private const uint WmHookFired = WM_APP + 2;

    // A low-level hook procedure has no context argument. One service exists per process.
    private static WindowsGlobalHotkeyService? s_hookOwner;

    private readonly ILogger<WindowsGlobalHotkeyService> _logger;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Dictionary<string, (int NativeId, Action Callback, bool Hooked)> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Action> _callbacks = [];
    private readonly MetaKeyRouter _router = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly AdminShortcutBridge _adminBridge;
    private Action<Shortcut>? _capture;
    private nint _hook;
    private uint _threadId;
    private int _nextNativeId;
    private bool _disposed;

    public WindowsGlobalHotkeyService(ILogger<WindowsGlobalHotkeyService> logger)
    {
        _logger = logger;
        _thread = new Thread(MessageLoop) { IsBackground = true, Name = "Keynova hotkeys" };
        _thread.Start();
        _ready.Wait();
        _adminBridge = new AdminShortcutBridge(
            () => AdminShortcutProtocol.PipeName(AdminShortcutHost.CurrentUserSid(), Environment.ProcessPath ?? "keynova.exe"),
            nativeId => PostThreadMessageW(_threadId, WmHookFired, (nuint)nativeId, 0),
            logger);
    }

    public bool IsSupported => true;

    public HotkeyRegistration Register(string id, Shortcut shortcut, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (!shortcut.IsValidGlobalShortcut || !WindowsVirtualKeys.TryGetVirtualKey(shortcut.Key, out var virtualKey))
        {
            return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Invalid,
                $"{shortcut.ToDisplayString(KeyLabelPlatform.Windows)} cannot be used as a global shortcut.");
        }

        return shortcut.Modifiers.HasFlag(ShortcutModifiers.Meta)
            ? RunOnLoop(() => RegisterHookedOnLoop(id, shortcut, virtualKey, callback))
            : RunOnLoop(() => RegisterHotKeyOnLoop(id, shortcut, virtualKey, callback));
    }

    /// <summary>Asks the administrator helper, when one is connected, to bring Keynova's <paramref name="window"/> to the front.</summary>
    internal bool RequestAdminFocus(nint window) => !_disposed && _adminBridge.RequestFocus(window);

    /// <summary>Whether the administrator helper is connected.</summary>
    internal bool AdminHelperConnected => !_disposed && _adminBridge.IsConnected;

    public bool Unregister(string id) => !_disposed && RunOnLoop(() => UnregisterOnLoop(id));

    /// <summary>
    /// While recording, Win combinations are taken from the shell and reported instead, so that Win+Space
    /// records as a shortcut rather than switching the keyboard layout. Only keys pressed while a Keynova
    /// window is in front are taken.
    /// </summary>
    public IDisposable? CaptureSystemShortcuts(Action<Shortcut> onPressed)
    {
        ArgumentNullException.ThrowIfNull(onPressed);
        if (_disposed)
        {
            return null;
        }

        return RunOnLoop<IDisposable?>(() =>
        {
            _capture = onPressed;
            _router.Capturing = true;
            if (!UpdateHookOnLoop())
            {
                _capture = null;
                _router.Capturing = false;
                return null;
            }

            return new CaptureScope(this, onPressed);
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _adminBridge.Dispose();
        PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
    }

    private HotkeyRegistration RegisterHotKeyOnLoop(string id, Shortcut shortcut, uint virtualKey, Action callback)
    {
        UnregisterOnLoop(id);
        var nativeId = Interlocked.Increment(ref _nextNativeId);
        var modifiers = WindowsVirtualKeys.ToModifierFlags(shortcut.Modifiers) | MOD_NOREPEAT;
        if (RegisterHotKey(0, nativeId, modifiers, virtualKey))
        {
            _byId[id] = (nativeId, callback, false);
            _callbacks[nativeId] = callback;
            return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Registered);
        }

        var error = Marshal.GetLastPInvokeError();
        var label = shortcut.ToDisplayString(KeyLabelPlatform.Windows);
        return error == ERROR_HOTKEY_ALREADY_REGISTERED
            ? new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Conflict,
                $"{label} is already used by Windows or another application. Choose a different shortcut.")
            : new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Failed,
                $"Windows could not register {label} (error {error}).");
    }

    private HotkeyRegistration RegisterHookedOnLoop(string id, Shortcut shortcut, uint virtualKey, Action callback)
    {
        UnregisterOnLoop(id);
        var nativeId = Interlocked.Increment(ref _nextNativeId);
        _router.Add(virtualKey, shortcut.Modifiers, nativeId);
        if (!UpdateHookOnLoop())
        {
            var error = Marshal.GetLastPInvokeError();
            _router.Remove(nativeId);
            return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Failed,
                $"Windows could not watch for {shortcut.ToDisplayString(KeyLabelPlatform.Windows)} (error {error}).");
        }

        _byId[id] = (nativeId, callback, true);
        _callbacks[nativeId] = callback;
        _adminBridge.Publish(_router.Snapshot());
        return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Registered);
    }

    private T RunOnLoop<T>(Func<T> work)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId)
        {
            return work();
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Enqueue(() =>
        {
            try
            {
                completion.SetResult(work());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });

        if (!PostThreadMessageW(_threadId, WmRunQueued, 0, 0))
        {
            throw new InvalidOperationException($"The hotkey thread is not responding (error {Marshal.GetLastPInvokeError()}).");
        }

        return completion.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    private bool UnregisterOnLoop(string id)
    {
        if (!_byId.Remove(id, out var existing))
        {
            return false;
        }

        _callbacks.Remove(existing.NativeId);
        if (!existing.Hooked)
        {
            return UnregisterHotKey(0, existing.NativeId);
        }

        _router.Remove(existing.NativeId);
        UpdateHookOnLoop();
        _adminBridge.Publish(_router.Snapshot());
        return true;
    }

    private void EndCaptureOnLoop(Action<Shortcut> onPressed)
    {
        if (_capture != onPressed)
        {
            return;
        }

        _capture = null;
        _router.Capturing = false;
        UpdateHookOnLoop();
    }

    /// <summary>Installs the hook when the router needs it and removes it when not. False if installing failed.</summary>
    private unsafe bool UpdateHookOnLoop()
    {
        if (_router.IsActive == (_hook != 0))
        {
            return true;
        }

        if (_hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
            s_hookOwner = null;
            return true;
        }

        s_hookOwner = this;
        _hook = SetWindowsHookExW(WH_KEYBOARD_LL, &HookProc, GetModuleHandleW(null), 0);
        if (_hook == 0)
        {
            s_hookOwner = null;
            _logger.LogWarning("Could not install the keyboard hook for Win shortcuts (error {Error})", Marshal.GetLastPInvokeError());
            return false;
        }

        return true;
    }

    /// <summary>
    /// Called by Windows for every keystroke while installed, on the loop thread. It must return quickly
    /// (Windows drops slow hooks), so shortcuts run from a posted message, not from here.
    /// </summary>
    [UnmanagedCallersOnly]
    private static unsafe nint HookProc(int code, nuint message, nint data)
    {
        var owner = s_hookOwner;
        if (code == HC_ACTION && owner is not null)
        {
            try
            {
                if (owner.HandleKey((uint)message, (KBDLLHOOKSTRUCT*)data))
                {
                    return 1;
                }
            }
            catch (Exception ex)
            {
                owner._logger.LogError(ex, "Keyboard hook failed");
            }
        }

        return CallNextHookEx(0, code, message, data);
    }

    /// <returns>True to hide the key from Windows.</returns>
    private unsafe bool HandleKey(uint message, KBDLLHOOKSTRUCT* key)
    {
        var virtualKey = key->vkCode;

        // Fast path for nearly every keystroke. Injected input (other tools, our own dummy key) is not ours.
        if ((key->flags & LLKHF_INJECTED) != 0 || !_router.MayHandle(virtualKey))
        {
            return false;
        }

        var down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
        var held = HeldModifiers();
        var captureHere = _router.Capturing && down && (held & ShortcutModifiers.Meta) != 0 && OwnWindowIsInFront();
        switch (_router.OnKey(virtualKey, down, held, captureHere, out var nativeId))
        {
            case MetaKeyAction.Fire:
                KeepStartMenuClosed();
                PostThreadMessageW(_threadId, WmHookFired, (nuint)nativeId, 0);
                return true;
            case MetaKeyAction.Capture:
                KeepStartMenuClosed();
                if (_capture is { } capture && WindowsVirtualKeys.TryGetKeyName(virtualKey, out var name))
                {
                    var shortcut = new Shortcut(held, name);
                    _work.Enqueue(() => capture(shortcut));
                    PostThreadMessageW(_threadId, WmRunQueued, 0, 0);
                }

                return true;
            case MetaKeyAction.Swallow:
                return true;
            default:
                return false;
        }
    }

    internal static ShortcutModifiers HeldModifiers()
    {
        var held = ShortcutModifiers.None;
        if (IsDown(VK_CONTROL)) held |= ShortcutModifiers.Control;
        if (IsDown(VK_MENU)) held |= ShortcutModifiers.Alt;
        if (IsDown(VK_SHIFT)) held |= ShortcutModifiers.Shift;
        if (IsDown(VK_LWIN) || IsDown(VK_RWIN)) held |= ShortcutModifiers.Meta;
        return held;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private static bool OwnWindowIsInFront()
    {
        var window = InputNative.GetForegroundWindow();
        return window != 0 && GetWindowThreadProcessId(window, out var process) != 0 && process == (uint)Environment.ProcessId;
    }

    /// <summary>
    /// The shell opens the Start menu when Win is released without another key in between. The shortcut's key
    /// was hidden from it, so an unassigned key stands in for it.
    /// </summary>
    internal static unsafe void KeepStartMenuClosed()
    {
        var inputs = stackalloc InputNative.INPUT[2];
        inputs[0] = InputNative.Key(VK_UNASSIGNED, up: false);
        inputs[1] = InputNative.Key(VK_UNASSIGNED, up: true);
        InputNative.SendInput(2, inputs, sizeof(InputNative.INPUT));
    }

    private void MessageLoop()
    {
        // Creates the thread's message queue before anyone posts to it.
        PeekMessageW(out _, 0, 0, 0, PM_NOREMOVE);
        _threadId = GetCurrentThreadId();
        _ready.Set();

        while (GetMessageW(out var message, 0, 0, 0) > 0)
        {
            if ((message.message is WM_HOTKEY or WmHookFired) && _callbacks.TryGetValue((int)message.wParam, out var callback))
            {
                try
                {
                    callback();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Global shortcut handler failed");
                }
            }
            else if (message.message == WmRunQueued)
            {
                while (_work.TryDequeue(out var work))
                {
                    try
                    {
                        work();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Hotkey thread work failed");
                    }
                }
            }
        }

        foreach (var (nativeId, _, hooked) in _byId.Values)
        {
            if (!hooked)
            {
                UnregisterHotKey(0, nativeId);
            }
        }

        if (_hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
            s_hookOwner = null;
        }

        _byId.Clear();
        _callbacks.Clear();
    }

    private sealed class CaptureScope(WindowsGlobalHotkeyService owner, Action<Shortcut> onPressed) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && !owner._disposed)
            {
                owner.RunOnLoop(() =>
                {
                    owner.EndCaptureOnLoop(onPressed);
                    return true;
                });
            }
        }
    }
}
