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
        var label = $"{request.AmountText} {request.From} → {request.To}";
        if (current is null)
        {
            return [rates.IsLoading || rates.Error is null ? Loading(label) : Failed(label, rates.Error)];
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

        return [Answer(request, label, current, RoundMoney(converted))];
    }

    // Separate from GetResults: the actions' closure would otherwise be allocated on every keystroke, answer or not.
    private InlineResult Answer(ConversionRequest<string> request, string label, ExchangeRateTable current, double value)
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

    private InlineResult Loading(string label) => Row(new ListItem
    {
        Id = ItemId,
        Title = "Getting exchange rates…",
        Subtitle = label,
        IconKey = IconKey,
        Accessory = "Currency",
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
