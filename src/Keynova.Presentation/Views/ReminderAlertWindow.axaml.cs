using Avalonia;
using Avalonia.Controls;
using Keynova.Presentation.ViewModels;

namespace Keynova.Presentation.Views;

/// <summary>
/// The card that shows due timers and reminders in the corner of the screen. It never takes focus, so typing in
/// another app isn't interrupted; it stays until each one is snoozed or dismissed.
/// </summary>
public partial class ReminderAlertWindow : Window
{
    /// <summary>Distance from the screen's working area edges, in device-independent pixels.</summary>
    public const double EdgeMargin = 16;

    public ReminderAlertWindow()
    {
        InitializeComponent();
    }

    public ReminderAlertWindow(ReminderAlertsViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
        Opened += (_, _) => PlaceInCorner();
        SizeChanged += (_, _) => PlaceInCorner();
    }

    /// <summary>Bottom-right of the working area (above the taskbar) of the primary screen.</summary>
    public static PixelPoint CornerPosition(PixelRect workingArea, PixelSize size, double scaling)
    {
        var margin = (int)Math.Round(EdgeMargin * scaling);
        return new PixelPoint(
            Math.Max(workingArea.X, workingArea.Right - size.Width - margin),
            Math.Max(workingArea.Y, workingArea.Bottom - size.Height - margin));
    }

    private void PlaceInCorner()
    {
        if (Screens.Primary is not { } screen)
        {
            return;
        }

        var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        Position = CornerPosition(screen.WorkingArea, size, screen.Scaling);
    }
}
