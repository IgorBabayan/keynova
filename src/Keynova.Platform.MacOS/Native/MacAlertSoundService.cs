using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.MacOS.Native;

/// <summary>
/// Plays the alert sound chosen in System Settings → Sound → Sound Effects, at the alert volume set there. AppKit
/// plays it asynchronously.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed partial class MacAlertSoundService : IAlertSoundService
{
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";

    private readonly Action _beep;
    private readonly ILogger _logger;

    /// <param name="beep">Plays the alert sound; defaults to AppKit's NSBeep.</param>
    public MacAlertSoundService(ILogger<MacAlertSoundService>? logger = null, Action? beep = null)
    {
        _logger = logger ?? NullLogger<MacAlertSoundService>.Instance;
        _beep = beep ?? NSBeep;
    }

    public bool IsSupported => true;

    public void Play()
    {
        try
        {
            _beep();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "The alert sound could not be played");
        }
    }

    [LibraryImport(AppKit)]
    private static partial void NSBeep();
}
