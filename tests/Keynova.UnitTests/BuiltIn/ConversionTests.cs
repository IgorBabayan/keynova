using System.Collections.Frozen;
using System.Globalization;
using Keynova.Application.Conversion;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.BuiltIn;

[TestClass]
public sealed class UnitConverterTests
{
    private readonly FakeClipboard _clipboard = new();

    private UnitConverterProvider Provider() => new(_clipboard, NumberFormatInfo.InvariantInfo);

    private ListItem? Answer(string query) => Provider().GetResults(query).SingleOrDefault()?.Item;

    [TestMethod]
    [DataRow("10 km to mi", "6.2137119 mi")]
    [DataRow("10km in miles", "6.2137119 mi")]
    [DataRow("1 mi in ft", "5,280 ft")]
    [DataRow("1 in to cm", "2.54 cm")]
    [DataRow("1 in in cm", "2.54 cm")]
    [DataRow("72 f to c", "22.222222 °C")]
    [DataRow("72°F → °C", "22.222222 °C")]
    [DataRow("100 celsius in fahrenheit", "212 °F")]
    [DataRow("-40 c to f", "-40 °F")]
    [DataRow("0 K to C", "-273.15 °C")]
    [DataRow("5 GB to MiB", "4,768.3716 MiB")]
    [DataRow("1 Mb to kB", "125 kB")]
    [DataRow("1 mb to kb", "1,000 kB")]
    [DataRow("8 b to B", "1 B")]
    [DataRow("3 cups in ml", "709.76471 ml")]
    [DataRow("2 fl oz to ml", "59.147059 ml")]
    [DataRow("1/2 cup to ml", "118.29412 ml")]
    [DataRow("1 lb to kg", "0.45359237 kg")]
    [DataRow("1 ha to sq m", "10,000 m²")]
    [DataRow("60 mph to km/h", "96.56064 km/h")]
    [DataRow("90 deg to rad", "1.5707963 rad")]
    [DataRow("2*3 km in m", "6,000 m")]
    [DataRow("1.5 h to min", "90 min")]
    [DataRow("1 kWh = kcal", "860.42065 kcal")]
    [DataRow("1 atm to psi", "14.695949 psi")]
    [DataRow("1 km to mm", "1,000,000 mm")]
    [DataRow("10 km mi", "6.2137119 mi")]
    [DataRow("72°F °C", "22.222222 °C")]
    [DataRow("2 fl oz ml", "59.147059 ml")]
    [DataRow("1 km sq mi", null, DisplayName = "different kinds of units")]
    public void Conversions_AreRight(string query, string expected)
    {
        Assert.AreEqual(expected, Answer(query)?.Title, query);
    }

    [TestMethod]
    [DataRow("firefox")]
    [DataRow("Windows 11")]
    [DataRow("2 to 3")]
    [DataRow("10 km")]
    [DataRow("km to mi")]
    [DataRow("10 km to kg")]
    [DataRow("10 km to")]
    [DataRow("10 parsecs to km")]
    [DataRow("2 fl oz")]
    [DataRow("5 us gal")]
    [DataRow("1 nautical mile")]
    [DataRow("10 km km")]
    [DataRow("12 * 4")]
    public void OtherText_IsNotAConversion(string query)
    {
        Assert.IsNull(Answer(query), query);
    }

    [TestMethod]
    public void TheCard_ShowsBothUnitsByName()
    {
        Assert.AreEqual(new AnswerCard("10 km to mi", "Kilometers", "6.2137119 mi", "Miles"), Answer(" 10 km to mi ")!.Card);
    }

    [TestMethod]
    [DataRow("mm²", "Square Millimeters")]
    [DataRow("fl oz", "Fluid Ounces")]
    [DataRow("°F", "Degrees Fahrenheit")]
    [DataRow("Mb", "Megabits")]
    [DataRow("MB", "Megabytes")]
    [DataRow("rpm", "Revolutions per Minute")]
    public void Units_HaveFullNames(string symbol, string expected)
    {
        Assert.IsTrue(Units.TryFind(symbol, out var unit), symbol);
        Assert.AreEqual(expected, unit.Name);
    }

