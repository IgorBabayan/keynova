using System.Collections.Frozen;
using System.Globalization;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

public enum UnitCategory
{
    Length,
    Area,
    Volume,
    Mass,
    Temperature,
    Speed,
    Time,
    Data,
    Pressure,
    Energy,
    Power,
    Angle,
    Frequency,
}

/// <summary>A unit as <c>base = value × Factor + Offset</c> in its category's base unit (the offset is for temperatures).</summary>
public sealed record Unit(string Symbol, UnitCategory Category, double Factor, double Offset = 0)
{
    public double ToBase(double value) => (value * Factor) + Offset;

    public double FromBase(double value) => (value - Offset) / Factor;

    /// <summary>The unit's full name, as shown under an answer ("Kilometers"); looked up only when an answer is shown.</summary>
    public string Name => Symbol switch
    {
        "nm" => "Nanometers",
        "µm" => "Micrometers",
        "mm" => "Millimeters",
        "cm" => "Centimeters",
        "dm" => "Decimeters",
        "m" => "Meters",
        "km" => "Kilometers",
        "in" => "Inches",
        "ft" => "Feet",
        "yd" => "Yards",
        "mi" => "Miles",
        "nmi" => "Nautical Miles",
        "mm²" => "Square Millimeters",
        "cm²" => "Square Centimeters",
        "m²" => "Square Meters",
        "km²" => "Square Kilometers",
        "ha" => "Hectares",
        "ac" => "Acres",
        "in²" => "Square Inches",
        "ft²" => "Square Feet",
        "yd²" => "Square Yards",
        "mi²" => "Square Miles",
        "ml" => "Milliliters",
        "cl" => "Centiliters",
        "dl" => "Deciliters",
        "l" => "Liters",
        "m³" => "Cubic Meters",
        "tsp" => "Teaspoons",
        "tbsp" => "Tablespoons",
        "fl oz" => "Fluid Ounces",
        "cup" => "Cups",
        "pt" => "Pints",
        "qt" => "Quarts",
        "gal" => "Gallons",
        "imp fl oz" => "Imperial Fluid Ounces",
        "imp pt" => "Imperial Pints",
        "imp gal" => "Imperial Gallons",
        "in³" => "Cubic Inches",
        "ft³" => "Cubic Feet",
        "mg" => "Milligrams",
        "g" => "Grams",
        "kg" => "Kilograms",
        "t" => "Metric Tons",
        "ct" => "Carats",
        "oz" => "Ounces",
        "lb" => "Pounds",
        "st" => "Stones",
        "short ton" => "Short Tons",
        "long ton" => "Long Tons",
        "°C" => "Degrees Celsius",
        "°F" => "Degrees Fahrenheit",
        "K" => "Kelvins",
        "m/s" => "Meters per Second",
        "km/h" => "Kilometers per Hour",
        "mph" => "Miles per Hour",
        "kn" => "Knots",
        "ft/s" => "Feet per Second",
        "ns" => "Nanoseconds",
        "µs" => "Microseconds",
        "ms" => "Milliseconds",
        "s" => "Seconds",
        "min" => "Minutes",
        "h" => "Hours",
        "d" => "Days",
        "wk" => "Weeks",
        "mo" => "Months",
        "yr" => "Years",
        "bit" => "Bits",
        "B" => "Bytes",
        "kB" => "Kilobytes",
        "MB" => "Megabytes",
        "GB" => "Gigabytes",
        "TB" => "Terabytes",
        "PB" => "Petabytes",
        "KiB" => "Kibibytes",
        "MiB" => "Mebibytes",
        "GiB" => "Gibibytes",
        "TiB" => "Tebibytes",
        "kbit" => "Kilobits",
        "Mbit" => "Megabits",
        "Gbit" => "Gigabits",
        "Tbit" => "Terabits",
        "Pa" => "Pascals",
        "hPa" => "Hectopascals",
        "kPa" => "Kilopascals",
        "MPa" => "Megapascals",
        "bar" => "Bars",
        "mbar" => "Millibars",
        "atm" => "Atmospheres",
        "psi" => "Pounds per Square Inch",
        "mmHg" => "Millimeters of Mercury",
        "inHg" => "Inches of Mercury",
        "J" => "Joules",
        "kJ" => "Kilojoules",
        "MJ" => "Megajoules",
        "cal" => "Calories",
        "kcal" => "Kilocalories",
        "Wh" => "Watt Hours",
        "kWh" => "Kilowatt Hours",
        "BTU" => "British Thermal Units",
        "W" => "Watts",
        "kW" => "Kilowatts",
        "MW" => "Megawatts",
        "hp" => "Horsepower",
        "PS" => "Metric Horsepower",
        "°" => "Degrees",
        "rad" => "Radians",
        "grad" => "Gradians",
        "arcmin" => "Arcminutes",
        "arcsec" => "Arcseconds",
        "turn" => "Turns",
        "Hz" => "Hertz",
        "kHz" => "Kilohertz",
        "MHz" => "Megahertz",
        "GHz" => "Gigahertz",
        "rpm" => "Revolutions per Minute",
        _ => Symbol,
    };
}

