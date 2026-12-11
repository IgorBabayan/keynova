using System.Collections.Frozen;
using System.Globalization;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>An sRGB color with opacity (0–1).</summary>
public readonly record struct RgbaColor(byte R, byte G, byte B, double A = 1)
{
    public bool IsOpaque => A >= 1;

    /// <summary>"#FF8800", or "#FF880080" when not opaque.</summary>
    public string Hex => IsOpaque
        ? string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}")
        : string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}{AlphaByte:X2}");

    /// <summary>Always eight digits, for drawing the swatch.</summary>
    public string Hex8 => string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}{AlphaByte:X2}");

    /// <summary>"rgb(255, 136, 0)" or "rgba(255, 136, 0, 0.5)".</summary>
    public string Rgb => IsOpaque
        ? string.Create(CultureInfo.InvariantCulture, $"rgb({R}, {G}, {B})")
        : string.Create(CultureInfo.InvariantCulture, $"rgba({R}, {G}, {B}, {Alpha})");

    /// <summary>"hsl(32, 100%, 50%)" or "hsla(32, 100%, 50%, 0.5)", rounded to whole numbers.</summary>
    public string Hsl
    {
        get
        {
            var (h, s, l) = ToHsl();
            return IsOpaque
                ? string.Create(CultureInfo.InvariantCulture, $"hsl({Math.Round(h)}, {Math.Round(s * 100)}%, {Math.Round(l * 100)}%)")
                : string.Create(CultureInfo.InvariantCulture, $"hsla({Math.Round(h)}, {Math.Round(s * 100)}%, {Math.Round(l * 100)}%, {Alpha})");
        }
    }

    private byte AlphaByte => (byte)Math.Round(Math.Clamp(A, 0, 1) * 255);

    private string Alpha => Math.Round(A, 2).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Hue in degrees (0–360), saturation and lightness (0–1).</summary>
    public (double H, double S, double L) ToHsl()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        var d = max - min;
        if (d == 0)
        {
            return (0, 0, l);
        }

        var s = d / (1 - Math.Abs((2 * l) - 1));
        var h = max == r ? ((g - b) / d) % 6 : max == g ? ((b - r) / d) + 2 : ((r - g) / d) + 4;
        h *= 60;
        if (h < 0)
        {
            h += 360;
        }

        return (h, s, l);
    }

    public static RgbaColor FromHsl(double h, double s, double l, double a = 1)
    {
        h = ((h % 360) + 360) % 360;
        s = Math.Clamp(s, 0, 1);
        l = Math.Clamp(l, 0, 1);
        var c = (1 - Math.Abs((2 * l) - 1)) * s;
        var x = c * (1 - Math.Abs(((h / 60) % 2) - 1));
        var m = l - (c / 2);
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return new RgbaColor(Channel(r + m), Channel(g + m), Channel(b + m), Math.Clamp(a, 0, 1));
    }

    /// <summary>WCAG relative luminance (0 black – 1 white).</summary>
    public double Luminance
    {
        get
        {
            static double Linear(byte channel)
            {
                var c = channel / 255.0;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            return (0.2126 * Linear(R)) + (0.7152 * Linear(G)) + (0.0722 * Linear(B));
        }
    }

    /// <summary>WCAG contrast ratio between two opaque colors (1–21).</summary>
    public static double Contrast(RgbaColor a, RgbaColor b)
    {
        var (light, dark) = a.Luminance > b.Luminance ? (a.Luminance, b.Luminance) : (b.Luminance, a.Luminance);
        return (light + 0.05) / (dark + 0.05);
    }

    private static byte Channel(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
}

/// <summary>
/// Reads the color notations people type or paste: #RGB, #RGBA, #RRGGBB, #RRGGBBAA, rgb()/rgba() (commas or spaces,
/// numbers or percentages, "/ alpha"), hsl()/hsla() (degrees, "deg"/"turn", "/ alpha") and CSS color names.
/// </summary>
public static class ColorParser
{
    public static bool TryParse(ReadOnlySpan<char> text, out RgbaColor color)
    {
        color = default;
        text = text.Trim();
        if (text.Length is 0 or > 64)
        {
            return false;
        }

        if (text[0] == '#')
        {
            return TryHex(text[1..], out color);
        }

        if (text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
        {
            return TryFunction(text, out var values, out var alpha) && TryRgb(values, alpha, out color);
        }

        if (text.StartsWith("hsl", StringComparison.OrdinalIgnoreCase))
        {
            return TryFunction(text, out var values, out var alpha) && TryHsl(values, alpha, out color);
        }

        return CssColors.TryFind(text, out color);
    }

    private static bool TryHex(ReadOnlySpan<char> digits, out RgbaColor color)
    {
        color = default;
        foreach (var c in digits)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        static byte Short(char c) => (byte)(Convert.ToByte(c.ToString(), 16) * 17);
        static byte Pair(ReadOnlySpan<char> s) => byte.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        switch (digits.Length)
        {
            case 3:
                color = new RgbaColor(Short(digits[0]), Short(digits[1]), Short(digits[2]));
                return true;
            case 4:
                color = new RgbaColor(Short(digits[0]), Short(digits[1]), Short(digits[2]), Short(digits[3]) / 255.0);
                return true;
            case 6:
                color = new RgbaColor(Pair(digits[..2]), Pair(digits[2..4]), Pair(digits[4..6]));
                return true;
            case 8:
                color = new RgbaColor(Pair(digits[..2]), Pair(digits[2..4]), Pair(digits[4..6]), Pair(digits[6..8]) / 255.0);
                return true;
            default:
                return false;
        }
    }

    /// <summary>"name(a, b, c[, d])" or "name(a b c[ / d])": the three values and the alpha text, if any.</summary>
    private static bool TryFunction(ReadOnlySpan<char> text, out string[] values, out string? alpha)
    {
        values = [];
        alpha = null;
        var open = text.IndexOf('(');
        if (open < 0 || text[^1] != ')')
        {
            return false;
        }

        var name = text[..open].Trim();
        if (!(name.Equals("rgb", StringComparison.OrdinalIgnoreCase) || name.Equals("rgba", StringComparison.OrdinalIgnoreCase)
              || name.Equals("hsl", StringComparison.OrdinalIgnoreCase) || name.Equals("hsla", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var inside = text[(open + 1)..^1].ToString();
        var slash = inside.IndexOf('/');
        if (slash >= 0)
        {
            alpha = inside[(slash + 1)..].Trim();
            inside = inside[..slash];
        }

        var parts = inside.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 4 && alpha is null)
        {
            alpha = parts[3];
            parts = parts[..3];
        }

        values = parts;
        return parts.Length == 3;
    }

    private static bool TryRgb(string[] values, string? alphaText, out RgbaColor color)
    {
        color = default;
        Span<byte> channels = stackalloc byte[3];
        for (var i = 0; i < 3; i++)
        {
            if (!TryNumber(values[i], out var value, out var percent))
            {
                return false;
            }

            var scaled = percent ? value / 100 * 255 : value;
            if (scaled < 0 || scaled > 255)
            {
                return false;
            }

            channels[i] = (byte)Math.Round(scaled);
        }

        if (!TryAlpha(alphaText, out var alpha))
        {
            return false;
        }

        color = new RgbaColor(channels[0], channels[1], channels[2], alpha);
        return true;
    }

    private static bool TryHsl(string[] values, string? alphaText, out RgbaColor color)
    {
        color = default;
        var hueText = values[0].ToLowerInvariant();
        var turns = hueText.EndsWith("turn", StringComparison.Ordinal);
        hueText = turns ? hueText[..^4] : hueText.EndsWith("deg", StringComparison.Ordinal) ? hueText[..^3] : hueText;
        if (!double.TryParse(hueText, NumberStyles.Float, CultureInfo.InvariantCulture, out var hue)
            || !TryNumber(values[1], out var saturation, out _) || !TryNumber(values[2], out var lightness, out _)
            || saturation is < 0 or > 100 || lightness is < 0 or > 100 || !TryAlpha(alphaText, out var alpha))
        {
            return false;
        }

        color = RgbaColor.FromHsl(turns ? hue * 360 : hue, saturation / 100, lightness / 100, alpha);
        return true;
    }

    private static bool TryAlpha(string? text, out double alpha)
    {
        alpha = 1;
        if (text is null)
        {
            return true;
        }

        if (!TryNumber(text, out var value, out var percent))
        {
            return false;
        }

        alpha = percent ? value / 100 : value;
        return alpha is >= 0 and <= 1;
    }

    private static bool TryNumber(string text, out double value, out bool percent)
    {
        percent = text.EndsWith('%');
        return double.TryParse(percent ? text[..^1] : text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }
}

/// <summary>The 148 CSS named colors ("rebeccapurple", "tomato").</summary>
public static class CssColors
{
    private const string Table =
        "aliceblue f0f8ff antiquewhite faebd7 aqua 00ffff aquamarine 7fffd4 azure f0ffff beige f5f5dc bisque ffe4c4 black 000000 " +
        "blanchedalmond ffebcd blue 0000ff blueviolet 8a2be2 brown a52a2a burlywood deb887 cadetblue 5f9ea0 chartreuse 7fff00 " +
        "chocolate d2691e coral ff7f50 cornflowerblue 6495ed cornsilk fff8dc crimson dc143c cyan 00ffff darkblue 00008b " +
        "darkcyan 008b8b darkgoldenrod b8860b darkgray a9a9a9 darkgreen 006400 darkgrey a9a9a9 darkkhaki bdb76b darkmagenta 8b008b " +
        "darkolivegreen 556b2f darkorange ff8c00 darkorchid 9932cc darkred 8b0000 darksalmon e9967a darkseagreen 8fbc8f " +
        "darkslateblue 483d8b darkslategray 2f4f4f darkslategrey 2f4f4f darkturquoise 00ced1 darkviolet 9400d3 deeppink ff1493 " +
        "deepskyblue 00bfff dimgray 696969 dimgrey 696969 dodgerblue 1e90ff firebrick b22222 floralwhite fffaf0 forestgreen 228b22 " +
        "fuchsia ff00ff gainsboro dcdcdc ghostwhite f8f8ff gold ffd700 goldenrod daa520 gray 808080 green 008000 greenyellow adff2f " +
        "grey 808080 honeydew f0fff0 hotpink ff69b4 indianred cd5c5c indigo 4b0082 ivory fffff0 khaki f0e68c lavender e6e6fa " +
        "lavenderblush fff0f5 lawngreen 7cfc00 lemonchiffon fffacd lightblue add8e6 lightcoral f08080 lightcyan e0ffff " +
        "lightgoldenrodyellow fafad2 lightgray d3d3d3 lightgreen 90ee90 lightgrey d3d3d3 lightpink ffb6c1 lightsalmon ffa07a " +
        "lightseagreen 20b2aa lightskyblue 87cefa lightslategray 778899 lightslategrey 778899 lightsteelblue b0c4de lightyellow ffffe0 " +
        "lime 00ff00 limegreen 32cd32 linen faf0e6 magenta ff00ff maroon 800000 mediumaquamarine 66cdaa mediumblue 0000cd " +
        "mediumorchid ba55d3 mediumpurple 9370db mediumseagreen 3cb371 mediumslateblue 7b68ee mediumspringgreen 00fa9a " +
        "mediumturquoise 48d1cc mediumvioletred c71585 midnightblue 191970 mintcream f5fffa mistyrose ffe4e1 moccasin ffe4b5 " +
        "navajowhite ffdead navy 000080 oldlace fdf5e6 olive 808000 olivedrab 6b8e23 orange ffa500 orangered ff4500 orchid da70d6 " +
        "palegoldenrod eee8aa palegreen 98fb98 paleturquoise afeeee palevioletred db7093 papayawhip ffefd5 peachpuff ffdab9 " +
        "peru cd853f pink ffc0cb plum dda0dd powderblue b0e0e6 purple 800080 rebeccapurple 663399 red ff0000 rosybrown bc8f8f " +
        "royalblue 4169e1 saddlebrown 8b4513 salmon fa8072 sandybrown f4a460 seagreen 2e8b57 seashell fff5ee sienna a0522d " +
        "silver c0c0c0 skyblue 87ceeb slateblue 6a5acd slategray 708090 slategrey 708090 snow fffafa springgreen 00ff7f " +
        "steelblue 4682b4 tan d2b48c teal 008080 thistle d8bfd8 tomato ff6347 turquoise 40e0d0 violet ee82ee wheat f5deb3 " +
        "white ffffff whitesmoke f5f5f5 yellow ffff00 yellowgreen 9acd32";

    private static readonly FrozenDictionary<string, RgbaColor>.AlternateLookup<ReadOnlySpan<char>> Names = Build();

    public static int Count { get; private set; }

    public static bool TryFind(ReadOnlySpan<char> name, out RgbaColor color) => Names.TryGetValue(name.Trim(), out color);

    private static FrozenDictionary<string, RgbaColor>.AlternateLookup<ReadOnlySpan<char>> Build()
    {
        var parts = Table.Split(' ');
        var names = new Dictionary<string, RgbaColor>(parts.Length / 2, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            var hex = parts[i + 1];
            names[parts[i]] = new RgbaColor(
                byte.Parse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        Count = names.Count;
        return names.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();
    }
}

/// <summary>
/// "#ff8800", "rgb(255 136 0 / 50%)", "hsl(32, 100%, 50%)" or "color tomato" in the search box: the color with a swatch,
/// its notations to copy, and details with contrast. Other text is turned away before anything is allocated.
/// </summary>
public sealed class ColorProvider(IClipboardService clipboard) : IInlineResultProvider
{
    public const string ProviderId = "keynova.colors";
    private const string NamePrefix = "color ";

    private static readonly RgbaColor White = new(255, 255, 255);
    private static readonly RgbaColor Black = new(0, 0, 0);

    public string Id => ProviderId;

    public string Title => "Colors";

    public string Description => "Type a color, like #ff8800, rgb(255 136 0), hsl(32, 100%, 50%) or “color tomato”, to see and copy it";

    public string IconKey => "palette";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        var text = query.AsSpan().Trim();
        if (text.IsEmpty)
        {
            return [];
        }

        // A name only after "color ", so searching for "red" or "tan" isn't taken over.
        var looksLikeColor = text[0] == '#'
                             || text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase)
                             || text.StartsWith("hsl", StringComparison.OrdinalIgnoreCase)
                             || text.StartsWith(NamePrefix, StringComparison.OrdinalIgnoreCase);
        if (!looksLikeColor)
        {
            return [];
        }

        var notation = text.StartsWith(NamePrefix, StringComparison.OrdinalIgnoreCase) ? text[NamePrefix.Length..] : text;
        return ColorParser.TryParse(notation, out var color) ? [Row(color)] : [];
    }

    /// <summary>"7.4:1 · passes AAA" — WCAG 2 levels for normal text.</summary>
    public static string ContrastText(double ratio)
    {
        var level = ratio >= 7 ? "passes AAA" : ratio >= 4.5 ? "passes AA" : ratio >= 3 ? "AA for large text only" : "fails";
        return string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(ratio * 100) / 100:0.##}:1 · {level}");
    }

    // Separate from GetResults: the actions' closure would otherwise be allocated on every keystroke.
    private InlineResult Row(RgbaColor color)
    {
        var hex = color.Hex;
        var rgb = color.Rgb;
        var hsl = color.Hsl;
        IReadOnlyList<ItemAction> actions =
        [
            new ItemAction("copy-hex", "Copy HEX", "copy", ct => Results.CopyAsync(clipboard, hex, ct)),
            new ItemAction("copy-rgb", "Copy RGB", "copy", ct => Results.CopyAsync(clipboard, rgb, ct)),
            new ItemAction("copy-hsl", "Copy HSL", "copy", ct => Results.CopyAsync(clipboard, hsl, ct)),
        ];

        return new InlineResult(new ListItem
        {
            Id = "color",
            Title = hex,
            Subtitle = $"{rgb} · {hsl}",
            IconKey = IconKey,
            Swatch = color.Hex8,
            Accessory = "Color",
            Actions = actions,
            Detail = new DetailView
            {
                Title = hex,
                Text = $"HEX  {hex}\nRGB  {rgb}\nHSL  {hsl}",
                Monospace = true,
                Metadata =
                [
                    new DetailMetadata("Contrast on white", ContrastText(RgbaColor.Contrast(Over(color, White), White))),
                    new DetailMetadata("Contrast on black", ContrastText(RgbaColor.Contrast(Over(color, Black), Black))),
                    new DetailMetadata("Opacity", color.IsOpaque ? "100%" : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(color.A * 100)}%")),
                ],
                Actions = actions,
            },
        }, InlinePlacement.Top);
    }

    /// <summary>The color as it looks over <paramref name="background"/>: a see-through color is rated on what shows through.</summary>
    public static RgbaColor Over(RgbaColor color, RgbaColor background) => color.IsOpaque
        ? color
        : new RgbaColor(
            (byte)Math.Round((color.R * color.A) + (background.R * (1 - color.A))),
            (byte)Math.Round((color.G * color.A) + (background.G * (1 - color.A))),
            (byte)Math.Round((color.B * color.A) + (background.B * (1 - color.A))));
}