    [TestMethod]
    public void TheRow_ShowsTheConversion_AndCopiesWithoutGrouping()
    {
        var item = Answer("1 km to mm")!;

        Assert.AreEqual("1 km → mm", item.Subtitle);
        Assert.AreEqual("Length", item.Accessory);
        CollectionAssert.AreEqual(new[] { "copy-answer", "copy-with-unit", "copy-conversion" }, item.Actions.Select(a => a.Id).ToArray());

        item.Actions[0].Execute(CancellationToken.None).GetAwaiter().GetResult();
        Assert.AreEqual("1000000", _clipboard.Text);
        item.Actions[1].Execute(CancellationToken.None).GetAwaiter().GetResult();
        Assert.AreEqual("1000000 mm", _clipboard.Text);
        item.Actions[2].Execute(CancellationToken.None).GetAwaiter().GetResult();
        Assert.AreEqual("1 km = 1000000 mm", _clipboard.Text);
    }

    [TestMethod]
    public void TheCulture_DecidesTheSeparators()
    {
        var german = new UnitConverterProvider(_clipboard, CultureInfo.GetCultureInfo("de-DE").NumberFormat);

        Assert.AreEqual("2,54 cm", german.GetResults("1 in to cm").Single().Item.Title);
        Assert.AreEqual("1.000 m", german.GetResults("1 km to m").Single().Item.Title);
        Assert.AreEqual("25 dm", german.GetResults("2,5 m to dm").Single().Item.Title, "a decimal comma in the amount");
    }

    [TestMethod]
    public void TheCalculator_StillOnlyAnswersCalculations()
    {
        Assert.IsFalse(ExpressionEvaluator.TryEvaluate("10 km to mi", out _));
        Assert.IsFalse(ExpressionEvaluator.TryEvaluate("42", out _), "a bare number is not a calculation");
        Assert.IsTrue(ExpressionEvaluator.TryEvaluateAmount("42", out var amount));
        Assert.AreEqual(42, amount);
        Assert.IsTrue(ExpressionEvaluator.TryEvaluateAmount("1\u00A0000,5", out amount), "grouped as the search box groups");
        Assert.AreEqual(1000.5, amount);
        Assert.IsFalse(ExpressionEvaluator.TryEvaluateAmount("km", out _));
    }

    [TestMethod]
    public void Units_AreFoundBySymbolOrName_AndCaseOnlyMattersForBits()
    {
        Assert.IsTrue(Units.TryFind("Kilometres", out var km));
        Assert.AreEqual("km", km.Symbol);
        Assert.IsTrue(Units.TryFind(" sq ft ", out var sqft));
        Assert.AreEqual("ft²", sqft.Symbol);
        Assert.IsTrue(Units.TryFind("Mb", out var megabit));
        Assert.AreEqual("Mbit", megabit.Symbol);
        Assert.IsTrue(Units.TryFind("MB", out var megabyte));
        Assert.AreEqual("MB", megabyte.Symbol);
        Assert.IsFalse(Units.TryFind("parsec", out _));
        Assert.IsFalse(Units.TryFind(new string('m', 100), out _));
    }

    [TestMethod]
    [DataRow(6.21371192237334, 8, 6.2137119)]
    [DataRow(1609.344, 8, 1609.344)]
    [DataRow(123456789.0, 8, 123456789.0)]
    [DataRow(0.000123456789, 4, 0.0001235)]
    [DataRow(0.0, 8, 0.0)]
    public void Answers_KeepAFewSignificantDigits(double value, int digits, double expected)
    {
        Assert.AreEqual(expected, ConversionFormat.Significant(value, digits), 1e-12);
    }

    [TestMethod]
    public void OrdinarySearchText_CostsNoAllocations()
    {
        // Both converters run on every keystroke; text that isn't a conversion must not cost the search anything.
        var units = Provider();
        var currency = new CurrencyConverterProvider(new ExchangeRates(new CurrencyConverterTests.FakeSource()), _clipboard, new FakeShell());
        string[] queries = ["firefox", "visual studio code", "Windows 11", "7zip", "2 to 3", "notes in drive", "12 * 4"];
        // Zero at every JIT tier: the first keystrokes run unoptimized code, and a busy machine (other tests compiling
        // in parallel) can keep it unoptimized for seconds. The best of a few rounds skips one-time costs; a real
        // allocation per call shows in every round.
        var best = long.MaxValue;
        for (var round = 0; round < 5 && best > 0; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                foreach (var query in queries)
                {
                    units.GetResults(query);
                    currency.GetResults(query);
                }
            }

            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.AreEqual(0, best, "bytes allocated by 1,400 keystrokes' worth of non-conversions");
    }

