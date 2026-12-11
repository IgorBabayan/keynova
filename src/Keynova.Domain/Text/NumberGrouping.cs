using System.Globalization;

namespace Keynova.Domain.Text;

/// <summary>
/// Groups the digits of numbers typed or pasted into the search box ("1234567" becomes "1 234 567") while the
/// text is purely arithmetic, so names such as "7zip" or "Windows 11" are never touched. Grouping uses the
/// culture's separator when it is a space or an apostrophe; cultures that group with '.' or ',' get a thin space
/// instead, because a comma or a dot in a calculation is read as the decimal point.
/// </summary>
public static class NumberGrouping
{
    /// <summary>Longer text is left alone; it matches the calculator's limit.</summary>
    public const int MaxLength = 256;

    /// <summary>Thin space: the SI digit-group separator, used when the culture's separator is '.' or ','.</summary>
    public const char ThinSpace = '\u2009';

    private const char NoBreakSpace = '\u00A0';

    /// <summary>Characters that only separate digit groups and never change a number's value.</summary>
    public static bool IsGroupSeparator(char c) => c is NoBreakSpace or '\u202F' or ThinSpace or '\'' or '\u2019';

    /// <summary>The separator inserted between digit groups for <paramref name="format"/>; '\0' when it doesn't group.</summary>
    public static char SeparatorFor(NumberFormatInfo format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var separator = format.NumberGroupSeparator;
        if (separator.Length == 0 || format.NumberGroupSizes is not [> 0, ..])
        {
            return '\0';
        }

        if (separator.Length == 1 && IsGroupSeparator(separator[0]))
        {
            return separator[0];
        }

        // A plain space would split the number for the calculator; the no-break space looks the same.
        return separator == " " ? NoBreakSpace : ThinSpace;
    }

    /// <summary>
    /// Regroups every whole-number part in <paramref name="text"/>. Fractions (digits after '.' or ',') are left
    /// as typed. False, with <paramref name="result"/> equal to <paramref name="text"/>, when nothing changes or the
    /// text isn't arithmetic.
    /// </summary>
    /// <param name="caret">Caret position in <paramref name="text"/>; mapped to <paramref name="resultCaret"/>.</param>
    public static bool TryGroup(string text, int caret, NumberFormatInfo format, out string result, out int resultCaret)
    {
        ArgumentNullException.ThrowIfNull(text);
        result = text;
        resultCaret = caret;
        var separator = SeparatorFor(format);
        var firstSize = format.NumberGroupSizes is [var size, ..] ? size : 0;
        if (separator == '\0' || text.Length <= firstSize || text.Length > MaxLength || !IsArithmetic(text, firstSize))
        {
            return false;
        }

        caret = Math.Clamp(caret, 0, text.Length);

        // Drop the old separators, remembering how many kept characters precede the caret.
        Span<char> plain = stackalloc char[text.Length];
        var length = 0;
        var keptBeforeCaret = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (IsGroupSeparator(text[i]))
            {
                continue;
            }

            if (i < caret)
            {
                keptBeforeCaret++;
            }

            plain[length++] = text[i];
        }

        Span<char> output = stackalloc char[length * 2];
        var written = 0;
        var newCaret = keptBeforeCaret == 0 ? 0 : -1;
        var sizes = format.NumberGroupSizes;
        for (var i = 0; i < length;)
        {
            if (!char.IsAsciiDigit(plain[i]))
            {
                output[written++] = plain[i++];
                if (i == keptBeforeCaret)
                {
                    newCaret = written;
                }

                continue;
            }

            var start = i;
            while (i < length && char.IsAsciiDigit(plain[i]))
            {
                i++;
            }

            var isFraction = start > 0 && plain[start - 1] is '.' or ',';
            var digits = i - start;
            for (var d = 0; d < digits; d++)
            {
                if (!isFraction && d > 0 && StartsGroup(digits - d, sizes))
                {
                    output[written++] = separator;
                }

                output[written++] = plain[start + d];
                if (start + d + 1 == keptBeforeCaret)
                {
                    newCaret = written;
                }
            }
        }

        var grouped = output[..written];
        if (grouped.SequenceEqual(text))
        {
            return false;
        }

        result = new string(grouped);
        resultCaret = newCaret < 0 ? written : newCaret;
        return true;
    }

    /// <summary>
    /// Only digits, separators, spaces and arithmetic symbols, with a whole number long enough to group. Checked
    /// before any work so typing a name costs a single scan that usually stops at its first letter.
    /// </summary>
    private static bool IsArithmetic(string text, int firstSize)
    {
        var run = 0;
        var longest = 0;
        var afterDecimal = false;
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c))
            {
                if (!afterDecimal && ++run > longest)
                {
                    longest = run;
                }

                continue;
            }

            if (IsGroupSeparator(c))
            {
                // Part of the number around it.
                continue;
            }

            if (c is not ('.' or ',' or ' ' or '+' or '-' or '−' or '*' or '×' or '·' or '/' or '÷' or '^' or '%' or '(' or ')' or 'x' or 'X'))
            {
                return false;
            }

            afterDecimal = c is '.' or ',';
            run = 0;
        }

        return longest > firstSize;
    }

    /// <summary>True when a separator goes before the digit that has <paramref name="remaining"/> digits from it to the end.</summary>
    private static bool StartsGroup(int remaining, int[] sizes)
    {
        var position = 0;
        for (var i = 0; ; i++)
        {
            var size = sizes[Math.Min(i, sizes.Length - 1)];
            if (size <= 0)
            {
                // A trailing 0 means the rest isn't grouped (as in .NET's NumberGroupSizes).
                return false;
            }

            position += size;
            if (position == remaining)
            {
                return true;
            }

            if (position > remaining)
            {
                return false;
            }
        }
    }
}
