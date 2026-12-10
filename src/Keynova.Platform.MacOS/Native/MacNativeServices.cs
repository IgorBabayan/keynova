using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Platform.MacOS.Bundles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.MacOS.Native;

/// <summary>
/// Cursor and front-window positions in global display points (top-left origin), the same space
/// Avalonia uses for screens on macOS. Window bounds need no permission; titles would, and aren't read.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacWindowPlacementService : IWindowPlacementService
{
    private const uint OnScreenOnly = 1;
    private const uint ExcludeDesktopElements = 16;
    private const nint NumberIntType = 9;

    public ScreenPoint? GetCursorPosition()
    {
        var eventRef = CoreGraphics.CGEventCreate(0);
        if (eventRef == 0)
        {
            return null;
        }

        try
        {
            var point = CoreGraphics.CGEventGetLocation(eventRef);
            return new ScreenPoint((int)Math.Round(point.X), (int)Math.Round(point.Y));
        }
        finally
        {
            ObjC.CFRelease(eventRef);
        }
    }

    public unsafe ScreenPoint? GetActiveWindowCenter()
    {
        using var pool = new ObjC.AutoreleasePool();
        var pid = ObjC.FrontmostProcessId();
        if (pid == 0 || pid == Environment.ProcessId)
        {
            return null;
        }

        var windows = CoreGraphics.CGWindowListCopyWindowInfo(OnScreenOnly | ExcludeDesktopElements, 0);
        if (windows == 0)
        {
            return null;
        }

        try
        {
            var ownerKey = ObjC.String("kCGWindowOwnerPID");
            var layerKey = ObjC.String("kCGWindowLayer");
            var boundsKey = ObjC.String("kCGWindowBounds");

            // Front to back: the first normal-layer window of the front app is the one in use.
            var count = ObjC.CFArrayGetCount(windows);
            for (nint i = 0; i < count; i++)
            {
                var window = ObjC.CFArrayGetValueAtIndex(windows, i);
                if (Int(window, ownerKey) != pid || Int(window, layerKey) != 0)
                {
                    continue;
                }

                if (ObjC.CFDictionaryGetValue(window, boundsKey) is var bounds and not 0
                    && CoreGraphics.CGRectMakeWithDictionaryRepresentation(bounds, out var rect) && rect.Size.Width > 0 && rect.Size.Height > 0)
                {
                    return new ScreenPoint((int)Math.Round(rect.Origin.X + (rect.Size.Width / 2)), (int)Math.Round(rect.Origin.Y + (rect.Size.Height / 2)));
                }
            }

            return null;
        }
        finally
        {
            ObjC.CFRelease(windows);
        }
    }

    private static unsafe int? Int(nint dictionary, nint key)
    {
        var number = ObjC.CFDictionaryGetValue(dictionary, key);
        int value = 0;
        return number != 0 && ObjC.CFNumberGetValue(number, NumberIntType, &value) ? value : null;
    }
}

/// <summary>
/// macOS brings a running app forward itself when it's opened again (Launch Services reuses the instance),
/// so there's nothing to activate separately. What macOS doesn't do is give focus back when Keynova hides
/// its last window: a windowless app stays active. <see cref="ReturnFocus"/> hides Keynova for that.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacWindowActivationService : IWindowActivationService
{
    private static readonly nint HideSelector = ObjC.sel_registerName("hide:");
    private static readonly nint WindowsSelector = ObjC.sel_registerName("windows");
    private static readonly nint IsVisibleSelector = ObjC.sel_registerName("isVisible");
    private static readonly nint IsActiveSelector = ObjC.sel_registerName("isActive");
    private static readonly nint LevelSelector = ObjC.sel_registerName("level");

    /// <summary>NSStatusWindowLevel: the menu bar icon, menus and popups sit at or above it.</summary>
    private const long StatusWindowLevel = 25;

    public bool IsSupported => false;

    public bool TryActivate(AppEntry entry) => false;

    public void ReturnFocus()
    {
        if (!MainThread.IsCurrent)
        {
            return;
        }

        using var pool = new ObjC.AutoreleasePool();
        var app = ObjC.Send(ObjC.Class("NSApplication"), ObjC.Sel.SharedApplication);
        if (app == 0 || !ObjC.SendBool(app, IsActiveSelector))
        {
            return;
        }

        var windows = ObjC.Send(app, WindowsSelector);
        var count = (nint)ObjC.SendNUInt(windows, ObjC.Sel.Count);
        for (nint i = 0; i < count; i++)
        {
            var window = ObjC.Send(windows, ObjC.Sel.ObjectAtIndex, i);
            if (ObjC.SendBool(window, IsVisibleSelector) && ObjC.SendLong(window, LevelSelector) < StatusWindowLevel)
            {
                // Settings or another Keynova window is still open: keep focus.
                return;
            }
        }

        ObjC.Send(app, HideSelector, 0);
    }
}

