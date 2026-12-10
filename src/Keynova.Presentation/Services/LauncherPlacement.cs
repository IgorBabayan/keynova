using Avalonia;
using Keynova.Application.Settings;

namespace Keynova.Presentation.Services;

/// <summary>Pure positioning maths, kept separate from the window so it can be unit-tested.</summary>
public static class LauncherPlacement
{
    /// <param name="workArea">Screen area excluding taskbars and panels, in physical pixels.</param>
    /// <param name="scaling">Screen scale factor (1.0 = 96 DPI).</param>
    /// <param name="windowSize">Window size in device-independent pixels.</param>
    /// <param name="contentHeight">Height of the visible launcher (without the shadow margin) in dip.</param>
    /// <summary>
    /// The point whose monitor the launcher opens on; null means the primary monitor (or the cursor's when the
    /// active window is unknown, e.g. the desktop is in front).
    /// </summary>
    public static Keynova.Platform.Abstractions.ScreenPoint? ChoosePoint(LauncherMonitor monitor, Keynova.Platform.Abstractions.ScreenPoint? cursor, Keynova.Platform.Abstractions.ScreenPoint? activeWindow) => monitor switch
    {
        LauncherMonitor.Primary => null,
        LauncherMonitor.ActiveWindow => activeWindow ?? cursor,
        _ => cursor,
    };

    public static PixelPoint Compute(PixelRect workArea, double scaling, Size windowSize, double contentHeight, LauncherPosition position, double verticalOffset)
    {
        var width = (int)Math.Round(windowSize.Width * scaling);
        var height = (int)Math.Round(windowSize.Height * scaling);
        var x = workArea.X + (workArea.Width - width) / 2;
        int y = position switch
        {
            LauncherPosition.ScreenCenter => workArea.Y + (workArea.Height - (int)Math.Round(contentHeight * scaling)) / 2 - (height - (int)Math.Round(contentHeight * scaling)) / 2,
            _ => workArea.Y + (int)Math.Round(workArea.Height * Math.Clamp(verticalOffset, 0, 0.6)),
        };

        // Keep the window inside the work area even on small or heavily scaled screens.
        x = Math.Clamp(x, workArea.X, Math.Max(workArea.X, workArea.Right - width));
        y = Math.Clamp(y, workArea.Y, Math.Max(workArea.Y, workArea.Bottom - height));
        return new PixelPoint(x, y);
    }
}
