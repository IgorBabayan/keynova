using System.Globalization;
using Keynova.Domain.Text;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>
/// Evaluates arithmetic typed into the search box. Supports + - * / ^ (also × ÷ and "x" between numbers),
/// parentheses, implicit multiplication ("2(3+4)", "2pi"), percentages ("20% of 50", "80 + 15%"),
/// functions (sqrt, abs, round, floor, ceil, sin, cos, tan, asin, acos, atan, ln, log, log2, exp) and the
/// constants pi, e and tau. A comma works as the decimal point too, and digit groups may be separated the way the
/// search box groups them ("1 000 000"; see <see cref="NumberGrouping"/>).
/// </summary>
public static class ExpressionEvaluator
{
    public const int MaxLength = 256;

    private static readonly Dictionary<string, Func<double, double>> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sqrt"] = Math.Sqrt,
        ["abs"] = Math.Abs,
        ["round"] = Math.Round,
        ["floor"] = Math.Floor,
        ["ceil"] = Math.Ceiling,
        ["sin"] = Math.Sin,
        ["cos"] = Math.Cos,
        ["tan"] = Math.Tan,
        ["asin"] = Math.Asin,
        ["acos"] = Math.Acos,
        ["atan"] = Math.Atan,
        ["ln"] = Math.Log,
        ["log"] = Math.Log10,
        ["log2"] = Math.Log2,
        ["exp"] = Math.Exp,
    };

    private static readonly Dictionary<string, double> Constants = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pi"] = Math.PI,
        ["π"] = Math.PI,
        ["e"] = Math.E,
        ["tau"] = Math.Tau,
    };

    /// <summary>
    /// Evaluates <paramref name="text"/> when it is a calculation (not just a number). False for anything
    /// else, including results that aren't finite (division by zero).
    /// </summary>
    public static bool TryEvaluate(string? text, out double value) => TryEvaluate(text, requireCalculation: true, out value);

    /// <summary>Like <see cref="TryEvaluate(string?, out double)"/>, but a plain number ("42", "1 000,5") counts too.</summary>
    public static bool TryEvaluateAmount(string? text, out double value) => TryEvaluate(text, requireCalculation: false, out value);

    private static bool TryEvaluate(string? text, bool requireCalculation, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength)
        {
            return false;
        }

        try
        {
            var parser = new Parser(text);
            var result = parser.ParseExpression();
            if (!parser.AtEnd || (requireCalculation && !parser.IsCalculation))
            {
                return false;
            }

            value = result.Value;
            return double.IsFinite(value);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Up to 10 decimals without trailing zeros, with the current culture's separators and digit grouping:
    /// 0.1 + 0.2 shows as 0.3 and 1000 * 1000 as 1,000,000 (1.000.000 in German, and so on).
    /// </summary>
    public static string Format(double value) => Format(value, NumberFormatInfo.CurrentInfo);

    /// <param name="format">Supplies the decimal and group separators.</param>
    /// <param name="grouped">False leaves out group separators, e.g. for copying the answer somewhere else.</param>
    public static string Format(double value, NumberFormatInfo format, bool grouped = true)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (value == 0)
        {
            return "0";
        }

        var magnitude = Math.Abs(value);
        if (magnitude >= 1e15 || magnitude < 1e-10)
        {
            return value.ToString("0.##########E+0", format);
        }

        return Math.Round(value, 10).ToString(grouped ? "#,0.##########" : "0.##########", format);
    }

    /// <summary>
    /// What kind of calculation a valid expression is, for the label under it: the function's name when one function
    /// is all there is ("sqrt(69*420)"), "Percentage" when a percent sign is involved, otherwise "Equation".
    /// </summary>
    public static string Describe(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var text = expression.AsSpan().Trim();
        var open = text.IndexOf('(');
        if (open > 0 && ClosesAtEnd(text[open..]) && FunctionName(text[..open].TrimEnd()) is { } name)
        {
            return name;
        }

        return text.Contains('%') ? "Percentage" : "Equation";
    }

    /// <summary>True when the parenthesis <paramref name="text"/> starts with is closed by its last character.</summary>
    private static bool ClosesAtEnd(ReadOnlySpan<char> text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            depth += text[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                return i == text.Length - 1;
            }
        }

        return false;
    }

    private static string? FunctionName(ReadOnlySpan<char> function)
    {
        Span<char> lower = stackalloc char[8];
        if (function.Length > lower.Length)
        {
            return null;
        }

        return lower[..function.ToLowerInvariant(lower)] switch
        {
            "sqrt" => "Square Root",
            "abs" => "Absolute Value",
            "round" => "Rounded",
            "floor" => "Rounded Down",
            "ceil" => "Rounded Up",
            "sin" => "Sine",
            "cos" => "Cosine",
            "tan" => "Tangent",
            "asin" => "Arcsine",
            "acos" => "Arccosine",
            "atan" => "Arctangent",
            "ln" => "Natural Logarithm",
            "log" => "Logarithm",
            "log2" => "Binary Logarithm",
            "exp" => "Exponential",
            _ => null,
        };
    }

    private readonly record struct Operand(double Value, bool IsPercent = false);

    private sealed class Parser(string text)
    {
        private int _position;
        private int _depth;

        /// <summary>True once an operator, function or constant was used: "42" alone is not a calculation.</summary>
        public bool IsCalculation { get; private set; }

        public bool AtEnd
        {
            get
            {
                SkipSpaces();
                return _position >= text.Length;
            }
        }

        public Operand ParseExpression()
        {
            if (++_depth > 64)
            {
                throw new FormatException("Too deeply nested.");
            }

            var left = ParseTerm();
            while (true)
            {
                SkipSpaces();
                var op = Peek();
                if (op is not ('+' or '-' or '−'))
                {
                    break;
                }

                _position++;
                IsCalculation = true;
                var right = ParseTerm();

                // "80 + 15%" adds fifteen percent of 80, as on a desk calculator.
                var amount = right.IsPercent ? left.Value * right.Value : right.Value;
                left = new Operand(op == '+' ? left.Value + amount : left.Value - amount);
            }

            _depth--;
            return left;
        }

        private Operand ParseTerm()
        {
            var left = ParseUnary();
            while (true)
            {
                SkipSpaces();
                var c = Peek();
                if (c is '*' or '×' or '·' or '/' or '÷')
                {
                    _position++;
                    IsCalculation = true;
                    var right = ParseUnary();
                    left = new Operand(c is '/' or '÷' ? left.Value / right.Value : left.Value * right.Value);
                }
                else if (c is 'x' or 'X' && !IsLetter(PeekAt(1)))
                {
                    _position++;
                    IsCalculation = true;
                    left = new Operand(left.Value * ParseUnary().Value);
                }
                else if (left.IsPercent && MatchWord("of"))
                {
                    // "20% of 50"
                    left = new Operand(left.Value * ParseUnary().Value);
                }
                else if (c == '(' || IsLetter(c) || c == 'π')
                {
                    // Implicit multiplication: 2(3 + 4), 2pi.
                    IsCalculation = true;
                    left = new Operand(left.Value * ParseUnary().Value);
                }
                else
                {
                    return left;
                }
            }
        }

        private Operand ParseUnary()
        {
            SkipSpaces();
            var c = Peek();
            if (c is '-' or '−')
            {
                _position++;
                var operand = ParseUnary();
                return operand with { Value = -operand.Value };
            }

            if (c == '+')
            {
                _position++;
                return ParseUnary();
            }

            return ParsePower();
        }

        private Operand ParsePower()
        {
            var value = ParsePostfix();
            SkipSpaces();
            if (Peek() is '^')
            {
                _position++;
                IsCalculation = true;

                // Right-associative, and binds tighter than unary minus on the left: -2^2 = -4.
                var exponent = ParseUnary();
                return new Operand(Math.Pow(value.Value, exponent.Value));
            }

            return value;
        }

        private Operand ParsePostfix()
        {
            var value = ParsePrimary();
            SkipSpaces();
            if (Peek() == '%')
            {
                _position++;
                IsCalculation = true;
                return new Operand(value / 100, IsPercent: true);
            }

            return new Operand(value);
        }

        private double ParsePrimary()
        {
            SkipSpaces();
            var c = Peek();
            if (c == '(')
            {
                _position++;
                var inner = ParseExpression();
                SkipSpaces();
                if (Peek() != ')')
                {
                    throw new FormatException("Missing closing parenthesis.");
                }

                _position++;
                return inner.Value;
            }

            if (char.IsAsciiDigit(c) || ((c is '.' or ',') && char.IsAsciiDigit(PeekAt(1))))
            {
                return ParseNumber();
            }

            if (IsLetter(c) || c == 'π')
            {
                var start = _position;
                while (_position < text.Length && (IsLetter(text[_position]) || char.IsAsciiDigit(text[_position]) || text[_position] == 'π'))
                {
                    _position++;
                }

                var name = text[start.._position];
                if (Constants.TryGetValue(name, out var constant))
                {
                    IsCalculation = true;
                    return constant;
                }

                if (Functions.TryGetValue(name, out var function))
                {
                    SkipSpaces();
                    if (Peek() != '(')
                    {
                        throw new FormatException("Functions need parentheses.");
                    }

                    IsCalculation = true;
                    return function(ParsePrimary());
                }

                throw new FormatException($"Unknown name '{name}'.");
            }

            throw new FormatException("Expected a number.");
        }

        private double ParseNumber()
        {
            var start = _position;
            var separators = 0;
            var grouped = false;
            while (_position < text.Length)
            {
                var c = text[_position];
                if (c is '.' or ',')
                {
                    if (++separators > 1)
                    {
                        throw new FormatException("A number has one decimal point.");
                    }
                }
                else if (NumberGrouping.IsGroupSeparator(c))
                {
                    // Only between digits of the whole part: "1 000", not "1 ", "1,5 000" or "1  000".
                    if (separators > 0 || !char.IsAsciiDigit(PeekAt(-1)) || !char.IsAsciiDigit(PeekAt(1)))
                    {
                        break;
                    }

                    grouped = true;
                }
                else if (!char.IsAsciiDigit(c))
                {
                    break;
                }

                _position++;
            }

            var token = text.AsSpan(start, _position - start);
            Span<char> number = stackalloc char[token.Length];
            var length = 0;
            foreach (var c in token)
            {
                if (!grouped || !NumberGrouping.IsGroupSeparator(c))
                {
                    number[length++] = c == ',' ? '.' : c;
                }
            }

            return double.Parse(number[..length], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }

        private bool MatchWord(string word)
        {
            SkipSpaces();
            if (_position + word.Length <= text.Length
                && string.Compare(text, _position, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
                && !IsLetter(PeekAt(word.Length)))
            {
                _position += word.Length;
                return true;
            }

            return false;
        }

        private void SkipSpaces()
        {
            while (_position < text.Length && char.IsWhiteSpace(text[_position]))
            {
                _position++;
            }
        }

        private char Peek() => _position < text.Length ? text[_position] : '\0';

        private char PeekAt(int offset) => _position + offset is var i && i >= 0 && i < text.Length ? text[i] : '\0';

        private static bool IsLetter(char c) => char.IsAsciiLetter(c);
    }
}

/// <summary>
/// Shows the answer to a calculation above the other results, grouped and punctuated the way the user's culture
/// writes numbers (1,000,000.5 or 1.000.000,5). Copied answers leave out the group separators so they can be
/// pasted into a calculation or another app again.
/// </summary>
/// <param name="format">Number format to display with; the current culture's when null.</param>
public sealed class CalculatorProvider(IClipboardService clipboard, NumberFormatInfo? format = null) : IInlineResultProvider
{
    public const string ProviderId = "keynova.calculator";

    public string Id => ProviderId;

    public string Title => "Calculator";

    public string Description => "Type a calculation such as 12 * 4.5 or 20% of 80";

    public string IconKey => "calculator";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        if (!ExpressionEvaluator.TryEvaluate(query, out var value))
        {
            return [];
        }

        // Read per query: the user can change the regional format while Keynova runs.
        var numbers = format ?? NumberFormatInfo.CurrentInfo;
        var answer = ExpressionEvaluator.Format(value, numbers, grouped: false);
        var shown = ExpressionEvaluator.Format(value, numbers);
        var words = NumberWords.Spell(ExpressionEvaluator.Format(value, NumberFormatInfo.InvariantInfo, grouped: false));
        var expression = query.Trim();
        return
        [
            new InlineResult(new ListItem
            {
                Id = "calculator",
                Title = shown,
                Subtitle = "= " + expression,
                IconKey = IconKey,
                Accessory = Title,
                Card = new AnswerCard(expression, ExpressionEvaluator.Describe(expression), shown,
                    words is null ? "Scientific Notation" : NumberWords.Shorten(words)),
                Actions =
                [
                    new ItemAction("copy-answer", "Copy Answer", "copy", ct => CopyAsync(answer, ct)),
                    new ItemAction("copy-calculation", "Copy Calculation", "copy", ct => CopyAsync($"{expression} = {answer}", ct)),
                ],
            }, InlinePlacement.Top),
        ];
    }

    private async Task<CommandResult> CopyAsync(string text, CancellationToken cancellationToken)
    {
        await clipboard.SetTextAsync(text, cancellationToken).ConfigureAwait(false);
        return CommandResult.Done;
    }
}
