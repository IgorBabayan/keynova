using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.Logging;
using static Keynova.Platform.Windows.Native.NativeMethods;

namespace Keynova.Platform.Windows;

/// <summary>
/// RegisterHotKey on a dedicated message-loop thread. Windows delivers WM_HOTKEY only for the registered
/// combinations, so no other keystrokes are ever observed.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsGlobalHotkeyService : IGlobalHotkeyService
{
    private const uint WmRunQueued = WM_APP + 1;

    private readonly ILogger<WindowsGlobalHotkeyService> _logger;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Dictionary<string, (int NativeId, Action Callback)> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Action> _callbacks = [];
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;
    private int _nextNativeId;
    private bool _disposed;

    public WindowsGlobalHotkeyService(ILogger<WindowsGlobalHotkeyService> logger)
    {
        _logger = logger;
        _thread = new Thread(MessageLoop) { IsBackground = true, Name = "Keynova hotkeys" };
        _thread.Start();
        _ready.Wait();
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

        var modifiers = WindowsVirtualKeys.ToModifierFlags(shortcut.Modifiers) | MOD_NOREPEAT;
        return RunOnLoop(() =>
        {
            UnregisterOnLoop(id);
            var nativeId = Interlocked.Increment(ref _nextNativeId);
            if (RegisterHotKey(0, nativeId, modifiers, virtualKey))
            {
                _byId[id] = (nativeId, callback);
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
        });
    }

    public bool Unregister(string id) => !_disposed && RunOnLoop(() => UnregisterOnLoop(id));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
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
        return UnregisterHotKey(0, existing.NativeId);
    }

    private void MessageLoop()
    {
        // Creates the thread's message queue before anyone posts to it.
        PeekMessageW(out _, 0, 0, 0, PM_NOREMOVE);
        _threadId = GetCurrentThreadId();
        _ready.Set();

        while (GetMessageW(out var message, 0, 0, 0) > 0)
        {
            if (message.message == WM_HOTKEY && _callbacks.TryGetValue((int)message.wParam, out var callback))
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
                    work();
                }
            }
        }

        foreach (var (nativeId, _) in _byId.Values)
        {
            UnregisterHotKey(0, nativeId);
        }

        _byId.Clear();
        _callbacks.Clear();
    }
}
