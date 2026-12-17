using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Platform.Windows.Native;

namespace Keynova.Platform.Windows;

[SupportedOSPlatform("windows")]
public static class WindowsProgramFiles
{
    /// <summary>Maps a native library as a program file until the process exits, without running its start-up code or loading what it needs.</summary>
    public static void Map(string path)
    {
        if (NativeMethods.LoadLibraryExW(path, 0, NativeMethods.DONT_RESOLVE_DLL_REFERENCES) == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }
}
