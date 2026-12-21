using System.Buffers.Binary;
using System.Text;

namespace Keynova.Application.Preview;

public enum FilePreviewKind
{
    /// <summary>Nothing to show but the file's details (a program, an archive, a missing file).</summary>
    None,
    Text,
    Image,
    Folder,
}

/// <summary>What the launcher shows beside the results for a selected file or folder.</summary>
public sealed record FilePreview
{
    public required string Path { get; init; }

    public required string Name { get; init; }

    public FilePreviewKind Kind { get; init; }

    /// <summary>The start of a text file.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The file is longer than <see cref="Text"/>.</summary>
    public bool IsTruncated { get; init; }

    public long? Size { get; init; }

    public DateTimeOffset? Modified { get; init; }

    /// <summary>What a folder holds; <see cref="FilePreviewReader.MaxFolderItems"/> means "that many or more".</summary>
    public int? ItemCount { get; init; }

    /// <summary>A picture's size in pixels, when its header could be read.</summary>
    public ImageInfo? Image { get; init; }

    /// <summary>Shown in place of the content: "Empty file", "No preview available"…</summary>
    public string? Message { get; init; }
}

/// <param name="Rotation">Degrees clockwise the pixels must be turned to stand upright (a phone photo's EXIF orientation).</param>
public readonly record struct ImageInfo(int Width, int Height, int Rotation = 0)
{
    /// <summary>The size as it is looked at.</summary>
    public (int Width, int Height) Upright => Rotation is 90 or 270 ? (Height, Width) : (Width, Height);
}

/// <summary>
/// Reads what a preview needs and no more: the first kilobytes of a text file, a picture's header, a folder's
/// first entries. Never called on the UI thread.
/// </summary>
public static class FilePreviewReader
{
    /// <summary>The preview shows a screenful; reading more only costs time and memory.</summary>
    public const int MaxTextBytes = 16 * 1024;

    public const int MaxTextLines = 200;

    public const int MaxLineLength = 400;

    public const int MaxFolderItems = 1000;

    /// <summary>Pictures above this are not decoded.</summary>
    public const long MaxImageBytes = 96L * 1024 * 1024;

