using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static Keynova.Platform.Windows.Native.NativeMethods;

namespace Keynova.Platform.Windows;

/// <summary>
/// Lock, sleep and sign out through the Win32 API; restart and shut down through shutdown.exe from the
/// system folder (arguments passed separately, no shell). Apps are never force-closed: one with unsaved work
/// can still ask the user and stop the shutdown.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPowerService(ILogger<WindowsPowerService>? logger = null) : ISystemPowerService
{
    private readonly ILogger _logger = logger ?? NullLogger<WindowsPowerService>.Instance;

    public bool IsSupported(PowerAction action) => Enum.IsDefined(action);

    public Task<LaunchResult> ExecuteAsync(PowerAction action, CancellationToken cancellationToken) => Task.Run(() =>
    {
        _logger.LogInformation("Running system action {Action}", action);
        return action switch
        {
            PowerAction.Lock => Check(LockWorkStation(), "lock the computer"),
            PowerAction.Sleep => Check(SetSuspendState(false, false, false), "put the computer to sleep"),
            PowerAction.SignOut => Check(ExitWindowsEx(EWX_LOGOFF, SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_FLAG_PLANNED), "sign out"),
            PowerAction.Restart => RunShutdown("/r", "restart"),
            PowerAction.ShutDown => RunShutdown("/s", "shut down"),
            _ => LaunchResult.Failed($"Unknown system action {action}."),
        };
    }, cancellationToken);

    private LaunchResult Check(bool succeeded, string what)
    {
        if (succeeded)
        {
            return LaunchResult.Success;
        }

        var error = Marshal.GetLastPInvokeErrorMessage();
        _logger.LogWarning("Couldn't {What}: {Error}", what, error);
        return LaunchResult.Failed($"Couldn't {what}: {error}");
    }

    private LaunchResult RunShutdown(string mode, string what)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(mode);
        startInfo.ArgumentList.Add("/t");
        startInfo.ArgumentList.Add("0");
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return LaunchResult.Failed($"Couldn't {what}.");
            }

            if (process.WaitForExit(5000) && process.ExitCode != 0)
            {
                _logger.LogWarning("shutdown.exe {Mode} exited with {Code}", mode, process.ExitCode);
                return LaunchResult.Failed($"Couldn't {what} (error {process.ExitCode}).");
            }

            return LaunchResult.Success;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Couldn't {What}", what);
            return LaunchResult.Failed($"Couldn't {what}: {ex.Message}");
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsSystemInfoService : SystemInfoService
{
    protected override string? GetProcessorName()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (key?.GetValue("ProcessorNameString") as string)?.Trim();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    protected override (ulong Total, ulong? Available)? GetMemory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status) ? (status.ullTotalPhys, status.ullAvailPhys) : base.GetMemory();
    }
}

