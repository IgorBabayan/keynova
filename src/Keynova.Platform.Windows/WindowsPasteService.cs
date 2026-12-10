using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.Windows;

/// <summary>
/// Waits until another application's window is in front again (the launcher has hidden), then sends Ctrl+V
/// to it. Nothing is sent while Keynova itself is in front, so it can never paste into the launcher or into
/// an unrelated window after a long delay.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPasteService(ILogger<WindowsPasteService>? logger = null) : IPasteService
{
    public static TimeSpan WaitForTarget { get; set; } = TimeSpan.FromSeconds(1);

    private readonly ILogger _logger = logger ?? NullLogger<WindowsPasteService>.Instance;

    public bool IsSupported => true;

    public async Task<LaunchResult> PasteAsync(CancellationToken cancellationToken)
    {
        var ownProcess = (uint)Environment.ProcessId;
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var window = InputNative.GetForegroundWindow();
            if (window != 0 && NativeMethods.GetWindowThreadProcessId(window, out var process) != 0 && process != ownProcess)
            {
                break;
            }

            if (Stopwatch.GetElapsedTime(started) > WaitForTarget)
            {
                return LaunchResult.Failed("The app to paste into didn't come back to the front. The text is on the clipboard.");
            }

            await Task.Delay(15, cancellationToken).ConfigureAwait(false);
        }

        // Give the target a moment to restore its keyboard focus.
        await Task.Delay(40, cancellationToken).ConfigureAwait(false);

        if (SendPasteKeys() != 4)
        {
            // Blocked by UIPI when the target runs as administrator and Keynova does not.
            var error = Marshal.GetLastPInvokeErrorMessage();
            _logger.LogWarning("Paste keystrokes were blocked: {Error}", error);
            return LaunchResult.Failed("Windows blocked pasting into that app (it may be running as administrator). The text is on the clipboard.");
        }

        return LaunchResult.Success;
    }

    private static unsafe uint SendPasteKeys()
    {
        var inputs = stackalloc InputNative.INPUT[4];
        inputs[0] = InputNative.Key(InputNative.VK_CONTROL, up: false);
        inputs[1] = InputNative.Key(InputNative.VK_V, up: false);
        inputs[2] = InputNative.Key(InputNative.VK_V, up: true);
        inputs[3] = InputNative.Key(InputNative.VK_CONTROL, up: true);
        return InputNative.SendInput(4, inputs, sizeof(InputNative.INPUT));
    }
}
