using System.Text;

namespace Keynova.Domain.Text;

/// <summary>Spells numbers in English: "387" is "Three Hundred Eighty-Seven", "-1.05" is "Minus One Point Zero Five".</summary>
public static class NumberWords
{
    /// <summary>Longest text <see cref="Shorten"/> leaves alone; it fits under the calculator's answer.</summary>
    public const int MaxShownLength = 41;

    private static readonly string[] Small =
    [
        "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve",
        "Thirteen", "Fourteen", "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen",
    ];

    private static readonly string[] Tens = ["", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"];

    private static readonly (long Value, string Name)[] Scales =
    [
        (1_000_000_000_000_000, "Quadrillion"),
        (1_000_000_000_000, "Trillion"),
        (1_000_000_000, "Billion"),
        (1_000_000, "Million"),
        (1_000, "Thousand"),
    ];

    /// <summary>
    /// Spells a plain number: digits with an optional leading '-' and an optional '.' followed by decimals, which are
    /// read one by one. Null for anything else, such as scientific notation.
    /// </summary>
    public static string? Spell(ReadOnlySpan<char> number)
    {
        var negative = number.StartsWith("-");
        if (negative)
        {
            number = number[1..];
        }

        var point = number.IndexOf('.');
        var whole = point < 0 ? number : number[..point];
        var decimals = point < 0 ? [] : number[(point + 1)..];
        if (whole.Length is 0 or > 18 || !AllDigits(whole) || !AllDigits(decimals) || (point >= 0 && decimals.IsEmpty))
        {
            return null;
        }

        var words = new StringBuilder(64);
        if (negative)
        {
            words.Append("Minus ");
        }

        AppendWhole(words, long.Parse(whole, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture));
        if (!decimals.IsEmpty)
        {
            words.Append(" Point");
            foreach (var digit in decimals)
            {
                words.Append(' ').Append(Small[digit - '0']);
            }
        }

        return words.ToString();
    }

    /// <summary>Cuts whole words from the middle of long text, so both the size of the number and its last digits stay readable.</summary>
    public static string Shorten(string words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (words.Length <= MaxShownLength)
        {
            return words;
        }

        const int Half = (MaxShownLength - 1) / 2;
        // The space just past each half counts, so a word that fits exactly is kept. Words are far shorter than a half.
        var headEnd = words.LastIndexOf(' ', Half);
        var tailStart = words.IndexOf(' ', words.Length - Half - 1) + 1;
        return string.Concat(words.AsSpan(0, headEnd), "…", words.AsSpan(tailStart));
    }

    private static void AppendWhole(StringBuilder words, long value)
    {
        if (value == 0)
        {
            words.Append(Small[0]);
            return;
        }

        var first = true;
        foreach (var (scale, name) in Scales)
        {
            if (value >= scale)
            {
                Separate();
                AppendBelowThousand(words, (int)(value / scale));
                words.Append(' ').Append(name);
                value %= scale;
            }
        }

        if (value > 0)
        {
            Separate();
            AppendBelowThousand(words, (int)value);
        }

        void Separate()
        {
            if (!first)
            {
                words.Append(' ');
            }

            first = false;
        }
    }

    private static void AppendBelowThousand(StringBuilder words, int value)
    {
        if (value >= 100)
        {
            words.Append(Small[value / 100]).Append(" Hundred");
            value %= 100;
            if (value == 0)
            {
                return;
            }

            words.Append(' ');
        }

        if (value < 20)
        {
            words.Append(Small[value]);
            return;
        }

        words.Append(Tens[value / 10]);
        if (value % 10 > 0)
        {
            words.Append('-').Append(Small[value % 10]);
        }
    }

    private static bool AllDigits(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