    [TestMethod]
    [DataRow("10 km", true)]
    [DataRow("Windows 11", true)]
    [DataRow("firefox", false)]
    [DataRow("", false)]
    [DataRow("٣ km", false)]
    public void OnlyAsciiDigits_MakeTextWorthParsing(string text, bool expected)
    {
        Assert.AreEqual(expected, ConversionQuery.HasDigit(text));
    }

    [TestMethod]
    public void TheQueryParser_PrefersTheLongestUnitAndTheLastConnector()
    {
        UnitResolver<Unit> resolve = Units.TryFind;

        Assert.IsTrue(ConversionQuery.TryParse("2 fl oz to ml", resolve, out var request));
        Assert.AreEqual("fl oz", request.From.Symbol);
        Assert.AreEqual("2", request.AmountText);
        Assert.IsTrue(ConversionQuery.TryParse("5 cm in in", resolve, out request));
        Assert.AreEqual("in", request.To.Symbol);
        Assert.IsFalse(ConversionQuery.TryParse(new string('1', 200) + " km to mi", resolve, out _), "long text is turned away");
    }
}

[TestClass]
public sealed class CurrencyConverterTests
{
    private static readonly DateTimeOffset Updated = new(2026, 12, 10, 0, 2, 32, TimeSpan.Zero);

    internal static ExchangeRateTable Table(DateTimeOffset? updated = null, DateTimeOffset? next = null) => new(
        "USD",
        updated ?? Updated,
        next ?? (updated ?? Updated).AddDays(1),
        new Dictionary<string, double> { ["USD"] = 1, ["EUR"] = 0.92, ["UAH"] = 45.146432, ["GBP"] = 0.766716, ["PLN"] = 3.98, ["JPY"] = 161.117 }
            .ToFrozenDictionary(StringComparer.Ordinal));

    internal sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal sealed class FakeSource : IExchangeRateSource
    {
        public ExchangeRateTable? Saved { get; set; }

        public Func<ExchangeRateTable>? Answer { get; set; }

        /// <summary>When set, downloads wait for it.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public int Loads { get; private set; }

        public int Downloads { get; private set; }

        public string Name => "TestRates";

        public Uri Website { get; } = new("https://rates.example");

        public Task<ExchangeRateTable?> LoadSavedAsync(CancellationToken cancellationToken)
        {
            Loads++;
            return Task.FromResult(Saved);
        }

        public async Task<ExchangeRateTable> DownloadAsync(CancellationToken cancellationToken)
        {
            Downloads++;
            if (Gate is { } gate)
            {
                await gate.Task.ConfigureAwait(false);
            }

            return (Answer ?? (() => throw new HttpRequestException("offline")))();
        }
    }

    private readonly FakeClipboard _clipboard = new();
    private readonly FakeShell _shell = new();

    private CurrencyConverterProvider Provider(ExchangeRates rates) =>
        new(rates, _clipboard, _shell, NumberFormatInfo.InvariantInfo, CultureInfo.InvariantCulture);

    private static ListItem? Row(CurrencyConverterProvider provider, string query) => provider.GetResults(query).SingleOrDefault()?.Item;

    [TestMethod]
    public async Task TheFirstConversion_StartsTheDownload_AndTheAnswerArrivesByItself()
    {
        var source = new FakeSource { Answer = () => Table(), Gate = new TaskCompletionSource() };
        var rates = new ExchangeRates(source, new ManualTime(Updated.AddHours(1)));
        var provider = Provider(rates);
        using var changed = new SemaphoreSlim(0);
        provider.ResultsChanged += (_, _) => changed.Release();

        Assert.AreEqual(0, source.Loads, "nothing is read before a currency is typed");
        var loading = Row(provider, "100 usd to eur")!;
        Assert.AreEqual("Getting exchange rates…", loading.Title);
        Assert.AreEqual("100 USD → EUR", loading.Subtitle);
        Assert.AreEqual(0, loading.Actions.Count);
        Assert.AreEqual(new AnswerCard("100 usd to eur", "Question", "…", "Getting exchange rates…"), loading.Card, "the same size as the answer, so nothing jumps");
        Assert.IsTrue(rates.IsLoading);

        Row(provider, "100 usd to eu");
        Row(provider, "100 usd to eur");
        source.Gate.SetResult();
        Assert.IsTrue(await changed.WaitAsync(TimeSpan.FromSeconds(5)), "the launcher is told to ask again");
        await rates.WhenIdleAsync();

        Assert.IsFalse(rates.IsLoading);
        Assert.AreEqual(1, source.Downloads, "one download however much is typed meanwhile");
        var answer = Row(provider, "100 usd to eur")!;
        Assert.AreEqual("92 EUR", answer.Title);
        Assert.AreEqual("100 USD → EUR · rates of 10 Dec 2026", answer.Subtitle);
        Assert.AreEqual("Currency", answer.Accessory);
        Assert.AreEqual(new AnswerCard("100 usd to eur", "Question", "€92", "Euros", "rates of 10 Dec 2026"), answer.Card);
    }

