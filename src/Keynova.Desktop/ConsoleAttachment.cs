using System.Runtime.InteropServices;

namespace Keynova.Desktop;

/// <summary>
/// Keynova is a GUI (WinExe) application, so on Windows it has no console of its own. When started
/// from a terminal with options, attach to that terminal so replies and errors are visible.
/// </summary>
internal static partial class ConsoleAttachment
{
    private const uint AttachParentProcess = 0xFFFFFFFF;

    public static void AttachToParentIfAny()
    {
        if (OperatingSystem.IsWindows())
        {
            AttachConsole(AttachParentProcess);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint dwProcessId);
}
