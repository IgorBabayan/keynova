using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Keynova.Presentation.Controls;

namespace Keynova.UITests;

[TestClass]
public sealed class IconCenteringUiTests
{
    /// <summary>Renders an icon in a 28 px tile and returns how far the drawing's centre is from the tile's.</summary>
    private static (double X, double Y) Offset(string iconKey)
    {
        var app = Avalonia.Application.Current!;
        Assert.IsTrue(app.TryGetResource("Icon." + iconKey, ThemeVariant.Dark, out var resource) && resource is Geometry, iconKey);
        var icon = new IconPath
        {
            Data = (Geometry)resource!,
            Width = 15,
            Height = 15,
            Stroke = Brushes.White,
            StrokeThickness = 1.7,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var window = new Window
        {
            Width = 28,
            Height = 28,
            Background = Brushes.Black,
            Content = icon,
        };
        window.Show();
        LauncherUi.Pump();
        using var frame = window.CaptureRenderedFrame() ?? throw new AssertFailedException("No frame was rendered.");
        window.Close();

        using var buffer = frame.Lock();
        var stride = buffer.RowBytes;
        var pixels = new byte[stride * buffer.Size.Height];
        System.Runtime.InteropServices.Marshal.Copy(buffer.Address, pixels, 0, pixels.Length);

        // Intensity-weighted centre of everything drawn.
        double sum = 0, sumX = 0, sumY = 0;
        for (var y = 0; y < buffer.Size.Height; y++)
        {
            for (var x = 0; x < buffer.Size.Width; x++)
            {
                var weight = pixels[(y * stride) + (x * 4) + 1];
                sum += weight;
                sumX += weight * (x + 0.5);
                sumY += weight * (y + 0.5);
            }
        }

        Assert.IsGreaterThan(0, sum, "the icon was drawn");
        return ((sumX / sum) - (buffer.Size.Width / 2.0), (sumY / sum) - (buffer.Size.Height / 2.0));
    }

    [TestMethod]
    [DataRow("calculator")]
    [DataRow("file")]
    [DataRow("clipboard")]
    [DataRow("lock")]
    [DataRow("folder")]
    [DataRow("info")]
    [DataRow("sparkle")]
    [DataRow("stop")]
    public void Icons_AreCentredInTheirTiles(string iconKey) => HeadlessSetup.Run(() =>
    {
        var (x, y) = Offset(iconKey);

        // Icons whose outline is lopsided (a lock's shackle) may lean a little; the box itself is centred.
        Assert.IsLessThan(1.0, Math.Abs(x), $"{iconKey} is {x:F2} px off horizontally");
        Assert.IsLessThan(2.0, Math.Abs(y), $"{iconKey} is {y:F2} px off vertically");
    });
}