    [TestMethod]
    [DataRow("$20 in uah", "902.93 UAH")]
    [DataRow("20 dollars → hryvnia", "902.93 UAH")]
    [DataRow("€ 92 to $", "100 USD")]
    [DataRow("50 euros to zł", "216.3 PLN")]
    [DataRow("1000 ¥ in eur", "5.71 EUR")]
    [DataRow("1 jpy to usd", "0.006207 USD")]
    [DataRow("2*50 USD = gbp", "76.67 GBP")]
    [DataRow("100 usd Euro", "92 EUR")]
    [DataRow("$100 €", "92 EUR")]
    [DataRow("1\u00A0000 uah to usd", "22.15 USD")]
    public void Currencies_AreFoundByCodeSymbolOrName(string query, string expected)
    {
        var rates = new ExchangeRates(new FakeSource { Saved = Table() }, new ManualTime(Updated.AddHours(1)));
        rates.EnsureCurrent();
        rates.WhenIdleAsync().GetAwaiter().GetResult();

        Assert.AreEqual(expected, Row(Provider(rates), query)?.Title, query);
    }

    [TestMethod]
    [DataRow(85.76, "EUR", "€85.76")]
    [DataRow(85.8, "EUR", "€85.80")]
    [DataRow(1200.0, "USD", "$1,200")]
    [DataRow(-5.5, "GBP", "-£5.50")]
    [DataRow(0.006207, "USD", "$0.006207")]
    [DataRow(0.0, "USD", "$0")]
    [DataRow(1216.3, "PLN", "1,216.30 PLN")]
    public void Money_IsFormattedWithItsSign(double value, string code, string expected)
    {
        Assert.AreEqual(expected, Currencies.Format(value, code, NumberFormatInfo.InvariantInfo));
    }

    [TestMethod]
    public void Currencies_HaveNames_AndUnknownOnesShowTheirCode()
    {
        Assert.AreEqual("Ukrainian Hryvnias", Currencies.NameOf("UAH"));
        Assert.AreEqual("Polish Zlotys", Currencies.NameOf("PLN"));
        Assert.AreEqual("XYZ", Currencies.NameOf("XYZ"));
    }

    [TestMethod]
    [DataRow("10 km to mi")]
    [DataRow("100 usd")]
    [DataRow("100 usd dollars")]
    [DataRow("100 canadian dollars")]
    [DataRow("usd to eur")]
    [DataRow("2 cups in ml")]
    [DataRow("firefox")]
    public void OtherText_NeverTouchesTheRates(string query)
    {
        var source = new FakeSource();
        var rates = new ExchangeRates(source);

        Assert.IsNull(Row(Provider(rates), query));
        Assert.IsFalse(rates.IsLoading);
        Assert.AreEqual(0, source.Loads + source.Downloads);
    }

    [TestMethod]
    public async Task FreshSavedRates_AreUsed_WithoutDownloading()
    {
        var source = new FakeSource { Saved = Table() };
        var rates = new ExchangeRates(source, new ManualTime(Updated.AddHours(3)));

        rates.EnsureCurrent();
        await rates.WhenIdleAsync();
        rates.EnsureCurrent();
        await rates.WhenIdleAsync();

        Assert.AreEqual(1, source.Loads, "read once");
        Assert.AreEqual(0, source.Downloads);
        Assert.IsNotNull(rates.Current);
    }

    [TestMethod]
    public async Task StaleSavedRates_AreShownAtOnce_AndReplaced()
    {
        var newer = Table(Updated.AddDays(2));
        var source = new FakeSource { Saved = Table(), Answer = () => newer };
        var rates = new ExchangeRates(source, new ManualTime(Updated.AddDays(2).AddHours(1)));

        rates.EnsureCurrent();
        await rates.WhenIdleAsync();

        Assert.AreEqual(1, source.Downloads, "the next update time has passed");
        Assert.AreSame(newer, rates.Current);
    }

