using System.Buffers.Binary;
using System.Globalization;
using System.Security;
using System.Text;
using System.Xml;

namespace Keynova.Platform.MacOS.Bundles;

/// <summary>
/// Reads Apple property lists (XML and binary "bplist00") into plain .NET values:
/// dictionaries become <see cref="IReadOnlyDictionary{TKey,TValue}"/>, arrays <see cref="IReadOnlyList{T}"/>,
/// and scalars string, long, double, bool, byte[] or DateTime. Writes simple XML plists.
/// </summary>
public static class PropertyList
{
    /// <summary>Plists inside app bundles are small; anything larger is not an Info.plist worth reading.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    public static object? Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is 0 or > MaxBytes)
            {
                return null;
            }

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return Parse(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Parses either format; returns null for anything malformed rather than throwing.</summary>
    public static object? Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            return data.StartsWith("bplist00"u8) ? new BinaryReader(data.ToArray()).Read() : ParseXml(data);
        }
        catch (Exception ex) when (ex is FormatException or XmlException or OverflowException or IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public static string? GetString(this IReadOnlyDictionary<string, object?> dictionary, string key) =>
        dictionary.TryGetValue(key, out var value) && value is string { Length: > 0 } text ? text : null;

    public static bool GetBool(this IReadOnlyDictionary<string, object?> dictionary, string key) =>
        dictionary.TryGetValue(key, out var value) && value switch
        {
            bool b => b,
            long n => n != 0,
            string s => s.Equals("YES", StringComparison.OrdinalIgnoreCase) || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
            _ => false,
        };

    /// <summary>Writes an XML plist for dictionaries, arrays, strings, bools and integers.</summary>
    public static string ToXml(IReadOnlyDictionary<string, object?> root)
    {
        var builder = new StringBuilder();
        builder.Append("""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">

            """);
        Write(builder, root, 0);
        builder.Append("</plist>\n");
        return builder.ToString();
    }

    private static void Write(StringBuilder builder, object? value, int depth)
    {
        var indent = new string('\t', depth);
        switch (value)
        {
            case IReadOnlyDictionary<string, object?> dictionary:
                builder.Append(indent).Append("<dict>\n");
                foreach (var (key, item) in dictionary)
                {
                    builder.Append(indent).Append("\t<key>").Append(SecurityElement.Escape(key)).Append("</key>\n");
                    Write(builder, item, depth + 1);
                }

                builder.Append(indent).Append("</dict>\n");
                break;
            case IEnumerable<object?> list when value is not string:
                builder.Append(indent).Append("<array>\n");
                foreach (var item in list)
                {
                    Write(builder, item, depth + 1);
                }

                builder.Append(indent).Append("</array>\n");
                break;
            case bool b:
                builder.Append(indent).Append(b ? "<true/>\n" : "<false/>\n");
                break;
            case long or int:
                builder.Append(indent).Append("<integer>").Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append("</integer>\n");
                break;
            default:
                builder.Append(indent).Append("<string>").Append(SecurityElement.Escape(value?.ToString() ?? string.Empty)).Append("</string>\n");
                break;
        }
    }

    private static object? ParseXml(ReadOnlySpan<byte> data)
    {
        var settings = new XmlReaderSettings
        {
            // Info.plist files carry a DOCTYPE; never resolve it (no network, no entity expansion).
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            MaxCharactersInDocument = MaxBytes,
        };
        using var reader = XmlReader.Create(new MemoryStream(data.ToArray()), settings);
        reader.MoveToContent();
        if (reader.Name != "plist")
        {
            return null;
        }

        if (reader.IsEmptyElement || !reader.Read())
        {
            return null;
        }

        reader.MoveToContent();
        return ReadValue(reader, 0);
    }

    /// <summary>Reads the element the reader is on and leaves it on the next sibling.</summary>
    private static object? ReadValue(XmlReader reader, int depth)
    {
        if (depth > 64)
        {
            throw new FormatException("Property list nests too deeply.");
        }

        var name = reader.Name;
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return name switch
            {
                "true" => true,
                "false" => false,
                "string" => string.Empty,
                "dict" => new Dictionary<string, object?>(StringComparer.Ordinal),
                "array" => Array.Empty<object?>(),
                "data" => Array.Empty<byte>(),
                _ => null,
            };
        }

        switch (name)
        {
            case "dict":
            {
                var result = new Dictionary<string, object?>(StringComparer.Ordinal);
                reader.Read();
                while (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.Name != "key")
                    {
                        throw new FormatException("Expected a key.");
                    }

                    var key = reader.ReadElementContentAsString();
                    reader.MoveToContent();
                    result[key] = ReadValue(reader, depth + 1);
                }

                reader.ReadEndElement();
                return result;
            }

            case "array":
            {
                var result = new List<object?>();
                reader.Read();
                while (reader.NodeType == XmlNodeType.Element)
                {
                    result.Add(ReadValue(reader, depth + 1));
                }

                reader.ReadEndElement();
                return result;
            }

            case "string":
                return reader.ReadElementContentAsString();
            case "integer":
                return long.Parse(reader.ReadElementContentAsString().Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            case "real":
                return double.Parse(reader.ReadElementContentAsString().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
            case "data":
                return Convert.FromBase64String(string.Concat(reader.ReadElementContentAsString().Where(c => !char.IsWhiteSpace(c))));
            case "date":
                return DateTime.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            default:
                reader.Skip();
                return null;
        }
    }

    /// <summary>The binary format: objects in a table, referenced by index from the trailer.</summary>
    private sealed class BinaryReader(byte[] data)
    {
        private int _offsetSize;
        private int _refSize;
        private long[] _offsets = [];

        public object? Read()
        {
            if (data.Length < 8 + 32)
            {
                throw new FormatException("Truncated binary plist.");
            }

            var trailer = data.AsSpan(data.Length - 32);
            _offsetSize = trailer[6];
            _refSize = trailer[7];
            var count = BinaryPrimitives.ReadInt64BigEndian(trailer[8..]);
            var top = BinaryPrimitives.ReadInt64BigEndian(trailer[16..]);
            var tableOffset = BinaryPrimitives.ReadInt64BigEndian(trailer[24..]);
            if (_offsetSize is < 1 or > 8 || _refSize is < 1 or > 8 || count <= 0 || count > data.Length || top >= count
                || tableOffset < 8 || tableOffset + (count * _offsetSize) > data.Length - 32)
            {
                throw new FormatException("Bad binary plist trailer.");
            }

            _offsets = new long[count];
            for (var i = 0; i < count; i++)
            {
                _offsets[i] = ReadUInt(checked((int)tableOffset + (i * _offsetSize)), _offsetSize);
            }

            return ReadObject(top, 0);
        }

        private long ReadUInt(int position, int size)
        {
            long value = 0;
            for (var i = 0; i < size; i++)
            {
                value = (value << 8) | data[position + i];
            }

            return value;
        }

        private object? ReadObject(long index, int depth)
        {
            if (depth > 64 || index < 0 || index >= _offsets.Length)
            {
                throw new FormatException("Bad object reference.");
            }

            var position = checked((int)_offsets[index]);
            var marker = data[position];
            var type = marker >> 4;
            var info = marker & 0xf;
            switch (type)
            {
                case 0x0:
                    return info switch { 0x8 => false, 0x9 => true, _ => null };
                case 0x1:
                {
                    var size = 1 << info;
                    // 1, 2 and 4-byte integers are unsigned; 8 bytes is signed.
                    return size switch
                    {
                        1 => (long)data[position + 1],
                        2 => (long)BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position + 1)),
                        4 => (long)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 1)),
                        8 => BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(position + 1)),
                        16 => BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(position + 9)),
                        _ => throw new FormatException("Bad integer size."),
                    };
                }

                case 0x2:
                    return info switch
                    {
                        2 => (double)BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(position + 1)),
                        3 => BinaryPrimitives.ReadDoubleBigEndian(data.AsSpan(position + 1)),
                        _ => throw new FormatException("Bad real size."),
                    };
                case 0x3:
                    return new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(BinaryPrimitives.ReadDoubleBigEndian(data.AsSpan(position + 1)));
                case 0x4:
                {
                    var (length, start) = Length(position, info);
                    return data.AsSpan(start, checked((int)length)).ToArray();
                }

                case 0x5:
                {
                    var (length, start) = Length(position, info);
                    return Encoding.ASCII.GetString(data, start, checked((int)length));
                }

                case 0x6:
                {
                    var (length, start) = Length(position, info);
                    return Encoding.BigEndianUnicode.GetString(data, start, checked((int)length * 2));
                }

                case 0x8:
                    return ReadUInt(position + 1, info + 1).ToString(CultureInfo.InvariantCulture);
                case 0xA:
                case 0xC:
                {
                    var (length, start) = Length(position, info);
                    var items = new object?[length];
                    for (var i = 0; i < length; i++)
                    {
                        items[i] = ReadObject(ReadUInt(start + (i * _refSize), _refSize), depth + 1);
                    }

                    return items;
                }

                case 0xD:
                {
                    var (length, start) = Length(position, info);
                    var result = new Dictionary<string, object?>(checked((int)length), StringComparer.Ordinal);
                    for (var i = 0; i < length; i++)
                    {
                        if (ReadObject(ReadUInt(start + (i * _refSize), _refSize), depth + 1) is string key)
                        {
                            result[key] = ReadObject(ReadUInt(checked(start + (int)((length + i) * _refSize)), _refSize), depth + 1);
                        }
                    }

                    return result;
                }

                default:
                    throw new FormatException($"Unsupported plist object type 0x{type:x}.");
            }
        }

        /// <summary>Lengths of 15 or more follow the marker as an integer object.</summary>
        private (long Length, int Start) Length(int position, int info)
        {
            if (info != 0xf)
            {
                return (info, position + 1);
            }

            var marker = data[position + 1];
            if (marker >> 4 != 0x1)
            {
                throw new FormatException("Bad length.");
            }

            var size = 1 << (marker & 0xf);
            var length = ReadUInt(position + 2, size);
            if (length < 0 || length > data.Length)
            {
                throw new FormatException("Bad length.");
            }

            return (length, position + 2 + size);
        }
    }
}