/// <summary>
/// The units Keynova converts, found by symbol or name ("km", "kilometres", "°F", "sq ft"). Names ignore case,
/// except the few symbols where case is the meaning: "Mb" is a megabit while "MB" and "mb" are megabytes.
/// </summary>
public static class Units
{
    private static readonly FrozenDictionary<string, Unit>.AlternateLookup<ReadOnlySpan<char>> ExactCase;
    private static readonly FrozenDictionary<string, Unit>.AlternateLookup<ReadOnlySpan<char>> AnyCase;

    static Units()
    {
        var exact = new Dictionary<string, Unit>(StringComparer.Ordinal);
        var any = new Dictionary<string, Unit>(StringComparer.OrdinalIgnoreCase);

        // A name may repeat for the same unit ("K" and "k"); one meaning two units is a mistake in this table.
        void AddName(string name, Unit unit)
        {
            if (!any.TryAdd(name, unit) && !ReferenceEquals(any[name], unit))
            {
                throw new InvalidOperationException($"\"{name}\" names both {any[name].Symbol} and {unit.Symbol}.");
            }
        }

        void Add(UnitCategory category, string symbol, double factor, string names, double offset = 0, string exactNames = "")
        {
            var unit = new Unit(symbol, category, factor, offset);
            AddName(symbol, unit);
            foreach (var name in names.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                AddName(name, unit);
            }

            foreach (var name in exactNames.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                exact.Add(name, unit);
            }
        }

        const UnitCategory L = UnitCategory.Length;
        Add(L, "nm", 1e-9, "nanometre|nanometres|nanometer|nanometers");
        Add(L, "µm", 1e-6, "um|micrometre|micrometres|micrometer|micrometers|micron|microns");
        Add(L, "mm", 1e-3, "millimetre|millimetres|millimeter|millimeters");
        Add(L, "cm", 1e-2, "centimetre|centimetres|centimeter|centimeters");
        Add(L, "dm", 1e-1, "decimetre|decimetres|decimeter|decimeters");
        Add(L, "m", 1, "metre|metres|meter|meters");
        Add(L, "km", 1e3, "kilometre|kilometres|kilometer|kilometers|kms");
        Add(L, "in", 0.0254, "inch|inches|″");
        Add(L, "ft", 0.3048, "foot|feet|′");
        Add(L, "yd", 0.9144, "yard|yards|yds");
        Add(L, "mi", 1609.344, "mile|miles");
        Add(L, "nmi", 1852, "nautical mile|nautical miles");

        const UnitCategory A = UnitCategory.Area;
        Add(A, "mm²", 1e-6, "mm2|mm^2|sq mm|square millimetre|square millimetres|square millimeter|square millimeters");
        Add(A, "cm²", 1e-4, "cm2|cm^2|sq cm|square centimetre|square centimetres|square centimeter|square centimeters");
        Add(A, "m²", 1, "m2|m^2|sq m|sqm|square metre|square metres|square meter|square meters");
        Add(A, "km²", 1e6, "km2|km^2|sq km|square kilometre|square kilometres|square kilometer|square kilometers");
        Add(A, "ha", 1e4, "hectare|hectares");
        Add(A, "ac", 4046.8564224, "acre|acres");
        Add(A, "in²", 0.00064516, "in2|in^2|sq in|square inch|square inches");
        Add(A, "ft²", 0.09290304, "ft2|ft^2|sq ft|sqft|square foot|square feet");
        Add(A, "yd²", 0.83612736, "yd2|yd^2|sq yd|square yard|square yards");
        Add(A, "mi²", 2589988.110336, "mi2|mi^2|sq mi|square mile|square miles");

        // Base: the litre. US customary measures unless "imperial" (UK) is named.
        const UnitCategory V = UnitCategory.Volume;
        Add(V, "ml", 1e-3, "millilitre|millilitres|milliliter|milliliters|cm3|cm^3|cm³|cc");
        Add(V, "cl", 1e-2, "centilitre|centilitres|centiliter|centiliters");
        Add(V, "dl", 1e-1, "decilitre|decilitres|deciliter|deciliters");
        Add(V, "l", 1, "litre|litres|liter|liters|ltr|dm3|dm^3|dm³");
        Add(V, "m³", 1e3, "m3|m^3|cubic metre|cubic metres|cubic meter|cubic meters");
        Add(V, "tsp", 0.00492892159375, "teaspoon|teaspoons");
        Add(V, "tbsp", 0.01478676478125, "tablespoon|tablespoons");
        Add(V, "fl oz", 0.0295735295625, "floz|fluid ounce|fluid ounces");
        Add(V, "cup", 0.2365882365, "cups");
        Add(V, "pt", 0.473176473, "pint|pints");
        Add(V, "qt", 0.946352946, "quart|quarts");
        Add(V, "gal", 3.785411784, "gallon|gallons|us gal|us gallon|us gallons");
        Add(V, "imp fl oz", 0.0284130625, "imperial fluid ounce|imperial fluid ounces");
        Add(V, "imp pt", 0.56826125, "imperial pint|imperial pints|uk pint|uk pints");
        Add(V, "imp gal", 4.54609, "imperial gallon|imperial gallons|uk gal|uk gallon|uk gallons");
        Add(V, "in³", 0.016387064, "in3|in^3|cubic inch|cubic inches");
        Add(V, "ft³", 28.316846592, "ft3|ft^3|cubic foot|cubic feet");

        const UnitCategory M = UnitCategory.Mass;
        Add(M, "mg", 1e-6, "milligram|milligrams|milligramme|milligrammes");
        Add(M, "g", 1e-3, "gram|grams|gramme|grammes");
        Add(M, "kg", 1, "kilogram|kilograms|kilogramme|kilogrammes|kilo|kilos|kgs");
        Add(M, "t", 1e3, "tonne|tonnes|metric ton|metric tons");
        Add(M, "ct", 2e-4, "carat|carats");
        Add(M, "oz", 0.028349523125, "ounce|ounces");
        Add(M, "lb", 0.45359237, "lbs|pound|pounds");
        Add(M, "st", 6.35029318, "stone|stones");
        Add(M, "short ton", 907.18474, "us ton|us tons|short tons|ton|tons");
        Add(M, "long ton", 1016.0469088, "uk ton|uk tons|long tons");

        // Base: degrees Celsius.
        const UnitCategory T = UnitCategory.Temperature;
        Add(T, "°C", 1, "c|celsius|centigrade|degc|deg c|degrees celsius|degree celsius|℃");
        Add(T, "°F", 5.0 / 9, "f|fahrenheit|degf|deg f|degrees fahrenheit|degree fahrenheit|℉", offset: -32 * 5.0 / 9);
        Add(T, "K", 1, "k|kelvin|kelvins", offset: -273.15);

        const UnitCategory S = UnitCategory.Speed;
        Add(S, "m/s", 1, "mps|metres per second|meters per second");
        Add(S, "km/h", 1 / 3.6, "kmh|kph|kmph|kilometres per hour|kilometers per hour");
        Add(S, "mph", 0.44704, "mi/h|miles per hour");
        Add(S, "kn", 1852 / 3600.0, "kt|kts|knot|knots");
        Add(S, "ft/s", 0.3048, "fps|feet per second");

        const UnitCategory Ti = UnitCategory.Time;
        Add(Ti, "ns", 1e-9, "nanosecond|nanoseconds");
        Add(Ti, "µs", 1e-6, "us|microsecond|microseconds");
        Add(Ti, "ms", 1e-3, "millisecond|milliseconds");
        Add(Ti, "s", 1, "sec|secs|second|seconds");
        Add(Ti, "min", 60, "mins|minute|minutes");
        Add(Ti, "h", 3600, "hr|hrs|hour|hours");
        Add(Ti, "d", 86400, "day|days");
        Add(Ti, "wk", 604800, "week|weeks");
        Add(Ti, "mo", 2629746, "month|months");
        Add(Ti, "yr", 31556952, "y|year|years");

        // Base: the byte. Lower-case "kb"/"mb"/"gb" are taken as bytes (as people usually mean them);
        // the exact "Kb", "Mb", "Gb" and "Tb" are bits.
        const UnitCategory D = UnitCategory.Data;
        Add(D, "bit", 0.125, "bits", exactNames: "b");
        Add(D, "B", 1, "byte|bytes");
        Add(D, "kB", 1e3, "kb|kilobyte|kilobytes");
        Add(D, "MB", 1e6, "megabyte|megabytes");
        Add(D, "GB", 1e9, "gigabyte|gigabytes");
        Add(D, "TB", 1e12, "terabyte|terabytes");
        Add(D, "PB", 1e15, "petabyte|petabytes");
        Add(D, "KiB", 1024, "kibibyte|kibibytes");
        Add(D, "MiB", 1048576, "mebibyte|mebibytes");
        Add(D, "GiB", 1073741824, "gibibyte|gibibytes");
        Add(D, "TiB", 1099511627776, "tebibyte|tebibytes");
        Add(D, "kbit", 125, "kilobit|kilobits", exactNames: "Kb");
        Add(D, "Mbit", 125e3, "megabit|megabits", exactNames: "Mb");
        Add(D, "Gbit", 125e6, "gigabit|gigabits", exactNames: "Gb");
        Add(D, "Tbit", 125e9, "terabit|terabits", exactNames: "Tb");

        const UnitCategory P = UnitCategory.Pressure;
        Add(P, "Pa", 1, "pascal|pascals");
        Add(P, "hPa", 100, "hectopascal|hectopascals");
        Add(P, "kPa", 1e3, "kilopascal|kilopascals");
        Add(P, "MPa", 1e6, "megapascal|megapascals");
        Add(P, "bar", 1e5, "bars");
        Add(P, "mbar", 100, "millibar|millibars");
        Add(P, "atm", 101325, "atmosphere|atmospheres");
        Add(P, "psi", 6894.757293168361, "lbf/in2");
        Add(P, "mmHg", 133.322387415, "torr");
        Add(P, "inHg", 3386.389, "inches of mercury");

        const UnitCategory E = UnitCategory.Energy;
        Add(E, "J", 1, "joule|joules");
        Add(E, "kJ", 1e3, "kilojoule|kilojoules");
        Add(E, "MJ", 1e6, "megajoule|megajoules");
        Add(E, "cal", 4.184, "calorie|calories");
        Add(E, "kcal", 4184, "kilocalorie|kilocalories", exactNames: "Cal");
        Add(E, "Wh", 3600, "watt hour|watt hours|watt-hour|watt-hours");
        Add(E, "kWh", 3.6e6, "kilowatt hour|kilowatt hours|kilowatt-hour|kilowatt-hours");
        Add(E, "BTU", 1055.05585262, "btus|british thermal unit|british thermal units");

        const UnitCategory W = UnitCategory.Power;
        Add(W, "W", 1, "watt|watts");
        Add(W, "kW", 1e3, "kilowatt|kilowatts");
        Add(W, "MW", 1e6, "megawatt|megawatts");
        Add(W, "hp", 745.69987158227022, "horsepower");
        Add(W, "PS", 735.49875, "metric horsepower");

        const UnitCategory An = UnitCategory.Angle;
        Add(An, "°", 1, "deg|degree|degrees");
        Add(An, "rad", 180 / Math.PI, "radian|radians");
        Add(An, "grad", 0.9, "gon|gradian|gradians");
        Add(An, "arcmin", 1.0 / 60, "arcminute|arcminutes");
        Add(An, "arcsec", 1.0 / 3600, "arcsecond|arcseconds");
        Add(An, "turn", 360, "turns|revolution|revolutions");

        const UnitCategory F = UnitCategory.Frequency;
        Add(F, "Hz", 1, "hertz");
        Add(F, "kHz", 1e3, "kilohertz");
        Add(F, "MHz", 1e6, "megahertz");
        Add(F, "GHz", 1e9, "gigahertz");
        Add(F, "rpm", 1.0 / 60, "revolutions per minute");

        ExactCase = exact.ToFrozenDictionary(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();
        AnyCase = any.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>Finds a unit by symbol or name, without allocating.</summary>
    public static bool TryFind(ReadOnlySpan<char> name, out Unit unit)
    {
        name = name.Trim();
        if (name.Length is 0 or > 40)
        {
            unit = null!;
            return false;
        }

        return ExactCase.TryGetValue(name, out unit!) || AnyCase.TryGetValue(name, out unit!);
    }
}

/// <summary>The amount and the two names in "10 km to mi", "72°F in C" or "$100 → EUR".</summary>
public readonly record struct ConversionRequest<TUnit>(double Amount, string AmountText, TUnit From, TUnit To);

public delegate bool UnitResolver<TUnit>(ReadOnlySpan<char> name, out TUnit unit);

/// <summary>
/// Splits "&lt;amount&gt; &lt;unit&gt; to|in|into|as|=|-&gt;|→ &lt;unit&gt;". The amount may be a calculation ("2*3 km in mi"),
/// and the word between the units may be left out ("100 usd euro").
/// Runs on every keystroke, so text that can't be a conversion is turned away before anything is allocated.
/// </summary>
public static class ConversionQuery
{
    public const int MaxLength = 128;

    private static readonly string[] Connectors = [" to ", " in ", " into ", " as ", "->", "→", "="];

    public static bool TryParse<TUnit>(string text, UnitResolver<TUnit> resolve, out ConversionRequest<TUnit> request)
    {
        request = default;
        var t = text.AsSpan().Trim();
        if (t.Length is < 3 or > MaxLength || !HasDigit(t))
        {
            return false;
        }

        // The last connector that leaves a known unit on its right wins: "1 in in cm" is inches to centimetres.
        for (var i = t.Length - 1; i > 0; i--)
        {
            foreach (var connector in Connectors)
            {
                if (i + connector.Length > t.Length || !t[i..].StartsWith(connector, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var target = t[(i + connector.Length)..].Trim();
                if (target.IsEmpty || !resolve(target, out var to))
                {
                    continue;
                }

                if (TrySplitAmount(t[..i].Trim(), resolve, out var amount, out var amountText, out var from))
                {
                    request = new ConversionRequest<TUnit>(amount, amountText, from, to);
                    return true;
                }
            }
        }

        return TryParseAdjacent(t, resolve, out request);
    }

    /// <summary>
    /// "100 usd euro", "10 km mi": two different units with only a space between them. A unit of several words
    /// ("2 fl oz") isn't two units, because its first word names none.
    /// </summary>
    private static bool TryParseAdjacent<TUnit>(ReadOnlySpan<char> text, UnitResolver<TUnit> resolve, out ConversionRequest<TUnit> request)
    {
        request = default;
        for (var i = text.Length - 2; i > 0; i--)
        {
            if (text[i] == ' '
                && resolve(text[(i + 1)..], out var to)
                && TrySplitAmount(text[..i].TrimEnd(), resolve, out var amount, out var amountText, out var from)
                && !EqualityComparer<TUnit>.Default.Equals(from, to))
            {
                request = new ConversionRequest<TUnit>(amount, amountText, from, to);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A plain loop on purpose: span range searches (ContainsAnyInRange) allocate on every call until the JIT has
    /// optimized the caller, and this runs on every keystroke from the first one.
    /// </summary>
    public static bool HasDigit(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>"10 km" → 10 and km; "$100" → 100 and $. The longest unit that leaves a valid amount wins ("2 fl oz").</summary>
    private static bool TrySplitAmount<TUnit>(ReadOnlySpan<char> left, UnitResolver<TUnit> resolve, out double amount, out string amountText, out TUnit unit)
    {
        amount = 0;
        amountText = string.Empty;
        unit = default!;
        if (left.Length < 2)
        {
            return false;
        }

        // A symbol in front: "$100", "€ 25".
        if (!char.IsAsciiDigit(left[0]) && left[0] is not ('-' or '(' or '.' or ','))
        {
            for (var k = Math.Min(3, left.Length - 1); k >= 1; k--)
            {
                if (resolve(left[..k], out unit) && TryAmount(left[k..], out amount, out amountText))
                {
                    return true;
                }
            }
        }

        for (var i = 1; i < left.Length; i++)
        {
            var c = left[i];
            var previous = left[i - 1];
            if (char.IsAsciiDigit(c) || char.IsWhiteSpace(c) || char.IsLetter(previous) || c is '(' or ')' or '.' or ',' or '+' or '-' or '*' or '/' or '^')
            {
                continue;
            }

            if (resolve(left[i..], out unit) && TryAmount(left[..i], out amount, out amountText))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryAmount(ReadOnlySpan<char> text, out double amount, out string amountText)
    {
        amountText = text.Trim().ToString();
        return ExpressionEvaluator.TryEvaluateAmount(amountText, out amount);
    }
}

/// <summary>Rounding for conversion answers: enough digits to be useful, never a wall of them.</summary>
public static class ConversionFormat
{
    /// <summary>Rounds to <paramref name="digits"/> significant digits (at most 10 decimals).</summary>
    public static double Significant(double value, int digits = 8)
    {
        if (value == 0 || !double.IsFinite(value))
        {
            return value;
        }

        var decimals = digits - 1 - (int)Math.Floor(Math.Log10(Math.Abs(value)));
        return decimals <= 0 ? value : Math.Round(value, Math.Min(decimals, 10));
    }
}

/// <summary>
/// Converts between units typed into the search box: "10 km to mi", "72 f in c", "5 GB to MiB", "3 cups in ml".
/// Pure arithmetic on the UI thread; nothing is loaded or downloaded.
/// </summary>
/// <param name="format">Number format to display with; the current culture's when null.</param>
public sealed class UnitConverterProvider(IClipboardService clipboard, NumberFormatInfo? format = null) : IInlineResultProvider
{
    public const string ProviderId = "keynova.unit-converter";

    private static readonly UnitResolver<Unit> Resolve = Units.TryFind;

    public string Id => ProviderId;

    public string Title => "Unit Converter";

    public string Description => "Type a conversion such as 10 km to mi, 72 f in c or 5 GB to MiB";

    public string IconKey => "calculator";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        if (!ConversionQuery.TryParse(query, Resolve, out var request) || request.From.Category != request.To.Category)
        {
            return [];
        }

        var value = ConversionFormat.Significant(request.To.FromBase(request.From.ToBase(request.Amount)));
        return double.IsFinite(value) ? [Row(query.Trim(), request, value)] : [];
    }

    // Separate from GetResults: the actions' closure would otherwise be allocated on every keystroke, answer or not.
    private InlineResult Row(string question, ConversionRequest<Unit> request, double value)
    {
        var numbers = format ?? NumberFormatInfo.CurrentInfo;
        var answer = ExpressionEvaluator.Format(value, numbers, grouped: false);
        var shown = ExpressionEvaluator.Format(value, numbers);
        var from = $"{request.AmountText} {request.From.Symbol}";
        var to = $"{answer} {request.To.Symbol}";
        return new InlineResult(new ListItem
        {
            Id = "unit-conversion",
            Title = $"{shown} {request.To.Symbol}",
            Subtitle = $"{from} → {request.To.Symbol}",
            IconKey = IconKey,
            Accessory = request.From.Category.ToString(),
            Card = new AnswerCard(question, request.From.Name, $"{shown} {request.To.Symbol}", request.To.Name),
            Actions =
            [
                new ItemAction("copy-answer", "Copy Answer", "copy", ct => Results.CopyAsync(clipboard, answer, ct)),
                new ItemAction("copy-with-unit", "Copy With Unit", "copy", ct => Results.CopyAsync(clipboard, to, ct)),
                new ItemAction("copy-conversion", "Copy Conversion", "copy", ct => Results.CopyAsync(clipboard, $"{from} = {to}", ct)),
            ],
        }, InlinePlacement.Top);
    }
}
