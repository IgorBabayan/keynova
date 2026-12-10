namespace Keynova.Platform.Windows;

public static class IconPixels
{
    /// <summary>
    /// Shell images are premultiplied BGRA; icons are drawn from straight alpha. Bitmaps where some colour
    /// exceeds its alpha are already straight and are returned unchanged.
    /// </summary>
    public static byte[] Unpremultiply(byte[] pixels)
    {
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3];
            if (pixels[i] > alpha || pixels[i + 1] > alpha || pixels[i + 2] > alpha)
            {
                return pixels;
            }
        }

        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3];
            if (alpha is 0 or 255)
            {
                continue;
            }

            pixels[i] = (byte)Math.Min(255, (pixels[i] * 255 + (alpha / 2)) / alpha);
            pixels[i + 1] = (byte)Math.Min(255, (pixels[i + 1] * 255 + (alpha / 2)) / alpha);
            pixels[i + 2] = (byte)Math.Min(255, (pixels[i + 2] * 255 + (alpha / 2)) / alpha);
        }

        return pixels;
    }
}