/// <summary>
/// Reads localized ".strings" files (InfoPlist.strings): "key" = "value"; pairs in UTF-8 or UTF-16,
/// or the same content as a binary plist.
/// </summary>
public static class StringsFile
{
    public static IReadOnlyDictionary<string, string> Load(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > PropertyList.MaxBytes)
            {
                return Empty;
            }

            return Parse(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    public static IReadOnlyDictionary<string, string> Parse(byte[] data)
    {
        if (data.AsSpan().StartsWith("bplist00"u8) || data.AsSpan().TrimStart((byte)' ').StartsWith("<?xml"u8))
        {
            return PropertyList.Parse(data) is IReadOnlyDictionary<string, object?> plist
                ? plist.Where(p => p.Value is string).ToDictionary(p => p.Key, p => (string)p.Value!, StringComparer.Ordinal)
                : Empty;
        }

        var text = Decode(data);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 0;
        while (true)
        {
            if (Token(text, ref i) is not { } key)
            {
                break;
            }

            SkipSpace(text, ref i);
            if (i >= text.Length || text[i] != '=')
            {
                // "key"; on its own means key = key.
                if (i < text.Length && text[i] == ';')
                {
                    result[key] = key;
                    i++;
                    continue;
                }

                break;
            }

            i++;
            if (Token(text, ref i) is not { } value)
            {
                break;
            }

            result[key] = value;
            SkipSpace(text, ref i);
            if (i < text.Length && text[i] == ';')
            {
                i++;
            }
        }

        return result;
    }

    private static string Decode(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        }

        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        }