    [TestMethod]
    public async Task AFailedDownload_SaysSo_WaitsBeforeTryingAgain_AndTryAgainRetriesNow()
    {
        var time = new ManualTime(Updated);
        var source = new FakeSource();
        var rates = new ExchangeRates(source, time);
        var provider = Provider(rates);

        Row(provider, "100 usd to eur");
        await rates.WhenIdleAsync();
        var failed = Row(provider, "100 usd to eur")!;
        Assert.AreEqual("Exchange rates couldn't be downloaded", failed.Title);
        StringAssert.Contains(failed.Subtitle, "internet connection");
        Assert.AreEqual(1, source.Downloads);

        time.Now += TimeSpan.FromMinutes(1);
        Row(provider, "100 usd to eur");
        await rates.WhenIdleAsync();
        Assert.AreEqual(1, source.Downloads, "not on every keystroke after a failure");

        source.Answer = () => Table();
        var retry = failed.Actions.Single(a => a.Id == "retry");
        Assert.IsFalse(retry.HidesLauncher);
        await retry.Execute(CancellationToken.None);
        await rates.WhenIdleAsync();
        Assert.AreEqual(2, source.Downloads);
        Assert.IsNull(rates.Error);
        Assert.AreEqual("92 EUR", Row(provider, "100 usd to eur")!.Title);
    }

    [TestMethod]
    public async Task AfterAFailure_TheNextAutomaticAttemptComesLater()
    {
        var time = new ManualTime(Updated);
        var source = new FakeSource();
        var rates = new ExchangeRates(source, time);

        rates.EnsureCurrent();
        await rates.WhenIdleAsync();
        time.Now += ExchangeRates.RetryAfter;
        rates.EnsureCurrent();
        await rates.WhenIdleAsync();

        Assert.AreEqual(2, source.Downloads);
    }

    [TestMethod]
    public async Task CurrenciesTheRatesLack_AreNamed()
    {
        var rates = new ExchangeRates(new FakeSource { Saved = Table() }, new ManualTime(Updated));
        rates.EnsureCurrent();
        await rates.WhenIdleAsync();

        var row = Row(Provider(rates), "5 usd to xcd")!;

        Assert.AreEqual("No exchange rate for XCD", row.Title);
        Assert.IsNull(row.Card, "there is no answer to show");
    }

    [TestMethod]
    public async Task TheAnswer_CanBeCopied_AndTheSourceIsCredited()
    {
        var rates = new ExchangeRates(new FakeSource { Saved = Table() }, new ManualTime(Updated));
        rates.EnsureCurrent();
        await rates.WhenIdleAsync();
        var provider = Provider(rates);
        var row = Row(provider, "1234 usd to uah")!;

        Assert.AreEqual("55,710.7 UAH", row.Title, "grouped for reading");
        await row.Actions.Single(a => a.Id == "copy-answer").Execute(CancellationToken.None);
        Assert.AreEqual("55710.7", _clipboard.Text);
        await row.Actions.Single(a => a.Id == "copy-with-currency").Execute(CancellationToken.None);
        Assert.AreEqual("55710.7 UAH", _clipboard.Text);
        await row.Actions.Single(a => a.Id == "copy-conversion").Execute(CancellationToken.None);
        Assert.AreEqual("1234 USD = 55710.7 UAH", _clipboard.Text);
        await row.Actions.Single(a => a.Id == "open-source").Execute(CancellationToken.None);
        Assert.AreEqual(new Uri("https://rates.example"), _shell.OpenedUrls.Single());
        StringAssert.Contains(provider.Description, "Rates by TestRates");
    }

    [TestMethod]
    [DataRow(902.928640, 902.93)]
    [DataRow(0.0062066, 0.006207)]
    [DataRow(0.0, 0.0)]
    [DataRow(-12.346, -12.35)]
    public void Money_IsRoundedToCents_OrFourSignificantDigitsWhenSmall(double value, double expected)
    {
        Assert.AreEqual(expected, CurrencyConverterProvider.RoundMoney(value), 1e-12);
    }