/// <summary>
/// Clipboard listener on a message-only window (AddClipboardFormatListener). It runs only while clipboard
/// history is turned on, reads plain text only, and skips anything marked with the formats password managers
/// use to keep secrets out of clipboard history.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsClipboardMonitor(ILogger<WindowsClipboardMonitor>? logger = null) : IClipboardMonitor
{
    public const int MaxTextLength = 100_000;
    private const string ClassName = "KeynovaClipboardListener";
    private static readonly Lock ClassGate = new();
    private static bool _classRegistered;

    private readonly ILogger _logger = logger ?? NullLogger<WindowsClipboardMonitor>.Instance;
    private readonly Lock _gate = new();
    private Thread? _thread;
    private uint _threadId;
    private uint _excludeFormat;
    private uint _viewerIgnoreFormat;
    private uint _historyFormat;

    public event EventHandler<ClipboardTextCopied>? TextCopied;

    public bool IsSupported => true;

    public bool IsRunning { get; private set; }

    public bool Start()
    {
        lock (_gate)
        {
            if (IsRunning)
            {
                return true;
            }

            _excludeFormat = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
            _viewerIgnoreFormat = RegisterClipboardFormatW("Clipboard Viewer Ignore");
            _historyFormat = RegisterClipboardFormatW("CanIncludeInClipboardHistory");

            using var ready = new ManualResetEventSlim();
            var started = false;
            _thread = new Thread(() => Run(ready, ok => started = ok)) { IsBackground = true, Name = "Keynova clipboard" };
            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
            IsRunning = started;
            if (!started)
            {
                _thread = null;
            }

            return started;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!IsRunning)
            {
                return;
            }

            PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
            _thread?.Join(TimeSpan.FromSeconds(2));
            _thread = null;
            IsRunning = false;
        }
    }

    public void Dispose() => Stop();

    private void Run(ManualResetEventSlim ready, Action<bool> report)
    {
        _threadId = GetCurrentThreadId();
        var handle = GCHandle.Alloc(this);
        nint hwnd = 0;
        try
        {
            var instance = GetModuleHandleW(null);
            if (!EnsureClass(instance))
            {
                report(false);
                ready.Set();
                return;
            }

            hwnd = CreateWindowExW(0, ClassName, null, 0, 0, 0, 0, 0, HWND_MESSAGE, 0, instance, 0);
            if (hwnd == 0)
            {
                _logger.LogWarning("Clipboard listener window could not be created: {Error}", Marshal.GetLastPInvokeErrorMessage());
                report(false);
                ready.Set();
                return;
            }

            SetWindowLongPtr(hwnd, GWLP_USERDATA, GCHandle.ToIntPtr(handle));
            if (!AddClipboardFormatListener(hwnd))
            {
                _logger.LogWarning("Clipboard listener could not be registered: {Error}", Marshal.GetLastPInvokeErrorMessage());
                report(false);
                ready.Set();
                return;
            }

            report(true);
            ready.Set();
            _logger.LogInformation("Clipboard history is recording");
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                DispatchMessageW(in message);
            }

            RemoveClipboardFormatListener(hwnd);
            _logger.LogInformation("Clipboard history stopped recording");
        }
        finally
        {
            if (hwnd != 0)
            {
                DestroyWindow(hwnd);
            }

            handle.Free();
        }
    }

    private static bool EnsureClass(nint instance)
    {
        lock (ClassGate)
        {
            if (_classRegistered)
            {
                return true;
            }

            fixed (char* name = ClassName)
            {
                var windowClass = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = &WindowProc,
                    hInstance = instance,
                    lpszClassName = name,
                };
                _classRegistered = RegisterClassExW(&windowClass) != 0 || Marshal.GetLastPInvokeError() == ERROR_CLASS_ALREADY_EXISTS;
            }

            return _classRegistered;
        }
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        if (message != WM_CLIPBOARDUPDATE)
        {
            return DefWindowProcW(hwnd, message, wParam, lParam);
        }

        try
        {
            var pointer = GetWindowLongPtr(hwnd, GWLP_USERDATA);
            if (pointer != 0 && GCHandle.FromIntPtr(pointer).Target is WindowsClipboardMonitor monitor)
            {
                monitor.OnClipboardUpdate(hwnd);
            }
        }
        catch
        {
            // Nothing may escape into native code.
        }

        return 0;
    }

    private void OnClipboardUpdate(nint hwnd)
    {
        if (IsPrivate() || !IsClipboardFormatAvailable(CF_UNICODETEXT))
        {
            return;
        }

        string? text = null;
        if (!TryOpen(hwnd))
        {
            return;
        }

        try
        {
            if (!AllowedInHistory())
            {
                return;
            }

            var data = GetClipboardData(CF_UNICODETEXT);
            if (data == 0)
            {
                return;
            }

            var pointer = (char*)GlobalLock(data);
            if (pointer == null)
            {
                return;
            }

            try
            {
                var capacity = (int)Math.Min((ulong)GlobalSize(data) / sizeof(char), int.MaxValue);
                var length = new ReadOnlySpan<char>(pointer, capacity).IndexOf('\0');
                length = length < 0 ? capacity : length;
                if (length is > 0 and <= MaxTextLength)
                {
                    text = new string(pointer, 0, length);
                }
            }
            finally
            {
                GlobalUnlock(data);
            }
        }
        finally
        {
            CloseClipboard();
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            TextCopied?.Invoke(this, new ClipboardTextCopied(text, OwnerApplication(), DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            // Never log the text itself.
            _logger.LogWarning(ex, "A clipboard history subscriber failed");
        }
    }

    private bool IsPrivate() =>
        (_excludeFormat != 0 && IsClipboardFormatAvailable(_excludeFormat))
        || (_viewerIgnoreFormat != 0 && IsClipboardFormatAvailable(_viewerIgnoreFormat));

    /// <summary>"CanIncludeInClipboardHistory" set to 0 means the copying app asked to keep it out of history.</summary>
    private bool AllowedInHistory()
    {
        if (_historyFormat == 0 || !IsClipboardFormatAvailable(_historyFormat))
        {
            return true;
        }

        var data = GetClipboardData(_historyFormat);
        if (data == 0 || (ulong)GlobalSize(data) < sizeof(uint))
        {
            return true;
        }

        var value = (uint*)GlobalLock(data);
        try
        {
            return value == null || *value != 0;
        }
        finally
        {
            GlobalUnlock(data);
        }
    }

    private static bool TryOpen(nint hwnd)
    {
        // Another application can hold the clipboard for a moment right after copying.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(hwnd))
            {
                return true;
            }

            Thread.Sleep(15);
        }

        return false;
    }

    private static string? OwnerApplication()
    {
        var owner = GetClipboardOwner();
        if (owner == 0 || GetWindowThreadProcessId(owner, out var pid) == 0)
        {
            return null;
        }

        return WindowsWindowActivationService.ProcessPath(pid) is { } path ? Path.GetFileName(path) : null;
    }
}
