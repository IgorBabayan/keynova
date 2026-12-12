using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.Windows;

/// <summary>
/// Plays the "Notification" sound from the user's Windows sound scheme (Control Panel → Sound → Sounds), the one
/// Windows itself uses for notifications. Respects a scheme set to "(None)" and the system volume.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsAlertSoundService : IAlertSoundService
{
    /// <summary>The registry alias of the sound scheme's "Notification" event.</summary>
    public const string SoundAlias = "Notification.Default";

    internal const uint SND_ASYNC = 0x0001;
    internal const uint SND_NODEFAULT = 0x0002;
    internal const uint SND_ALIAS = 0x00010000;
    internal const uint SND_SYSTEM = 0x00200000;

    /// <summary>Returns at once; plays at the system-sounds volume; stays silent rather than falling back to the default beep.</summary>
    public const uint Flags = SND_ASYNC | SND_NODEFAULT | SND_ALIAS | SND_SYSTEM;

    private readonly Func<string, uint, bool> _playSound;
    private readonly ILogger _logger;

    /// <param name="playSound">Plays a sound alias with the given flags; defaults to winmm's PlaySound.</param>
    public WindowsAlertSoundService(ILogger<WindowsAlertSoundService>? logger = null, Func<string, uint, bool>? playSound = null)
    {
        _logger = logger ?? NullLogger<WindowsAlertSoundService>.Instance;
        _playSound = playSound ?? ((alias, flags) => PlaySound(alias, 0, flags));
    }

    public bool IsSupported => true;

    public void Play()
    {
        try
        {
            if (!_playSound(SoundAlias, Flags))
            {
                _logger.LogDebug("The notification sound could not be played");
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "The notification sound could not be played");
        }
    }

    [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySound(string sound, nint module, uint flags);
}