    /// <summary>A small file can still unpack to gigabytes of pixels; pictures above this are not decoded either.</summary>
    public const long MaxImagePixels = 100_000_000;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".bmp", ".webp", ".ico",
    };

    public static bool IsImageName(string path) => ImageExtensions.Contains(System.IO.Path.GetExtension(path));

    public static FilePreview Load(string path, CancellationToken cancellationToken = default)
    {
        var trimmed = System.IO.Path.TrimEndingDirectorySeparator(path);
        var name = System.IO.Path.GetFileName(trimmed);
        var preview = new FilePreview { Path = path, Name = name.Length == 0 ? path : name };
        try
        {
            if (Directory.Exists(path))
            {
                return LoadFolder(preview, cancellationToken);
            }

            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return preview with { Message = "This file is no longer there." };
            }

            preview = preview with { Size = info.Length, Modified = info.LastWriteTimeUtc };
            cancellationToken.ThrowIfCancellationRequested();
            if (IsImageName(path))
            {
                return LoadImage(preview, info);
            }

            return info.Length == 0 ? preview with { Message = "Empty file" } : LoadText(preview, info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
        {
            return preview with { Kind = FilePreviewKind.None, Message = "This file can't be read." };
        }
    }

    private static FilePreview LoadFolder(FilePreview preview, CancellationToken cancellationToken)
    {
        var info = new DirectoryInfo(preview.Path);
        var count = 0;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (var _ in Directory.EnumerateFileSystemEntries(preview.Path, "*", options))
        {
            if (++count >= MaxFolderItems)
            {
                break;
            }

            if ((count & 0xFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        return preview with { Kind = FilePreviewKind.Folder, Modified = info.LastWriteTimeUtc, ItemCount = count };
    }

    private static FilePreview LoadImage(FilePreview preview, FileInfo info)
    {
        if (info.Length > MaxImageBytes)
        {
            return preview with { Message = "This picture is too large to preview." };
        }

        using var stream = OpenShared(info.FullName);
        if (!ImageHeader.TryRead(stream, out var image))
        {
            // Only pictures small enough to decode blind; the decoder then says whether it is one at all.
            return info.Length <= 8 * 1024 * 1024 ? preview with { Kind = FilePreviewKind.Image } : preview with { Message = "No preview available" };
        }

        return (long)image.Width * image.Height > MaxImagePixels
            ? preview with { Image = image, Message = "This picture is too large to preview." }
            : preview with { Kind = FilePreviewKind.Image, Image = image };
    }

    /// <summary>Shows the home folder as "~".</summary>
    public static string AbbreviateHome(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 0 && path.StartsWith(home, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && (path.Length == home.Length || path[home.Length] is '/' or '\\')
            ? "~" + path[home.Length..]
            : path;
    }

    private static FilePreview LoadText(FilePreview preview, FileInfo info)
    {
        var buffer = new byte[(int)Math.Min(info.Length, MaxTextBytes)];
        int read;
        using (var stream = OpenShared(info.FullName))
        {
            read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }

        var bytes = buffer.AsSpan(0, read);
        if (read == 0)
        {
            return preview with { Message = "Empty file" };
        }

        if (!TryDecode(bytes, cutShort: read < info.Length, out var text))
        {
            return preview with { Message = "No preview available" };
        }

        var shown = Clip(text, out var clipped);
        return preview with { Kind = FilePreviewKind.Text, Text = shown, IsTruncated = clipped || read < info.Length };
    }

    /// <summary>Other programs may have the file open, or be writing to it: never get in their way.</summary>
    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan);

    /// <summary>
    /// Decodes the start of a file as text, or says it isn't text. A byte-order mark decides; without one it is
    /// UTF-8 when that is valid, and otherwise a single-byte text as long as it has no control bytes.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, bool cutShort, out string text)
    {
        text = string.Empty;
        if (bytes.StartsWith<byte>([0xEF, 0xBB, 0xBF]))
        {
            text = Encoding.UTF8.GetString(bytes[3..]);
            return true;
        }

        if (bytes.StartsWith<byte>([0xFF, 0xFE]) || bytes.StartsWith<byte>([0xFE, 0xFF]))
        {
            var encoding = bytes[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode;
            text = encoding.GetString(bytes[2..(bytes.Length - (bytes.Length & 1))]);
            return true;
        }

        // Binary formats nearly always have a zero or other control byte in their first kilobytes.
        foreach (var b in bytes)
        {
            if (b < 0x20 && b is not ((byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0C or 0x1B))
            {
                return false;
            }
        }

        var utf8 = bytes;
        if (cutShort)
        {
            // The read may have ended inside a character: leave the unfinished one out.
            var end = utf8.Length;
            var back = 0;
            while (end > 0 && back < 3 && (utf8[end - 1] & 0xC0) == 0x80)
            {
                end--;
                back++;
            }

            if (end > 0 && utf8[end - 1] >= 0xC0)
            {
                var needed = utf8[end - 1] >= 0xF0 ? 3 : utf8[end - 1] >= 0xE0 ? 2 : 1;
                if (back < needed)
                {
                    utf8 = utf8[..(end - 1)];
                }
            }
        }

        if (System.Text.Unicode.Utf8.IsValid(utf8))
        {
            text = Encoding.UTF8.GetString(utf8);
            return true;
        }

        text = Encoding.Latin1.GetString(bytes);
        return true;
    }

    /// <summary>Keeps the first lines, and the start of very long ones (minified files), so laying the text out stays cheap.</summary>
    public static string Clip(string text, out bool clipped)
    {
        clipped = false;
        var builder = new StringBuilder(Math.Min(text.Length, 8192));
        var lines = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (lines == MaxTextLines)
            {
                clipped = true;
                break;
            }

            if (lines > 0)
            {
                builder.Append('\n');
            }

            if (line.Length > MaxLineLength)
            {
                builder.Append(line[..MaxLineLength]).Append('…');
                clipped = true;
            }
            else
            {
                builder.Append(line);
            }

            lines++;
        }

        return builder.ToString().TrimEnd('\n');
    }

    /// <summary>"1.4 MB": binary multiples, one decimal under 10.</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{bytes} bytes");
        }

        ReadOnlySpan<string> units = ["KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var unit = -1;
        do
        {
            value /= 1024;
            unit++;
        }
        while (value >= 1024 && unit < units.Length - 1);
        return string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{value.ToString(value < 10 ? "0.#" : "0", System.Globalization.CultureInfo.CurrentCulture)} {units[unit]}");
    }
}

/// <summary>
/// Reads a picture's size (and a JPEG's orientation) from its first bytes, so a large photo can be decoded
/// straight to the size it is shown at instead of in full.
/// </summary>
public static class ImageHeader
{
    public static bool TryRead(Stream stream, out ImageInfo info)
    {
        info = default;
        Span<byte> head = stackalloc byte[32];
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        head = head[..read];
        if (read < 10)
        {
            return false;
        }

        if (head.StartsWith<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) && read >= 24)
        {
            return Valid(BinaryPrimitives.ReadInt32BigEndian(head[16..]), BinaryPrimitives.ReadInt32BigEndian(head[20..]), 0, out info);
        }

        if (head.StartsWith("GIF8"u8))
        {
            return Valid(BinaryPrimitives.ReadUInt16LittleEndian(head[6..]), BinaryPrimitives.ReadUInt16LittleEndian(head[8..]), 0, out info);
        }

        if (head.StartsWith("BM"u8) && read >= 26)
        {
            // Top-down bitmaps store a negative height.
            return Valid(BinaryPrimitives.ReadInt32LittleEndian(head[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(head[22..])), 0, out info);
        }

        if (head.StartsWith("RIFF"u8) && read >= 30 && head[8..12].SequenceEqual("WEBP"u8))
        {
            return TryReadWebP(head, out info);
        }

        if (head.StartsWith<byte>([0, 0, 1, 0]))
        {
            // The first entry of an icon; 0 stands for 256.
            return Valid(head[6] == 0 ? 256 : head[6], head[7] == 0 ? 256 : head[7], 0, out info);
        }

        if (head.StartsWith<byte>([0xFF, 0xD8]) && stream.CanSeek)
        {
            stream.Position = 2;
            return TryReadJpeg(stream, out info);
        }

        return false;
    }

    private static bool Valid(int width, int height, int rotation, out ImageInfo info)
    {
        info = new ImageInfo(width, height, rotation);
        return width > 0 && height > 0;
    }

    private static bool TryReadWebP(ReadOnlySpan<byte> head, out ImageInfo info)
    {
        info = default;
        var format = head[12..16];
        if (format.SequenceEqual("VP8X"u8))
        {
            return Valid(1 + (head[24] | head[25] << 8 | head[26] << 16), 1 + (head[27] | head[28] << 8 | head[29] << 16), 0, out info);
        }

        if (format.SequenceEqual("VP8L"u8) && head[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(head[21..]);
            return Valid((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1, 0, out info);
        }

        if (format.SequenceEqual("VP8 "u8) && head[23] == 0x9D && head[24] == 0x01 && head[25] == 0x2A)
        {
            return Valid(BinaryPrimitives.ReadUInt16LittleEndian(head[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(head[28..]) & 0x3FFF, 0, out info);
        }

        return false;
    }

    /// <summary>Walks the JPEG segments to the frame header, picking up the EXIF orientation on the way.</summary>
    private static bool TryReadJpeg(Stream stream, out ImageInfo info)
    {
        info = default;
        var rotation = 0;
        Span<byte> segment = stackalloc byte[4];
        Span<byte> frame = stackalloc byte[5];

        // A frame header is within the first few dozen segments of any real file.
        for (var i = 0; i < 256; i++)
        {
            if (stream.ReadAtLeast(segment, 4, throwOnEndOfStream: false) < 4 || segment[0] != 0xFF)
            {
                return false;
            }

            var marker = segment[1];
            var length = BinaryPrimitives.ReadUInt16BigEndian(segment[2..]);
            if (length < 2)
            {
                return false;
            }

            var next = stream.Position + length - 2;
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return stream.ReadAtLeast(frame, 5, throwOnEndOfStream: false) == 5
                    && Valid(BinaryPrimitives.ReadUInt16BigEndian(frame[3..]), BinaryPrimitives.ReadUInt16BigEndian(frame[1..]), rotation, out info);
            }

            if (marker == 0xE1 && length >= 16)
            {
                var exif = new byte[length - 2];
                if (stream.ReadAtLeast(exif, exif.Length, throwOnEndOfStream: false) == exif.Length)
                {
                    rotation = ExifRotation(exif) ?? rotation;
                }
            }
            else if (marker == 0xDA)
            {
                return false;
            }

            stream.Position = next;
        }

        return false;
    }

    /// <summary>The Orientation tag (0x0112) of the first image directory, as degrees clockwise.</summary>
    private static int? ExifRotation(ReadOnlySpan<byte> exif)
    {
        if (!exif.StartsWith("Exif\0\0"u8) || exif.Length < 14)
        {
            return null;
        }

        var tiff = exif[6..];
        bool little;
        if (tiff.StartsWith("II"u8))
        {
            little = true;
        }
        else if (tiff.StartsWith("MM"u8))
        {
            little = false;
        }
        else
        {
            return null;
        }

        var offset = U32(tiff[4..], little);
        if (offset > tiff.Length - 2)
        {
            return null;
        }

        var directory = tiff[(int)offset..];
        var count = U16(directory, little);
        for (var i = 0; i < count; i++)
        {
            var at = 2 + i * 12;
            if (at + 12 > directory.Length)
            {
                break;
            }

            if (U16(directory[at..], little) == 0x0112)
            {
                return U16(directory[(at + 8)..], little) switch
                {
                    3 or 4 => 180,
                    5 or 6 => 90,
                    7 or 8 => 270,
                    _ => 0,
                };
            }
        }

        return null;
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private static uint U32(ReadOnlySpan<byte> bytes, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
