using System.Buffers.Binary;
using System.Text;

namespace Keynova.Tests.Shared;

/// <summary>Writes minimal but spec-conformant [MS-SHLLINK] files for tests.</summary>
internal static class ShellLinkBuilder
{
    private static readonly byte[] Clsid = [0x01, 0x14, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46];

    public static byte[] Build(
        string? target = null,
        string? arguments = null,
        string? workingDirectory = null,
        string? description = null,
        string? iconLocation = null,
        int iconIndex = 0,
        string? relativePath = null,
        bool unicodeLinkInfo = true,
        bool unicodeStrings = true,
        string? environmentTarget = null,
        bool advertised = false,
        bool includeIdList = true)
    {
        var body = new List<byte>();
        uint flags = 0;
        if (includeIdList)
        {
            flags |= 0x1;
            body.AddRange(U16(4));
            body.AddRange([0, 0, 0, 0]); // empty item id list terminator plus padding
        }

        if (target is not null)
        {
            flags |= 0x2;
            body.AddRange(BuildLinkInfo(target, unicodeLinkInfo));
        }

        void AddString(uint flag, string? value)
        {
            if (value is null)
            {
                return;
            }

            flags |= flag;
            body.AddRange(U16((ushort)value.Length));
            body.AddRange(unicodeStrings ? Encoding.Unicode.GetBytes(value) : Encoding.Latin1.GetBytes(value));
        }

        AddString(0x4, description);
        AddString(0x8, relativePath);
        AddString(0x10, workingDirectory);
        AddString(0x20, arguments);
        AddString(0x40, iconLocation);
        if (unicodeStrings)
        {
            flags |= 0x80;
        }

        if (environmentTarget is not null)
        {
            flags |= 0x200;
            body.AddRange(TargetBlock(0xA0000001, environmentTarget));
        }

        if (advertised)
        {
            flags |= 0x1000;
            body.AddRange(TargetBlock(0xA0000006, "{90160000-008C-0000-0000-0000000FF1CE}"));
        }

        body.AddRange(U32(0)); // terminal block

        var header = new byte[0x4C];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x4C);
        Clsid.CopyTo(header, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x14), flags);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0x38), iconIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x3C), 1);
        return [.. header, .. body];
    }

    private static byte[] BuildLinkInfo(string target, bool unicode)
    {
        byte[] volumeId = [.. U32(0x11), .. U32(3), .. U32(0), .. U32(0x10), 0];
        var headerSize = unicode ? 0x24 : 0x1C;
        var ansiPath = Encoding.Latin1.GetBytes(target + "\0");
        byte[] ansiSuffix = [0];
        var volumeOffset = headerSize;
        var localBaseOffset = volumeOffset + volumeId.Length;
        var suffixOffset = localBaseOffset + ansiPath.Length;
        var unicodeBaseOffset = suffixOffset + ansiSuffix.Length;
        var unicodePath = Encoding.Unicode.GetBytes(target + "\0");
        var unicodeSuffixOffset = unicodeBaseOffset + unicodePath.Length;
        byte[] unicodeSuffix = [0, 0];

        var data = new List<byte>();
        data.AddRange(U32(0)); // size, patched below
        data.AddRange(U32((uint)headerSize));
        data.AddRange(U32(1)); // VolumeIDAndLocalBasePath
        data.AddRange(U32((uint)volumeOffset));
        data.AddRange(U32((uint)localBaseOffset));
        data.AddRange(U32(0));
        data.AddRange(U32((uint)suffixOffset));
        if (unicode)
        {
            data.AddRange(U32((uint)unicodeBaseOffset));
            data.AddRange(U32((uint)unicodeSuffixOffset));
        }

        data.AddRange(volumeId);
        data.AddRange(ansiPath);
        data.AddRange(ansiSuffix);
        if (unicode)
        {
            data.AddRange(unicodePath);
            data.AddRange(unicodeSuffix);
        }

        var bytes = data.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
        return bytes;
    }

    private static byte[] TargetBlock(uint signature, string value)
    {
        var block = new byte[0x314];
        BinaryPrimitives.WriteUInt32LittleEndian(block, 0x314);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), signature);
        Encoding.Latin1.GetBytes(value).CopyTo(block, 8);
        Encoding.Unicode.GetBytes(value).CopyTo(block, 8 + 260);
        return block;
    }

    private static byte[] U16(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }
}
