using System.Text;
using Keynova.Application.Preview;

namespace Keynova.UnitTests.Application;

[TestClass]
public sealed class FilePreviewTests
{
    private static string TempFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Write(string folder, string name, byte[] content)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    [TestMethod]
    public void TextFiles_ShowTheirStart()
    {
        var folder = TempFolder();
        try
        {
            var notes = FilePreviewReader.Load(Write(folder, "notes.txt", Encoding.UTF8.GetBytes("Привіт\r\nsecond line\n")));
            Assert.AreEqual(FilePreviewKind.Text, notes.Kind);
            Assert.AreEqual("Привіт\nsecond line", notes.Text);
            Assert.AreEqual("notes.txt", notes.Name);
            Assert.IsFalse(notes.IsTruncated);
            Assert.AreEqual(26, notes.Size);
            Assert.IsNotNull(notes.Modified);

            var withMark = FilePreviewReader.Load(Write(folder, "bom.cs", [0xEF, 0xBB, 0xBF, .. "class A;"u8]));
            Assert.AreEqual("class A;", withMark.Text, "the byte-order mark is not shown");

            var wide = FilePreviewReader.Load(Write(folder, "wide.txt", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("wide")]));
            Assert.AreEqual("wide", wide.Text);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    public void LongFiles_AreReadOnlyAtTheStart()
    {
        var folder = TempFolder();
        try
        {
            // Two-byte characters, so the read ends in the middle of one.
            var big = FilePreviewReader.Load(Write(folder, "big.log", Encoding.UTF8.GetBytes("a" + new string('я', FilePreviewReader.MaxTextBytes))));
            Assert.AreEqual(FilePreviewKind.Text, big.Kind);
            Assert.IsTrue(big.IsTruncated);
            Assert.IsFalse(big.Text.Contains('\uFFFD'), "a character cut in half is left out, not shown as a replacement mark");
            Assert.AreEqual(FilePreviewReader.MaxLineLength + 1, big.Text.Length, "a very long line is cut");
            Assert.AreEqual(FilePreviewReader.MaxTextBytes * 2 + 1, big.Size);

            var many = FilePreviewReader.Load(Write(folder, "many.txt", Encoding.UTF8.GetBytes(string.Join('\n', Enumerable.Range(1, 1000)))));
            Assert.HasCount(FilePreviewReader.MaxTextLines, many.Text.Split('\n'));
            Assert.IsTrue(many.IsTruncated);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    public void WhatIsNotText_ShowsOnlyItsDetails()
    {
        var folder = TempFolder();
        try
        {
            var binary = FilePreviewReader.Load(Write(folder, "tool.bin", [0x7F, 0x45, 0x4C, 0x46, 0, 0, 1, 2]));
            Assert.AreEqual(FilePreviewKind.None, binary.Kind);
            Assert.AreEqual("No preview available", binary.Message);
            Assert.AreEqual(8, binary.Size);

            Assert.AreEqual("Empty file", FilePreviewReader.Load(Write(folder, "empty.txt", [])).Message);

            var missing = FilePreviewReader.Load(Path.Combine(folder, "gone.txt"));
            Assert.AreEqual(FilePreviewKind.None, missing.Kind);
            Assert.AreEqual("gone.txt", missing.Name);
            Assert.IsNotNull(missing.Message);

            Write(folder, "a", [1]);
            var listed = FilePreviewReader.Load(folder);
            Assert.AreEqual(FilePreviewKind.Folder, listed.Kind);
            Assert.AreEqual(3, listed.ItemCount);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    public void Cancelling_StopsBeforeTheFileIsRead()
    {
        var folder = TempFolder();
        try
        {
            var path = Write(folder, "notes.txt", "text"u8.ToArray());
            Assert.ThrowsExactly<OperationCanceledException>(() => FilePreviewReader.Load(path, new CancellationToken(true)));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    public void Pictures_AreKnownByNameAndMeasuredFromTheirHeader()
    {
        Assert.IsTrue(FilePreviewReader.IsImageName("/photos/Holiday.JPG"));
        Assert.IsTrue(FilePreviewReader.IsImageName("icon.webp"));
        Assert.IsFalse(FilePreviewReader.IsImageName("drawing.svg"), "an SVG is shown as the text it is");
        Assert.IsFalse(FilePreviewReader.IsImageName("png"));

        var folder = TempFolder();
        try
        {
            var picture = FilePreviewReader.Load(Write(folder, "shot.png", Png(1920, 1080)));
            Assert.AreEqual(FilePreviewKind.Image, picture.Kind);
            Assert.AreEqual(new ImageInfo(1920, 1080), picture.Image);

            var huge = FilePreviewReader.Load(Write(folder, "bomb.png", Png(60000, 60000)));
            Assert.AreEqual(FilePreviewKind.None, huge.Kind, "never unpacked into gigabytes of pixels");
            Assert.AreEqual(60000, huge.Image!.Value.Width);
            StringAssert.Contains(huge.Message, "too large");

            var broken = FilePreviewReader.Load(Write(folder, "broken.png", "not a picture"u8.ToArray()));
            Assert.AreEqual(FilePreviewKind.Image, broken.Kind, "a small file is left to the decoder");
            Assert.IsNull(broken.Image);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    public void ImageHeaders_GiveTheSizeOfEveryFormat()
    {
        Assert.AreEqual(new ImageInfo(640, 480), Read(Png(640, 480)));
        Assert.AreEqual(new ImageInfo(300, 200), Read([.. "GIF89a"u8, 0x2C, 0x01, 0xC8, 0x00, 0, 0, 0, 0]));

        var bmp = new byte[32];
        "BM"u8.CopyTo(bmp);
        BitConverter.TryWriteBytes(bmp.AsSpan(18), 800);
        BitConverter.TryWriteBytes(bmp.AsSpan(22), -600);
        Assert.AreEqual(new ImageInfo(800, 600), Read(bmp), "a top-down bitmap stores a negative height");

        // VP8X: canvas width and height minus one, 24 bits each.
        byte[] webp = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. "VP8X"u8, 10, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0x03, 0x00, 0xFF, 0x01, 0x00, 0, 0];
        Assert.AreEqual(new ImageInfo(1024, 512), Read(webp));

        Assert.AreEqual(new ImageInfo(256, 48), Read([0, 0, 1, 0, 1, 0, 0, 48, 0, 0, 0, 0]), "an icon's 0 stands for 256");
        Assert.IsNull(Read("plain text, not a picture at all"u8.ToArray()));
        Assert.IsNull(Read([1, 2, 3]));
    }

    [TestMethod]
    public void JpegHeaders_GiveTheSizeAndWhichWayIsUp()
    {
        Assert.AreEqual(new ImageInfo(4000, 3000), Read(Jpeg(4000, 3000, orientation: null)));

        var sideways = Read(Jpeg(4000, 3000, orientation: 6, bigEndian: false))!.Value;
        Assert.AreEqual(90, sideways.Rotation);
        Assert.AreEqual((3000, 4000), sideways.Upright, "a phone photo held upright");

        Assert.AreEqual(180, Read(Jpeg(10, 20, orientation: 3, bigEndian: true))!.Value.Rotation);
        Assert.AreEqual(270, Read(Jpeg(10, 20, orientation: 8, bigEndian: true))!.Value.Rotation);
        Assert.AreEqual(0, Read(Jpeg(10, 20, orientation: 1, bigEndian: true))!.Value.Rotation);
        Assert.IsNull(Read([0xFF, 0xD8, 0xFF, 0xDA, 0, 2, 0, 0, 0, 0, 0, 0]), "no frame header before the pixels");
    }

    [TestMethod]
    public void Decoding_TellsTextFromBinary()
    {
        Assert.IsTrue(FilePreviewReader.TryDecode("plain"u8, cutShort: false, out var plain));
        Assert.AreEqual("plain", plain);
        Assert.IsFalse(FilePreviewReader.TryDecode([0x50, 0x4B, 0x03, 0x04, 0x00], cutShort: false, out _), "a zero byte means binary");
        Assert.IsTrue(FilePreviewReader.TryDecode([(byte)'c', (byte)'a', (byte)'f', 0xE9], cutShort: false, out var latin));
        Assert.AreEqual("café", latin, "not UTF-8: read as single bytes");
        Assert.IsTrue(FilePreviewReader.TryDecode([(byte)'a', 0xE2, 0x82], cutShort: true, out var cut));
        Assert.AreEqual("a", cut, "the unfinished character at the end of the read is dropped");
        Assert.IsTrue(FilePreviewReader.TryDecode([(byte)'a', 0xE2, 0x82, 0xAC], cutShort: true, out var whole));
        Assert.AreEqual("a€", whole);
    }

    [TestMethod]
    public void Sizes_AreShortAndReadable()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        Assert.AreEqual("0 bytes", FilePreviewReader.FormatSize(0));
        Assert.AreEqual("1023 bytes", FilePreviewReader.FormatSize(1023));
        Assert.AreEqual("1 KB", FilePreviewReader.FormatSize(1024));
        Assert.AreEqual(1.5.ToString("0.#", culture) + " KB", FilePreviewReader.FormatSize(1536));
        Assert.AreEqual("12 MB", FilePreviewReader.FormatSize(12 * 1024 * 1024));
        Assert.AreEqual(2.5.ToString("0.#", culture) + " GB", FilePreviewReader.FormatSize(5L * 512 * 1024 * 1024));
    }

    private static ImageInfo? Read(byte[] bytes) => ImageHeader.TryRead(new MemoryStream(bytes), out var info) ? info : null;

    /// <summary>The signature and header of a PNG: enough to measure, not to decode.</summary>
    private static byte[] Png(int width, int height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 }.CopyTo(bytes, 0);
        "IHDR"u8.CopyTo(bytes.AsSpan(12));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    /// <summary>A JPEG's segments up to its frame header, with an EXIF orientation when asked for.</summary>
    private static byte[] Jpeg(int width, int height, int? orientation, bool bigEndian = true)
    {
        var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46 };
        if (orientation is { } value)
        {
            byte[] tiff = bigEndian
                ? [.. "MM"u8, 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)value, 0, 0, 0, 0, 0, 0]
                : [.. "II"u8, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)value, 0, 0, 0, 0, 0, 0, 0];
            var length = 2 + 6 + tiff.Length;
            bytes.AddRange([0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. "Exif\0\0"u8, .. tiff]);
        }

        bytes.AddRange([0xFF, 0xC0, 0x00, 0x11, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3]);
        bytes.AddRange(new byte[12]);
        return [.. bytes];
    }
}
