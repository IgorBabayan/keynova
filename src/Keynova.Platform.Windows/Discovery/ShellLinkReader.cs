using System.Buffers.Binary;
using System.Text;

namespace Keynova.Platform.Windows.Discovery;

/// <summary>What a Windows shortcut (.lnk) points to.</summary>
public sealed record ShellLinkInfo(
    string? TargetPath,
    string? Arguments,
    string? WorkingDirectory,
    string? Description,
    string? IconLocation,
    int IconIndex,
    string? RelativePath,
    bool IsAdvertised);

/// <summary>
/// Managed reader for the Shell Link binary format ([MS-SHLLINK]). Reading the file directly is far
/// faster than activating the IShellLink COM object for each of hundreds of Start Menu entries, and it
/// works off the UI thread without COM apartment concerns.
/// </summary>
public static class ShellLinkReader
{
    private const int HeaderSize = 0x4C;
    private const uint HasLinkTargetIdList = 0x1;
    private const uint HasLinkInfo = 0x2;
    private const uint HasName = 0x4;
    private const uint HasRelativePath = 0x8;
    private const uint HasWorkingDir = 0x10;
    private const uint HasArguments = 0x20;
    private const uint HasIconLocation = 0x40;
    private const uint IsUnicode = 0x80;
    private const uint EnvironmentBlockSignature = 0xA0000001;
    private const uint DarwinBlockSignature = 0xA0000006;
    private const int MaxFileSize = 1024 * 1024;

    private static ReadOnlySpan<byte> LinkClsid =>
        [0x01, 0x14, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46];

    public static ShellLinkInfo? ReadFile(string path)
    {
        try
        {
            var length = new FileInfo(path).Length;
            return length is < HeaderSize or > MaxFileSize ? null : Parse(File.ReadAllBytes(path));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Returns null for data that is not a well-formed shell link.</summary>
    public static ShellLinkInfo? Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            return ParseCore(data);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static ShellLinkInfo? ParseCore(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data) != HeaderSize || !data.Slice(4, 16).SequenceEqual(LinkClsid))
        {
            return null;
        }

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(data[0x14..]);
        var iconIndex = BinaryPrimitives.ReadInt32LittleEndian(data[0x38..]);
        var offset = HeaderSize;

        if ((flags & HasLinkTargetIdList) != 0)
        {
            offset += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
        }

        string? target = null;
        if ((flags & HasLinkInfo) != 0)
        {
            var linkInfo = data[offset..];
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(linkInfo);
            target = ReadLinkInfoTarget(linkInfo[..size]);
            offset += size;
        }

        var unicode = (flags & IsUnicode) != 0;
        var description = (flags & HasName) != 0 ? ReadStringData(data, ref offset, unicode) : null;
        var relativePath = (flags & HasRelativePath) != 0 ? ReadStringData(data, ref offset, unicode) : null;
        var workingDirectory = (flags & HasWorkingDir) != 0 ? ReadStringData(data, ref offset, unicode) : null;
        var arguments = (flags & HasArguments) != 0 ? ReadStringData(data, ref offset, unicode) : null;
        var iconLocation = (flags & HasIconLocation) != 0 ? ReadStringData(data, ref offset, unicode) : null;

        string? environmentTarget = null;
        var advertised = false;
        while (offset + 8 <= data.Length)
        {
            var blockSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            if (blockSize < 8 || offset + blockSize > data.Length)
            {
                break;
            }

            var signature = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            if (signature == EnvironmentBlockSignature && blockSize >= 0x314)
            {
                environmentTarget = ReadNullTerminatedUnicode(data.Slice(offset + 8 + 260, 520));
                if (string.IsNullOrEmpty(environmentTarget))
                {
                    environmentTarget = ReadNullTerminatedAnsi(data.Slice(offset + 8, 260));
                }
            }
            else if (signature == DarwinBlockSignature)
            {
                advertised = true;
            }

            offset += blockSize;
        }

        if (string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(environmentTarget))
        {
            target = environmentTarget;
        }

        return new ShellLinkInfo(
            Expand(target),
            NullIfEmpty(arguments),
            Expand(workingDirectory),
            NullIfEmpty(description),
            Expand(iconLocation),
            iconIndex,
            NullIfEmpty(relativePath),
            advertised);
    }

    private static string? ReadLinkInfoTarget(ReadOnlySpan<byte> linkInfo)
    {
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[4..]);
        var linkInfoFlags = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[8..]);
        if ((linkInfoFlags & 0x1) == 0)
        {
            // Network-only targets are resolved by the shell when the shortcut is opened.
            return null;
        }

        if (headerSize >= 0x24)
        {
            var unicodeBase = (int)BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x1C..]);
            var unicodeSuffix = (int)BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x20..]);
            if (unicodeBase > 0)
            {
                var basePath = ReadNullTerminatedUnicode(linkInfo[unicodeBase..]);
                var suffix = unicodeSuffix > 0 ? ReadNullTerminatedUnicode(linkInfo[unicodeSuffix..]) : string.Empty;
                return basePath + suffix;
            }
        }

        var localBase = (int)BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x10..]);
        var commonSuffix = (int)BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x18..]);
        var ansiBase = localBase > 0 ? ReadNullTerminatedAnsi(linkInfo[localBase..]) : string.Empty;
        var ansiSuffix = commonSuffix > 0 ? ReadNullTerminatedAnsi(linkInfo[commonSuffix..]) : string.Empty;
        return ansiBase + ansiSuffix;
    }

    private static string ReadStringData(ReadOnlySpan<byte> data, ref int offset, bool unicode)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
        offset += 2;
        var byteCount = unicode ? count * 2 : count;
        var bytes = data.Slice(offset, byteCount);
        offset += byteCount;
        return unicode ? Encoding.Unicode.GetString(bytes) : Encoding.Latin1.GetString(bytes);
    }

    private static string ReadNullTerminatedUnicode(ReadOnlySpan<byte> data)
    {
        var length = 0;
        while (length + 1 < data.Length && (data[length] != 0 || data[length + 1] != 0))
        {
            length += 2;
        }

        return Encoding.Unicode.GetString(data[..length]);
    }

    private static string ReadNullTerminatedAnsi(ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? data : data[..end]);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? Expand(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Environment.ExpandEnvironmentVariables(value.Trim());
}