/// <summary>
/// Clipboard history by polling the pasteboard's change count (macOS has no change notification);
/// one cheap call twice a second. Content marked concealed or transient (password managers) is skipped,
/// and the text is never logged.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacClipboardMonitor(ILogger<MacClipboardMonitor>? logger = null, TimeSpan? interval = null) : IClipboardMonitor
{
    public const int MaxTextLength = 100_000;
    private static readonly string[] SecretTypes = ["org.nspasteboard.ConcealedType", "org.nspasteboard.TransientType", "com.agilebits.onepassword"];
    private readonly ILogger _logger = logger ?? NullLogger<MacClipboardMonitor>.Instance;
    private readonly TimeSpan _interval = interval ?? TimeSpan.FromMilliseconds(500);
    private readonly Lock _gate = new();
    private Timer? _timer;
    private long _lastChange;
    private int _polling;

    public bool IsSupported => true;

    public bool IsRunning { get; private set; }

    public event EventHandler<ClipboardTextCopied>? TextCopied;

    public bool Start()
    {
        lock (_gate)
        {
            if (IsRunning)
            {
                return true;
            }

            // What's already on the clipboard was copied before Keynova started watching.
            _lastChange = ChangeCount();
            _timer = new Timer(_ => Poll(), null, _interval, _interval);
            IsRunning = true;
            _logger.LogInformation("Clipboard history is recording");
            return true;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            if (IsRunning)
            {
                IsRunning = false;
                _logger.LogInformation("Clipboard history stopped recording");
            }
        }
    }

    public void Dispose() => Stop();

    private static long ChangeCount()
    {
        using var pool = new ObjC.AutoreleasePool();
        return ObjC.SendLong(Pasteboard(), ObjC.Sel.ChangeCount);
    }

    private static nint Pasteboard() => ObjC.Send(ObjC.Class("NSPasteboard"), ObjC.Sel.GeneralPasteboard);

    private void Poll()
    {
        if (Interlocked.Exchange(ref _polling, 1) != 0)
        {
            return;
        }

        try
        {
            using var pool = new ObjC.AutoreleasePool();
            var pasteboard = Pasteboard();
            var change = ObjC.SendLong(pasteboard, ObjC.Sel.ChangeCount);
            if (change == Interlocked.Exchange(ref _lastChange, change))
            {
                return;
            }

            var front = ObjC.FrontmostApplication();
            if (front != 0 && ObjC.SendInt(front, ObjC.Sel.ProcessIdentifier) == Environment.ProcessId)
            {
                // Keynova's own copies (e.g. "Copy" in the launcher) aren't history.
                return;
            }

            var types = ObjC.Send(pasteboard, ObjC.Sel.Types);
            if (IsSecret(types))
            {
                return;
            }

            var text = ObjC.ToManaged(ObjC.Send(pasteboard, ObjC.Sel.StringForType, ObjC.String("public.utf8-plain-text")));
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength)
            {
                return;
            }

            var source = front != 0 ? ObjC.ToManaged(ObjC.Send(front, ObjC.Sel.LocalizedName)) : null;
            TextCopied?.Invoke(this, new ClipboardTextCopied(text, source, DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the clipboard failed");
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    private static bool IsSecret(nint types)
    {
        if (types == 0)
        {
            return false;
        }

        var count = (nint)ObjC.SendNUInt(types, ObjC.Sel.Count);
        for (nint i = 0; i < count; i++)
        {
            var type = ObjC.ToManaged(ObjC.Send(types, ObjC.Sel.ObjectAtIndex, i));
            if (type is not null && SecretTypes.Contains(type, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Pastes into the app in front with a synthetic ⌘V. macOS requires the Accessibility permission for
/// that; without it Keynova asks the system to show its prompt and explains, rather than failing silently.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacPasteService : IPasteService
{
    private const ushort KeyV = 0x09;
    internal static TimeSpan WaitForTarget { get; set; } = TimeSpan.FromSeconds(1);

    public const string PermissionMessage =
        "To paste for you, Keynova needs Accessibility access. Allow it in System Settings → Privacy & Security → Accessibility, then try again. The text is on the clipboard.";

    public bool IsSupported => true;

    public static bool IsTrusted => Accessibility.AXIsProcessTrusted();

    public async Task<LaunchResult> PasteAsync(CancellationToken cancellationToken)
    {
        if (!Accessibility.AXIsProcessTrusted())
        {
            Accessibility.RequestTrust();
            return LaunchResult.Failed(PermissionMessage);
        }

        // The launcher hides first; wait until the previous app is in front again.
        var deadline = DateTime.UtcNow + WaitForTarget;
        while (FrontIsKeynova())
        {
            if (DateTime.UtcNow > deadline)
            {
                return LaunchResult.Failed("No app was ready to paste into. The text is on the clipboard.");
            }

            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }

        await Task.Delay(40, cancellationToken).ConfigureAwait(false);
        var source = CoreGraphics.CGEventSourceCreate(CoreGraphics.CombinedSessionState);
        try
        {
            foreach (var down in (bool[])[true, false])
            {
                var key = CoreGraphics.CGEventCreateKeyboardEvent(source, KeyV, down);
                if (key == 0)
                {
                    return LaunchResult.Failed("macOS couldn't create the paste keystroke. The text is on the clipboard.");
                }

                CoreGraphics.CGEventSetFlags(key, CoreGraphics.CommandFlag);
                CoreGraphics.CGEventPost(CoreGraphics.HidEventTap, key);
                ObjC.CFRelease(key);
            }

            return LaunchResult.Success;
        }
        finally
        {
            if (source != 0)
            {
                ObjC.CFRelease(source);
            }
        }
    }

    private static bool FrontIsKeynova()
    {
        using var pool = new ObjC.AutoreleasePool();
        var pid = ObjC.FrontmostProcessId();
        return pid == 0 || pid == Environment.ProcessId;
    }
}

/// <summary>Reduce motion from System Settings → Accessibility → Display, checked at most every 30 s.</summary>
[SupportedOSPlatform("macos")]
public sealed class MacSystemPreferences(TimeProvider? time = null) : ISystemPreferences
{
    private static readonly nint ReduceMotion = ObjC.sel_registerName("accessibilityDisplayShouldReduceMotion");
    private static readonly nint IncreaseContrast = ObjC.sel_registerName("accessibilityDisplayShouldIncreaseContrast");
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private (bool Value, long At)? _motion;
    private (bool Value, long At)? _contrast;

    public bool PrefersReducedMotion => Read(ref _motion, ReduceMotion);

    /// <summary>System Settings → Accessibility → Display → Increase contrast.</summary>
    public bool PrefersHighContrast => Read(ref _contrast, IncreaseContrast);

    private bool Read(ref (bool Value, long At)? slot, nint selector)
    {
        var now = _time.GetTimestamp();
        if (slot is { } cached && _time.GetElapsedTime(cached.At, now) < TimeSpan.FromSeconds(30))
        {
            return cached.Value;
        }

        using var pool = new ObjC.AutoreleasePool();
        var value = ObjC.SendBool(ObjC.Send(ObjC.Class("NSWorkspace"), ObjC.Sel.SharedWorkspace), selector);
        slot = (value, now);
        return value;
    }
}

/// <summary>
/// Icons from the bundle's .icns file (decoded here, fast and cacheable), falling back to what Finder
/// shows (NSWorkspace) for apps whose icon lives only in an asset catalog.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacIconProvider(ILogger<MacIconProvider>? logger = null) : IApplicationIconProvider
{
    private static readonly nint IconForFile = ObjC.sel_registerName("iconForFile:");
    private static readonly nint CgImageForRect = ObjC.sel_registerName("CGImageForProposedRect:context:hints:");
    private readonly ILogger _logger = logger ?? NullLogger<MacIconProvider>.Instance;

    public Task<IconImage?> GetIconAsync(AppEntry entry, int size, CancellationToken cancellationToken) =>
        Task.Run(
            () =>
            {
                try
                {
                    if (entry.IconPath is { } icns && icns.EndsWith(".icns", StringComparison.OrdinalIgnoreCase) && Icns.Load(icns, size) is { } image)
                    {
                        return image;
                    }

                    return Workspace(entry.LaunchTarget, size);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "No icon for {App}", entry.DisplayName);
                    return null;
                }
            },
            cancellationToken);

    private static unsafe IconImage? Workspace(string path, int size)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return null;
        }

        using var pool = new ObjC.AutoreleasePool();
        var image = ObjC.Send(ObjC.Send(ObjC.Class("NSWorkspace"), ObjC.Sel.SharedWorkspace), IconForFile, ObjC.String(path));
        if (image == 0)
        {
            return null;
        }

        var rect = new CGRect { Size = new CGSize { Width = size, Height = size } };
        var cgImage = ObjC.Send(image, CgImageForRect, (nint)(&rect), 0, 0);
        if (cgImage == 0)
        {
            return null;
        }

        var pixels = new byte[size * size * 4];
        var colorSpace = CGColorSpaceCreateDeviceRGB();
        try
        {
            fixed (byte* data = pixels)
            {
                // BGRA in memory, premultiplied: kCGImageAlphaPremultipliedFirst | kCGBitmapByteOrder32Little.
                var context = CGBitmapContextCreate(data, (nuint)size, (nuint)size, 8, (nuint)(size * 4), colorSpace, 2 | (2 << 12));
                if (context == 0)
                {
                    return null;
                }

                CGContextDrawImage(context, new CGRect { Size = new CGSize { Width = size, Height = size } }, cgImage);
                ObjC.CFRelease(context);
            }
        }
        finally
        {
            ObjC.CFRelease(colorSpace);
        }

        Icns.Unpremultiply(pixels);
        return new IconImage(size, size, pixels);
    }

    private const string CoreGraphicsLib = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [DllImport(CoreGraphicsLib)]
    private static extern nint CGColorSpaceCreateDeviceRGB();

    [DllImport(CoreGraphicsLib)]
    private static extern unsafe nint CGBitmapContextCreate(byte* data, nuint width, nuint height, nuint bitsPerComponent, nuint bytesPerRow, nint colorSpace, uint bitmapInfo);

    [DllImport(CoreGraphicsLib)]
    private static extern void CGContextDrawImage(nint context, CGRect rect, nint image);
}
