using System.Collections.Frozen;
using System.Globalization;
using Keynova.Application.Conversion;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>
/// Currencies by ISO 4217 code ("usd", "UAH"), symbol ("$", "€", "₴") or common name ("euros", "hryvnia").
/// Known before any rates are loaded, so typing a conversion is what starts the first download.
/// </summary>
public static class Currencies
{
    private const string Codes =
        "AED AFN ALL AMD ANG AOA ARS AUD AWG AZN BAM BBD BDT BGN BHD BIF BMD BND BOB BRL BSD BTN BWP BYN BZD CAD CDF CHF " +
        "CLP CNY COP CRC CUP CVE CZK DJF DKK DOP DZD EGP ERN ETB EUR FJD FKP FOK GBP GEL GGP GHS GIP GMD GNF GTQ GYD HKD " +
        "HNL HTG HUF IDR ILS IMP INR IQD IRR ISK JEP JMD JOD JPY KES KGS KHR KID KMF KRW KWD KYD KZT LAK LBP LKR LRD LSL " +
        "LYD MAD MDL MGA MKD MMK MNT MOP MRU MUR MVR MWK MXN MYR MZN NAD NGN NIO NOK NPR NZD OMR PAB PEN PGK PHP PKR PLN " +
        "PYG QAR RON RSD RUB RWF SAR SBD SCR SDG SEK SGD SHP SLE SLL SOS SRD SSP STN SYP SZL THB TJS TMT TND TOP TRY TTD " +
        "TVD TWD TZS UAH UGX USD UYU UZS VES VND VUV WST XAF XCD XCG XDR XOF XPF YER ZAR ZMW ZWL";

    private static readonly FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Names;