        var offset = data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        return Encoding.UTF8.GetString(data, offset, data.Length - offset);
    }

    private static void SkipSpace(string text, ref int i)
    {
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
            }
            else if (text.AsSpan(i).StartsWith("//"))
            {
                var end = text.IndexOf('\n', i);
                i = end < 0 ? text.Length : end + 1;
            }
            else if (text.AsSpan(i).StartsWith("/*"))
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
            }
            else
            {
                return;
            }
        }
    }

    /// <summary>A quoted string (with \n, \t, \", \\ and \Uxxxx escapes) or a bare word.</summary>
    private static string? Token(string text, ref int i)
    {
        SkipSpace(text, ref i);
        if (i >= text.Length)
        {
            return null;
        }

        if (text[i] != '"')
        {
            var start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.' or '-' or '$' or ':' or '/'))
            {
                i++;
            }

            return i > start ? text[start..i] : null;
        }

        var builder = new StringBuilder();
        i++;
        while (i < text.Length && text[i] != '"')
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i++;
                switch (text[i])
                {
                    case 'n': builder.Append('\n'); break;
                    case 't': builder.Append('\t'); break;
                    case 'r': builder.Append('\r'); break;
                    case 'U' or 'u' when i + 4 < text.Length && int.TryParse(text.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code):
                        builder.Append((char)code);
                        i += 4;
                        break;
                    default: builder.Append(text[i]); break;
                }
            }
            else
            {
                builder.Append(text[i]);
            }

            i++;
        }

        if (i >= text.Length)
        {
            return null;
        }

        i++;
        return builder.ToString();
    }
}
