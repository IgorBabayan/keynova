using Avalonia;
using Avalonia.Controls;

namespace Keynova.Presentation.Services;

/// <summary>
/// Opens the tray menu above the tray icon. Avalonia draws the menu on Windows and opens it downwards from the
/// cursor, only keeping it inside the whole screen, so its last items end up behind the taskbar. There is no public
/// option for that, but its window raises <see cref="Window.WindowOpenedEvent"/> before it is laid out and shown.
/// On Linux the desktop draws the menu, and nothing here runs.
/// </summary>
public static class TrayMenuPlacement
{
    /// <summary>The name Avalonia gives the window of a tray menu, followed by the icon's tooltip.</summary>
    public const string MenuWindowNamePrefix = "AvaloniaTrayPopupRoot_";

    /// <summary>
    /// Tray icons are 16 dip high, so a menu this far from the cursor clears the icon wherever on it the click was.
    /// </summary>
    public const double IconSize = 16;

    /// <summary>Places every tray menu opened until the result is disposed.</summary>
    public static IDisposable Watch() => Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
    {
        if (window.Name?.StartsWith(MenuWindowNamePrefix, StringComparison.Ordinal) == true)
        {
            Place(window);
        }
    });

    /// <param name="workArea">Screen area excluding taskbars and panels, in physical pixels.</param>
    /// <param name="scaling">Screen scale factor (1.0 = 96 DPI).</param>
    /// <param name="menuSize">Menu size in device-independent pixels.</param>
    /// <param name="cursor">Where the icon was clicked, in physical pixels.</param>
    public static PixelPoint Compute(PixelRect workArea, double scaling, Size menuSize, PixelPoint cursor)
    {
        var width = (int)Math.Ceiling(menuSize.Width * scaling);
        var height = (int)Math.Ceiling(menuSize.Height * scaling);
        var gap = (int)Math.Ceiling(IconSize * scaling);

        var y = Math.Min(cursor.Y - gap, workArea.Bottom) - height;
        if (y < workArea.Y)
        {
            // No room above: the taskbar is at the top of the screen.
            y = cursor.Y + gap;
        }

        return new PixelPoint(
            Math.Clamp(cursor.X, workArea.X, Math.Max(workArea.X, workArea.Right - width)),
            Math.Clamp(y, workArea.Y, Math.Max(workArea.Y, workArea.Bottom - height)));
    }

    private static void Place(Window menu)
    {
        // Avalonia has just put the window at the cursor. The size is known after layout, which still precedes showing.
        var cursor = menu.Position;
        menu.LayoutUpdated += (_, _) =>
        {
            if ((menu.Screens.ScreenFromPoint(cursor) ?? menu.Screens.Primary) is not { } screen)
            {
                return;
            }

            // The window sizes itself to its content.
            var size = (menu.Content as Control)?.DesiredSize ?? menu.Bounds.Size;
            var position = Compute(screen.WorkingArea, screen.Scaling, size, cursor);
            if (menu.Position != position)
            {
                menu.Position = position;
            }
        };
    }
}