    static Currencies()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var code in Codes.Split(' '))
        {
            names[code] = code;
        }

        void Add(string code, string aliases)
        {
            foreach (var alias in aliases.Split('|'))
            {
                names[alias] = code;
            }
        }

        Add("USD", "$|US$|dollar|dollars|usd$");
        Add("EUR", "€|euro|euros");
        Add("GBP", "£|pound sterling|pounds sterling|sterling|quid");
        Add("JPY", "¥|yen");
        Add("CNY", "yuan|renminbi|rmb|元");
        Add("UAH", "₴|грн|hryvnia|hryvnias|hryvnya|hryvnyas|hryvna");
        Add("PLN", "zł|zl|zloty|zlotys|zlotych");
        Add("CHF", "fr.|swiss franc|swiss francs");
        Add("INR", "₹|rupee|rupees");
        Add("KRW", "₩|won");
        Add("TRY", "₺|lira|liras");
        Add("ILS", "₪|shekel|shekels");
        Add("RUB", "₽|ruble|rubles|rouble|roubles");
        Add("CAD", "C$|CA$|canadian dollar|canadian dollars");
        Add("AUD", "A$|AU$|australian dollar|australian dollars");
        Add("BRL", "R$|real|reais");
        Add("CZK", "Kč|koruna|korun");
        Add("SEK", "swedish krona|swedish kronor");
        Add("NOK", "norwegian krone|norwegian kroner");
        Add("DKK", "danish krone|danish kroner");
        Add("HUF", "forint|forints");
        Add("MXN", "mex$|mexican peso|mexican pesos");
        Add("THB", "฿|baht");
        Add("VND", "₫|dong");
        Add("NGN", "₦|naira");
        Add("PHP", "₱|philippine peso|philippine pesos");
        Add("KZT", "₸|tenge");
        Add("GEL", "₾|lari");
        Names = names.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>A currency's full name in the plural ("Euros"), or the code itself for one Keynova doesn't know.</summary>
    public static string NameOf(string code) => code switch
    {
        "AED" => "UAE Dirhams",
        "AFN" => "Afghan Afghanis",
        "ALL" => "Albanian Lekë",
        "AMD" => "Armenian Drams",
        "ANG" => "Netherlands Antillean Guilders",
        "AOA" => "Angolan Kwanzas",
        "ARS" => "Argentine Pesos",
        "AUD" => "Australian Dollars",
        "AWG" => "Aruban Florins",
        "AZN" => "Azerbaijani Manats",
        "BAM" => "Bosnian Convertible Marks",
        "BBD" => "Barbadian Dollars",
        "BDT" => "Bangladeshi Takas",
        "BGN" => "Bulgarian Leva",
        "BHD" => "Bahraini Dinars",
        "BIF" => "Burundian Francs",
        "BMD" => "Bermudian Dollars",
        "BND" => "Brunei Dollars",
        "BOB" => "Bolivian Bolivianos",
        "BRL" => "Brazilian Reais",
        "BSD" => "Bahamian Dollars",
        "BTN" => "Bhutanese Ngultrums",
        "BWP" => "Botswana Pulas",
        "BYN" => "Belarusian Rubles",
        "BZD" => "Belize Dollars",
        "CAD" => "Canadian Dollars",
        "CDF" => "Congolese Francs",
        "CHF" => "Swiss Francs",
        "CLP" => "Chilean Pesos",
        "CNY" => "Chinese Yuan",
        "COP" => "Colombian Pesos",
        "CRC" => "Costa Rican Colones",
        "CUP" => "Cuban Pesos",
        "CVE" => "Cape Verdean Escudos",
        "CZK" => "Czech Korunas",
        "DJF" => "Djiboutian Francs",
        "DKK" => "Danish Kroner",
        "DOP" => "Dominican Pesos",
        "DZD" => "Algerian Dinars",
        "EGP" => "Egyptian Pounds",
        "ERN" => "Eritrean Nakfas",
        "ETB" => "Ethiopian Birrs",
        "EUR" => "Euros",
        "FJD" => "Fijian Dollars",
        "FKP" => "Falkland Islands Pounds",
        "FOK" => "Faroese Krónur",
        "GBP" => "British Pounds",
        "GEL" => "Georgian Laris",
        "GGP" => "Guernsey Pounds",
        "GHS" => "Ghanaian Cedis",
        "GIP" => "Gibraltar Pounds",
        "GMD" => "Gambian Dalasis",
        "GNF" => "Guinean Francs",
        "GTQ" => "Guatemalan Quetzales",
        "GYD" => "Guyanese Dollars",
        "HKD" => "Hong Kong Dollars",
        "HNL" => "Honduran Lempiras",
        "HTG" => "Haitian Gourdes",
        "HUF" => "Hungarian Forints",
        "IDR" => "Indonesian Rupiahs",
        "ILS" => "Israeli Shekels",
        "IMP" => "Isle of Man Pounds",
        "INR" => "Indian Rupees",
        "IQD" => "Iraqi Dinars",
        "IRR" => "Iranian Rials",
        "ISK" => "Icelandic Krónur",
        "JEP" => "Jersey Pounds",
        "JMD" => "Jamaican Dollars",
        "JOD" => "Jordanian Dinars",
        "JPY" => "Japanese Yen",
        "KES" => "Kenyan Shillings",
        "KGS" => "Kyrgyzstani Soms",
        "KHR" => "Cambodian Riels",
        "KID" => "Kiribati Dollars",
        "KMF" => "Comorian Francs",
        "KRW" => "South Korean Won",
        "KWD" => "Kuwaiti Dinars",
        "KYD" => "Cayman Islands Dollars",
        "KZT" => "Kazakhstani Tenge",
        "LAK" => "Lao Kips",
        "LBP" => "Lebanese Pounds",
        "LKR" => "Sri Lankan Rupees",
        "LRD" => "Liberian Dollars",
        "LSL" => "Lesotho Maloti",
        "LYD" => "Libyan Dinars",
        "MAD" => "Moroccan Dirhams",
        "MDL" => "Moldovan Lei",
        "MGA" => "Malagasy Ariary",
        "MKD" => "Macedonian Denars",
        "MMK" => "Myanmar Kyats",
        "MNT" => "Mongolian Tugriks",
        "MOP" => "Macanese Patacas",
        "MRU" => "Mauritanian Ouguiyas",
        "MUR" => "Mauritian Rupees",
        "MVR" => "Maldivian Rufiyaas",
        "MWK" => "Malawian Kwachas",
        "MXN" => "Mexican Pesos",
        "MYR" => "Malaysian Ringgits",
        "MZN" => "Mozambican Meticais",
        "NAD" => "Namibian Dollars",
        "NGN" => "Nigerian Nairas",
        "NIO" => "Nicaraguan Córdobas",
        "NOK" => "Norwegian Kroner",
        "NPR" => "Nepalese Rupees",
        "NZD" => "New Zealand Dollars",
        "OMR" => "Omani Rials",
        "PAB" => "Panamanian Balboas",
        "PEN" => "Peruvian Soles",
        "PGK" => "Papua New Guinean Kinas",
        "PHP" => "Philippine Pesos",
        "PKR" => "Pakistani Rupees",
        "PLN" => "Polish Zlotys",
        "PYG" => "Paraguayan Guaranis",
        "QAR" => "Qatari Riyals",
        "RON" => "Romanian Lei",
        "RSD" => "Serbian Dinars",
        "RUB" => "Russian Rubles",
        "RWF" => "Rwandan Francs",
        "SAR" => "Saudi Riyals",
        "SBD" => "Solomon Islands Dollars",
        "SCR" => "Seychellois Rupees",
        "SDG" => "Sudanese Pounds",
        "SEK" => "Swedish Kronor",
        "SGD" => "Singapore Dollars",
        "SHP" => "Saint Helena Pounds",
        "SLE" => "Sierra Leonean Leones",
        "SLL" => "Old Sierra Leonean Leones",
        "SOS" => "Somali Shillings",
        "SRD" => "Surinamese Dollars",
        "SSP" => "South Sudanese Pounds",
        "STN" => "São Tomé and Príncipe Dobras",
        "SYP" => "Syrian Pounds",
        "SZL" => "Swazi Emalangeni",
        "THB" => "Thai Baht",
        "TJS" => "Tajikistani Somonis",
        "TMT" => "Turkmenistani Manats",
        "TND" => "Tunisian Dinars",
        "TOP" => "Tongan Paʻangas",
        "TRY" => "Turkish Liras",
        "TTD" => "Trinidad and Tobago Dollars",
        "TVD" => "Tuvaluan Dollars",
        "TWD" => "New Taiwan Dollars",
        "TZS" => "Tanzanian Shillings",
        "UAH" => "Ukrainian Hryvnias",
        "UGX" => "Ugandan Shillings",
        "USD" => "US Dollars",
        "UYU" => "Uruguayan Pesos",
        "UZS" => "Uzbekistani Soms",
        "VES" => "Venezuelan Bolívars",
        "VND" => "Vietnamese Dong",
        "VUV" => "Vanuatu Vatus",
        "WST" => "Samoan Talas",
        "XAF" => "Central African CFA Francs",
        "XCD" => "East Caribbean Dollars",
        "XCG" => "Caribbean Guilders",
        "XDR" => "Special Drawing Rights",
        "XOF" => "West African CFA Francs",
        "XPF" => "CFP Francs",
        "YER" => "Yemeni Rials",
        "ZAR" => "South African Rands",
        "ZMW" => "Zambian Kwachas",
        "ZWL" => "Zimbabwean Dollars",
        _ => code,
    };

    /// <summary>The sign written before an amount, or null when the code after it is clearer ("PLN", "CHF").</summary>
    public static string? SymbolOf(string code) => code switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        "JPY" => "¥",
        "CNY" => "CN¥",
        "UAH" => "₴",
        "INR" => "₹",
        "KRW" => "₩",
        "TRY" => "₺",
        "ILS" => "₪",
        "RUB" => "₽",
        "CAD" => "CA$",
        "AUD" => "A$",
        "NZD" => "NZ$",
        "HKD" => "HK$",
        "BRL" => "R$",
        "MXN" => "MX$",
        "VND" => "₫",
        "NGN" => "₦",
        "PHP" => "₱",
        "KZT" => "₸",
        "GEL" => "₾",
        _ => null,
    };

    /// <summary>
    /// An amount for reading: "€85.76", "-$5", "1,200.50 PLN". Cents always have two digits, whole amounts none, and
    /// amounts under one keep their significant digits (0.006207).
    /// </summary>
    public static string Format(double value, string code, NumberFormatInfo format)
    {
        var magnitude = Math.Abs(value);
        var amount = magnitude is >= 1 and < 1e15 && magnitude != Math.Floor(magnitude)
            ? magnitude.ToString("#,0.00", format)
            : ExpressionEvaluator.Format(magnitude, format);
        var sign = value < 0 ? format.NegativeSign : string.Empty;
        return SymbolOf(code) is { } symbol ? $"{sign}{symbol}{amount}" : $"{sign}{amount} {code}";
    }

    /// <summary>The ISO code for a code, symbol or name; also accepts any three-letter code <paramref name="rates"/> has.</summary>
    public static bool TryFind(ReadOnlySpan<char> name, ExchangeRateTable? rates, out string code)
    {
        name = name.Trim();
        if (name.Length is 0 or > 24)
        {
            code = string.Empty;
            return false;
        }

        if (Names.TryGetValue(name, out code!))
        {
            return true;
        }

        if (name.Length == 3 && rates is not null)
        {
            Span<char> upper = stackalloc char[3];
            name.ToUpperInvariant(upper);
            foreach (var known in rates.Rates.Keys)
            {
                if (upper.SequenceEqual(known))
                {
                    code = known;
                    return true;
                }
            }
        }

        code = string.Empty;
        return false;
    }
}

