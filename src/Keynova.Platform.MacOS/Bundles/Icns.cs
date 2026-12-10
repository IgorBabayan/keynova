using System.Buffers.Binary;
using Keynova.Platform.Abstractions;
using SkiaSharp;

namespace Keynova.Platform.MacOS.Bundles;

/// <summary>
/// Reads Apple icon files (.icns): PNG images (every icon since OS X 10.7), the 32-bit "ARGB"
/// images and the classic RLE-compressed 24-bit images with their 8-bit masks.
/// JPEG 2000 entries are skipped; Skia can't decode them and modern icons always have PNGs too.
/// </summary>
public static class Icns
{
    /// <summary>One image in the file: its pixel size and where its data is.</summary>
    public readonly record struct Element(string Type, int Size, int Offset, int Length);

    // Pixel sizes of the image types (Retina "@2x" types use their pixel size).
    private static readonly Dictionary<string, int> Sizes = new(StringComparer.Ordinal)
    {
        ["icp4"] = 16, ["icp5"] = 32, ["icp6"] = 64, ["ic07"] = 128, ["ic08"] = 256, ["ic09"] = 512, ["ic10"] = 1024,
        ["ic11"] = 32, ["ic12"] = 64, ["ic13"] = 256, ["ic14"] = 512, ["ic04"] = 16, ["ic05"] = 32,
        ["is32"] = 16, ["il32"] = 32, ["ih32"] = 48, ["it32"] = 128,
    };

    private static readonly Dictionary<string, string> Masks = new(StringComparer.Ordinal)
    {
        ["is32"] = "s8mk", ["il32"] = "l8mk", ["ih32"] = "h8mk", ["it32"] = "t8mk",
    };

    public static IReadOnlyList<Element> ReadElements(ReadOnlySpan<byte> data)
    {
        var elements = new List<Element>();
        if (data.Length < 8 || !data.StartsWith("icns"u8))
        {
            return elements;
        }

        var end = (int)Math.Min(data.Length, BinaryPrimitives.ReadUInt32BigEndian(data[4..]));
        var position = 8;
        while (position + 8 <= end)
        {
            var type = System.Text.Encoding.ASCII.GetString(data.Slice(position, 4));
            var length = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data[(position + 4)..]), int.MaxValue);
            if (length < 8 || position + length > end)
            {
                break;
            }

