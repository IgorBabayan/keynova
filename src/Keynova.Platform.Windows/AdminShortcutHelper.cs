using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Threading.Channels;
using Keynova.Platform.Windows.Native;
using static Keynova.Platform.Windows.Native.NativeMethods;

namespace Keynova.Platform.Windows;

/// <summary>
/// The process started as administrator at sign-in (<c>keynova --admin-shortcuts</c>). Windows does not show
/// keys typed into apps running as administrator to Keynova's own keyboard hook; this one sees them.
/// <para>
/// It only acts while such an app is in front, and only on the Win shortcuts Keynova handed it, so it
/// never runs a shortcut twice and never reports ordinary typing. Without a running Keynova it has no
/// shortcuts and no hook installed, and only checks for Keynova every few seconds.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class AdminShortcutHelper
{
    private const uint WmShortcuts = WM_APP + 1;
    private const uint WmFired = WM_APP + 2;
    private const uint WmFocus = WM_APP + 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    private static AdminShortcutHelper? s_hookOwner;

    private readonly MetaKeyRouter _router = new();
    private readonly ConcurrentQueue<AdminShortcut[]> _sets = new();
    private readonly Channel<int> _fired = Channel.CreateUnbounded<int>(new UnboundedChannelOptions { SingleReader = true });
    private readonly string _pipeName;
    private readonly string _executablePath;
    private readonly string _userSid;
    private uint _threadId;
    private uint _keynovaProcessId;
    private nint _hook;

    private AdminShortcutHelper(string userSid, string executablePath)
    {
        _userSid = userSid;
        _executablePath = executablePath;
        _pipeName = AdminShortcutProtocol.PipeName(userSid, executablePath);
    }

    public static int Run(string userSid, string executablePath)
    {
        var helper = new AdminShortcutHelper(userSid, executablePath);
        PeekMessageW(out _, 0, 0, 0, PM_NOREMOVE);
        helper._threadId = GetCurrentThreadId();
        new Thread(helper.ConnectionLoop) { IsBackground = true, Name = "Keynova admin channel" }.Start();
        helper.MessageLoop();
        return 0;
    }

    private void MessageLoop()
    {
        while (GetMessageW(out var message, 0, 0, 0) > 0)
        {
            if (message.message == WmShortcuts)
            {
                AdminShortcut[]? latest = null;
                while (_sets.TryDequeue(out var set))
                {
                    latest = set;
                }

                if (latest is not null)
                {
                    Apply(latest);
                }
            }
            else if (message.message == WmFired)
            {
                // Lets Keynova bring its window in front of the administrator app. Windows only lets a process that
                // may set the foreground itself pass the right on; the hook swallowed the key, so take it first.
                TakeForegroundRight();
                AllowSetForegroundWindow(_keynovaProcessId);
                _fired.Writer.TryWrite((int)message.wParam);
            }
            else if (message.message == WmFocus)
            {
                FocusKeynova(message.lParam);
            }
        }

        Apply([]);
    }

    private unsafe void Apply(AdminShortcut[] shortcuts)
    {
        foreach (var existing in _router.Snapshot())
        {
            _router.Remove(existing.NativeId);
        }

        foreach (var shortcut in shortcuts)
        {
            _router.Add(shortcut.VirtualKey, shortcut.Modifiers, shortcut.NativeId);
        }

        if (_router.IsActive && _hook == 0)
        {
            s_hookOwner = this;
            _hook = SetWindowsHookExW(WH_KEYBOARD_LL, &HookProc, GetModuleHandleW(null), 0);
        }
        else if (!_router.IsActive && _hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
            s_hookOwner = null;
        }
    }

    /// <summary>
    /// Brings Keynova's window in front when Windows refused Keynova itself: an app running without administrator
    /// rights can't take the foreground from one running as administrator. Only Keynova's own windows.
    /// </summary>
    private void FocusKeynova(nint window)
    {
        if (!IsWindow(window)
            || GetWindowThreadProcessId(window, out var processId) == 0
            || !AdminShortcutProtocol.MayFocus(processId, _keynovaProcessId))
        {
            return;
        }

        TakeForegroundRight();
        SetForegroundWindow(window);
    }

    /// <summary>
    /// Sends an empty mouse input. Windows lets the process that sent the last input set the foreground window;
    /// nothing moves and no app sees a click.
    /// </summary>
    private static unsafe void TakeForegroundRight()
    {
        var input = new InputNative.INPUT { type = InputNative.INPUT_MOUSE };
        InputNative.SendInput(1, &input, sizeof(InputNative.INPUT));
    }

    [UnmanagedCallersOnly]
    private static unsafe nint HookProc(int code, nuint message, nint data)
    {
        if (code == HC_ACTION && s_hookOwner is { } owner && owner.HandleKey((uint)message, (KBDLLHOOKSTRUCT*)data))
        {
            return 1;
        }

        return CallNextHookEx(0, code, message, data);
    }

    /// <returns>True to hide the key from Windows.</returns>
    private unsafe bool HandleKey(uint message, KBDLLHOOKSTRUCT* key)
    {
        var virtualKey = key->vkCode;
        if ((key->flags & LLKHF_INJECTED) != 0 || !_router.MayHandle(virtualKey))
        {
            return false;
        }

        var down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
        var held = WindowsGlobalHotkeyService.HeldModifiers();

        // In front of an ordinary window Keynova's own hook sees the key: leave it to Keynova.
        if (down && (held & Domain.Input.ShortcutModifiers.Meta) != 0 && !_router.IsConsumed(virtualKey) && !ForegroundIsElevated())
        {
            return false;
        }

        switch (_router.OnKey(virtualKey, down, held, captureHere: false, out var nativeId))
        {
            case MetaKeyAction.Fire:
                WindowsGlobalHotkeyService.KeepStartMenuClosed();
                PostThreadMessageW(_threadId, WmFired, (nuint)nativeId, 0);
                return true;
            case MetaKeyAction.Swallow:
                return true;
            default:
                return false;
        }
    }

    /// <summary>Whether the app in front runs as administrator. One that can't be inspected counts as one.</summary>
    private static unsafe bool ForegroundIsElevated()
    {
        var window = InputNative.GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out var processId) == 0)
        {
            return false;
        }

        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == 0)
        {
            return true;
        }

        try
        {
            if (!OpenProcessToken(process, TOKEN_QUERY, out var token))
            {
                return true;
            }

            try
            {
                uint elevated = 0;
                return !GetTokenInformation(token, TokenElevation, &elevated, sizeof(uint), out _) || elevated != 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private void ConnectionLoop()
    {
        var header = new byte[2];
        var focus = new byte[AdminShortcutProtocol.FocusSize - 2];
        var entries = new byte[AdminShortcutProtocol.MaxShortcuts * AdminShortcutProtocol.EntrySize];
        while (true)
        {
            // Cheap existence check: connecting to a missing pipe would spin.
            if (!WaitNamedPipeW(@"\\.\pipe\" + _pipeName, 0) && Marshal.GetLastPInvokeError() == ERROR_FILE_NOT_FOUND)
            {
                Thread.Sleep(RetryDelay);
                continue;
            }

            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, AdminShortcutProtocol.HelperPipeOptions);
            using var stop = new CancellationTokenSource();
            Task? writer = null;
            try
            {
                pipe.Connect(1000);
                if (!IsKeynova(pipe))
                {
                    Thread.Sleep(RetryDelay);
                    continue;
                }

                while (_fired.Reader.TryRead(out _))
                {
                    // Presses meant for a previous Keynova.
                }

                writer = WriteFiredAsync(pipe, stop.Token);
                while (true)
                {
                    pipe.ReadExactly(header);
                    if (header[0] == AdminShortcutProtocol.FocusMessage)
                    {
                        pipe.ReadExactly(focus);
                        if (AdminShortcutProtocol.TryDecodeFocus(focus, out var window))
                        {
                            PostThreadMessageW(_threadId, WmFocus, 0, window);
                        }

                        continue;
                    }

                    if (header[0] != AdminShortcutProtocol.ShortcutsMessage)
                    {
                        break;
                    }

                    var length = header[1] * AdminShortcutProtocol.EntrySize;
                    pipe.ReadExactly(entries, 0, length);
                    Post(AdminShortcutProtocol.DecodeShortcuts(entries.AsSpan(0, length)));
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // Keynova quit or restarted.
            }

            Post([]);
            stop.Cancel();
            writer?.ContinueWith(static _ => { }, TaskScheduler.Default).Wait(TimeSpan.FromSeconds(1));
            Thread.Sleep(TimeSpan.FromMilliseconds(500));
        }
    }

    /// <summary>Talks only to the same Keynova executable of the same user, never to another program that took the name.</summary>
    private bool IsKeynova(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var processId)
            || !AdminShortcutProtocol.IsTrustedServer(WindowsWindowActivationService.ProcessPath(processId), ProcessUserSid(processId), _executablePath, _userSid))
        {
            return false;
        }

        _keynovaProcessId = processId;
        return true;
    }

    /// <summary>The account <paramref name="processId"/> runs as, or null when it can't be inspected.</summary>
    private static unsafe string? ProcessUserSid(uint processId)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            if (!OpenProcessToken(process, TOKEN_QUERY, out var token))
            {
                return null;
            }

            try
            {
                // TOKEN_USER: a pointer to the SID (stored in the same buffer) followed by its attributes.
                const uint Size = 256;
                var buffer = stackalloc byte[(int)Size];
                return GetTokenInformation(token, TokenUser, buffer, Size, out _)
                    ? new SecurityIdentifier(*(nint*)buffer).Value
                    : null;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private void Post(AdminShortcut[] shortcuts)
    {
        _sets.Enqueue(shortcuts);
        PostThreadMessageW(_threadId, WmShortcuts, 0, 0);
    }

    private async Task WriteFiredAsync(NamedPipeClientStream pipe, CancellationToken stopping)
    {
        var frame = new byte[AdminShortcutProtocol.FiredSize];
        try
        {
            await foreach (var nativeId in _fired.Reader.ReadAllAsync(stopping).ConfigureAwait(false))
            {
                AdminShortcutProtocol.EncodeFired(nativeId, frame);
                await pipe.WriteAsync(frame, stopping).ConfigureAwait(false);
                await pipe.FlushAsync(stopping).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The reader loop reconnects.
        }
    }
}