    [TestMethod]
    public void RatesConvert_ThroughTheBaseCurrency()
    {
        var table = Table();

        Assert.IsTrue(table.TryConvert(100, "EUR", "GBP", out var gbp));
        Assert.AreEqual(83.3387, gbp, 1e-4);
        Assert.IsFalse(table.TryConvert(1, "USD", "XXX", out _));
        Assert.IsFalse(table.IsStale(Updated.AddHours(23)));
        Assert.IsTrue(table.IsStale(Updated.AddDays(1)));
        Assert.IsTrue((table with { NextUpdateAt = null }).IsStale(Updated + ExchangeRateTable.DefaultLifetime), "a day when the source doesn't say");
    }

    [TestMethod]
    public void UnknownThreeLetterCodes_AreOnlyAcceptedOnceTheRatesKnowThem()
    {
        var table = Table() with { Rates = new Dictionary<string, double> { ["USD"] = 1, ["ZZQ"] = 2 }.ToFrozenDictionary() };

        Assert.IsFalse(Currencies.TryFind("zzq", null, out _));
        Assert.IsTrue(Currencies.TryFind("zzq", table, out var code));
        Assert.AreEqual("ZZQ", code);
        Assert.IsTrue(Currencies.TryFind("₴", null, out code));
        Assert.AreEqual("UAH", code);
    }

    [TestMethod]
    public void ADisabledProvider_DoesNotRefreshTheLauncher()
    {
        var settings = new InMemorySettingsService(new KeynovaSettings { DisabledCommands = [CurrencyConverterProvider.ProviderId] });
        var source = new FakeSource { Answer = () => Table() };
        var rates = new ExchangeRates(source);
        var inline = new InlineResultService([Provider(rates)], settings);
        var raised = 0;
        inline.Changed += (_, _) => raised++;

        rates.EnsureCurrent();
        rates.WhenIdleAsync().GetAwaiter().GetResult();

        Assert.AreEqual(0, raised);
    }
}

[TestClass]
public sealed class LauncherConversionTests
{
    [TestMethod]
    public async Task RatesThatArriveLater_UpdateTheRowShowing_AndKeepItSelected()
    {
        var settings = new InMemorySettingsService();
        var discovery = new FakeDiscoveryService();
        using var catalog = new Keynova.Application.Catalog.ApplicationCatalog(discovery, new Keynova.Application.Commands.CommandRegistry([]), settings,
            new Keynova.Application.Catalog.CatalogRefresher(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Keynova.Application.Catalog.ApplicationCatalog>.Instance);
        await catalog.RefreshAsync();
        var opener = TestOpeners.Create(new FakeLauncher());
        using var shortcuts = new Keynova.Application.Applications.ApplicationShortcutManager(new FakeHotkeyService(), settings, catalog, opener,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Keynova.Application.Applications.ApplicationShortcutManager>.Instance);
        var source = new CurrencyConverterTests.FakeSource { Answer = () => CurrencyConverterTests.Table(), Gate = new TaskCompletionSource() };
        var rates = new ExchangeRates(source, new CurrencyConverterTests.ManualTime(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)));
        var clipboard = new FakeClipboard();
        var inline = new InlineResultService(
        [
            new CalculatorProvider(clipboard, NumberFormatInfo.InvariantInfo),
            new UnitConverterProvider(clipboard, NumberFormatInfo.InvariantInfo),
            new CurrencyConverterProvider(rates, clipboard, new FakeShell(), NumberFormatInfo.InvariantInfo, CultureInfo.InvariantCulture),
        ], settings);
        using var viewModel = new Keynova.Presentation.ViewModels.LauncherViewModel(
            new SearchService(catalog), catalog, new Keynova.Application.Actions.ActionService(new FakeLauncher(), opener, clipboard, settings),
            settings, new Keynova.UnitTests.Presentation.NullIconCache(), new Keynova.UnitTests.Presentation.ImmediateUiDispatcher(),
            new Keynova.Presentation.ViewModels.ShortcutRecorderViewModel(settings, shortcuts, catalog),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Keynova.Presentation.ViewModels.LauncherViewModel>.Instance, inline: inline);

        viewModel.Query = "10 km to mi";
        Assert.AreEqual("6.2137119 mi", viewModel.SelectedRow?.Item.Title, "units answer at once");

        viewModel.Query = "100 usd to eur";
        Assert.AreEqual("Getting exchange rates…", viewModel.SelectedRow?.Item.Title);

        source.Gate.SetResult();
        await rates.WhenIdleAsync();

        Assert.IsTrue(SpinWait.SpinUntil(() => viewModel.SelectedRow?.Item.Title == "92 EUR", TimeSpan.FromSeconds(5)), "shown without typing again");
    }
}