            elements.Add(new Element(type, Sizes.GetValueOrDefault(type), position + 8, length - 8));
            position += length;
        }

        return elements;
    }

    public static IconImage? Load(string path, int size)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > 16 * 1024 * 1024)
            {
                return null;
            }

            return Decode(File.ReadAllBytes(path), size);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Renders the best image for <paramref name="size"/> as straight-alpha BGRA.</summary>
    public static IconImage? Decode(byte[] data, int size)
    {
        var elements = ReadElements(data);

        // Smallest image at least as large as asked for (downscaling looks better than upscaling), else the largest.
        var candidates = elements.Where(e => e.Size > 0 && !Masks.ContainsValue(e.Type))
            .OrderBy(e => e.Size >= size ? 0 : 1)
            .ThenBy(e => e.Size >= size ? e.Size : -e.Size)
            .ThenBy(e => IsPng(data, e) ? 0 : 1);
        foreach (var element in candidates)
        {
            using var bitmap = DecodeElement(data, element, elements);
            if (bitmap is not null)
            {
                return Render(bitmap, size);
            }
        }

        return null;
    }

    private static bool IsPng(byte[] data, Element element) =>
        data.AsSpan(element.Offset, element.Length).StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);

    private static SKBitmap? DecodeElement(byte[] data, Element element, IReadOnlyList<Element> all)
    {
        var bytes = data.AsSpan(element.Offset, element.Length);
        if (IsPng(data, element))
        {
            return SKBitmap.Decode(bytes);
        }

        if (bytes.StartsWith("ARGB"u8))
        {
            return Planes(bytes[4..], element.Size, channels: 4) is { } argb ? ToBitmap(argb, element.Size, alphaFirst: true, mask: null) : null;
        }

        if (Masks.TryGetValue(element.Type, out var maskType))
        {
            // it32 starts with four zero bytes before the compressed planes.
            var planes = element.Type == "it32" ? bytes[4..] : bytes;
            var count = element.Size * element.Size;
            var rgb = planes.Length == count * 3 ? planes.ToArray() : Planes(planes, element.Size, channels: 3);
            var mask = all.FirstOrDefault(e => e.Type == maskType);
            var alpha = mask.Length == count ? data.AsSpan(mask.Offset, mask.Length).ToArray() : null;
            return rgb is null ? null : ToBitmap(rgb, element.Size, alphaFirst: false, mask: alpha);
        }

        return null;
    }

    /// <summary>
    /// Undoes Apple's PackBits-like compression, one colour plane after another: a byte below 0x80
    /// copies that many plus one literal bytes; otherwise the next byte repeats (n - 0x80 + 3) times.
    /// </summary>
    internal static byte[]? Planes(ReadOnlySpan<byte> source, int size, int channels)
    {
        var count = size * size;
        var output = new byte[count * channels];
        var written = 0;
        var position = 0;
        while (written < output.Length && position < source.Length)
        {
            var control = source[position++];
            if (control < 0x80)
            {
                var run = control + 1;
                if (position + run > source.Length || written + run > output.Length)
                {
                    return null;
                }

                source.Slice(position, run).CopyTo(output.AsSpan(written));
                position += run;
                written += run;
            }
            else
            {
                var run = control - 0x80 + 3;
                if (position >= source.Length || written + run > output.Length)
                {
                    return null;
                }

                output.AsSpan(written, run).Fill(source[position++]);
                written += run;
            }
        }

        return written == output.Length ? output : null;
    }

    /// <summary>Planar channels (A?RGB) into a straight-alpha RGBA bitmap.</summary>
    private static SKBitmap ToBitmap(byte[] planes, int size, bool alphaFirst, byte[]? mask)
    {
        var count = size * size;
        var rgba = new byte[count * 4];
        var colour = alphaFirst ? count : 0;
        for (var i = 0; i < count; i++)
        {
            rgba[(i * 4) + 0] = planes[colour + i];
            rgba[(i * 4) + 1] = planes[colour + count + i];
            rgba[(i * 4) + 2] = planes[colour + (2 * count) + i];
            rgba[(i * 4) + 3] = alphaFirst ? planes[i] : mask?[i] ?? 255;
        }

        var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        return bitmap;
    }

    private static IconImage? Render(SKBitmap source, int size)
    {
        if (source.Width <= 0 || source.Height <= 0)
        {
            return null;
        }

        using var target = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(target))
        {
            canvas.Clear(SKColors.Transparent);
            var scale = Math.Min((float)size / source.Width, (float)size / source.Height);
            var width = source.Width * scale;
            var height = source.Height * scale;
            using var image = SKImage.FromBitmap(source);
            // Same size: copy pixels exactly (Mitchell slightly blurs even at 1:1); otherwise resample smoothly.
            var sampling = source.Width == size && source.Height == size ? SKSamplingOptions.Default : new SKSamplingOptions(SKCubicResampler.Mitchell);
            canvas.DrawImage(image, SKRect.Create((size - width) / 2, (size - height) / 2, width, height), sampling);
        }

        var pixels = new byte[size * size * 4];
        return ReadStraight(target.PeekPixels(), pixels, size) ? new IconImage(size, size, pixels) : null;
    }

    /// <summary>Premultiplied BGRA (what Core Graphics draws) to straight alpha (what Keynova's icons use).</summary>
    internal static void Unpremultiply(Span<byte> bgra)
    {
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            var alpha = bgra[i + 3];
            if (alpha is 0 or 255)
            {
                continue;
            }

            for (var c = 0; c < 3; c++)
            {
                bgra[i + c] = (byte)Math.Min(255, ((bgra[i + c] * 255) + (alpha / 2)) / alpha);
            }
        }
    }

    private static unsafe bool ReadStraight(SKPixmap pixmap, byte[] pixels, int size)
    {
        fixed (byte* destination = pixels)
        {
            return pixmap.ReadPixels(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Unpremul), (nint)destination, size * 4);
        }
    }
}