/// <summary>
/// Converts currencies typed into the search box: "100 usd to eur", "$20 in uah", "50 euros → zł". Rates come from
/// <see cref="ExchangeRates"/>, which loads them in the background the first time; until they arrive the row says
/// so, and it updates by itself (<see cref="ResultsChanged"/>).
/// </summary>
public sealed class CurrencyConverterProvider(
    ExchangeRates rates,
    IClipboardService clipboard,
    IShellService shell,
    NumberFormatInfo? format = null,
    CultureInfo? culture = null) : IUpdatingInlineResultProvider
{
    public const string ProviderId = "keynova.currency-converter";
    private const string ItemId = "currency-conversion";

    /// <summary>One delegate for the provider's life: no allocation per keystroke.</summary>
    private readonly UnitResolver<string> _resolve = (ReadOnlySpan<char> name, out string code) => Currencies.TryFind(name, rates.Current, out code);

    public event EventHandler? ResultsChanged
    {
        add => rates.Changed += value;
        remove => rates.Changed -= value;
    }

    public string Id => ProviderId;

    public string Title => "Currency Converter";

    public string Description => $"Type a conversion such as 100 usd to eur or $20 in uah. Rates by {rates.SourceName}, downloaded when first needed and then once a day";

    public string IconKey => "globe";

    public IReadOnlyList<InlineResult> GetResults(string query)
    {
        if (!ConversionQuery.TryParse(query, _resolve, out var request))
        {
            return [];
        }

        rates.EnsureCurrent();
        var current = rates.Current;
        var question = query.Trim();
        var label = $"{request.AmountText} {request.From} → {request.To}";
        if (current is null)
        {
            return [rates.IsLoading || rates.Error is null ? Loading(question, label) : Failed(label, rates.Error)];
        }

        if (!current.TryConvert(request.Amount, request.From, request.To, out var converted))
        {
            var missing = current.Contains(request.From) ? request.To : request.From;
            return [Row(new ListItem
            {
                Id = ItemId,
                Title = $"No exchange rate for {missing}",
                Subtitle = label,
                IconKey = IconKey,
                Accessory = "Currency",
                Actions = [SourceAction()],
            })];
        }

        return [Answer(question, request, label, current, RoundMoney(converted))];
    }

    // Separate from GetResults: the actions' closure would otherwise be allocated on every keystroke, answer or not.
    private InlineResult Answer(string question, ConversionRequest<string> request, string label, ExchangeRateTable current, double value)
    {
        var numbers = format ?? NumberFormatInfo.CurrentInfo;
        var answer = ExpressionEvaluator.Format(value, numbers, grouped: false);
        var withCode = $"{answer} {request.To}";
        var from = $"{request.AmountText} {request.From}";
        var date = current.UpdatedAt.ToLocalTime().ToString("d MMM yyyy", culture ?? CultureInfo.CurrentCulture);
        return Row(new ListItem
        {
            Id = ItemId,
            Title = $"{ExpressionEvaluator.Format(value, numbers)} {request.To}",
            Subtitle = $"{label} · rates of {date}",
            IconKey = IconKey,
            Accessory = "Currency",
            Card = new AnswerCard(question, "Question", Currencies.Format(value, request.To, numbers), Currencies.NameOf(request.To), $"rates of {date}"),
            Actions =
            [
                new ItemAction("copy-answer", "Copy Answer", "copy", ct => Results.CopyAsync(clipboard, answer, ct)),
                new ItemAction("copy-with-currency", "Copy With Currency", "copy", ct => Results.CopyAsync(clipboard, withCode, ct)),
                new ItemAction("copy-conversion", "Copy Conversion", "copy", ct => Results.CopyAsync(clipboard, $"{from} = {withCode}", ct)),
                SourceAction(),
            ],
        });
    }

    /// <summary>Cents for ordinary amounts; small ones keep four significant digits (0.0023 BTC-sized rates).</summary>
    public static double RoundMoney(double value) =>
        Math.Abs(value) >= 1 || value == 0 ? Math.Round(value, 2) : ConversionFormat.Significant(value, 4);

    private static InlineResult Row(ListItem item) => new(item, InlinePlacement.Top);

    private InlineResult Loading(string question, string label) => Row(new ListItem
    {
        Id = ItemId,
        Title = "Getting exchange rates…",
        Subtitle = label,
        IconKey = IconKey,
        Accessory = "Currency",
        // The same card as the answer, so nothing below it moves when the rates arrive.
        Card = new AnswerCard(question, "Question", "…", "Getting exchange rates…"),
        Actions = [],
    });

    private InlineResult Failed(string label, string error) => Row(new ListItem
    {
        Id = ItemId,
        Title = "Exchange rates couldn't be downloaded",
        Subtitle = $"{label} · {error}",
        IconKey = "warning",
        Accessory = "Currency",
        Actions =
        [
            new ItemAction("retry", "Try Again", "refresh", _ =>
            {
                rates.EnsureCurrent(retryNow: true);
                return Task.FromResult(CommandResult.Done);
            }, HidesLauncher: false),
            SourceAction(),
        ],
    });

    private ItemAction SourceAction() =>
        new("open-source", $"Open {rates.SourceName}", "link", ct => Results.FromLaunch(shell.OpenUrlAsync(rates.SourceWebsite, ct)));
}
