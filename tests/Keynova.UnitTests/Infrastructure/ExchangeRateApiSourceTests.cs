using System.Net;
using System.Text;
using Keynova.Infrastructure.Conversion;

namespace Keynova.UnitTests.Infrastructure;

[TestClass]
public sealed class ExchangeRateApiSourceTests
{
    private const string Answer = """
        {"result":"success","provider":"https://www.exchangerate-api.com","time_last_update_unix":1796860952,
         "time_next_update_unix":1796949182,"base_code":"USD",
         "rates":{"USD":1,"EUR":0.919055,"UAH":45.146432,"bad":3,"XXZ":-1,"ABC":"x","GBP":0.766716}}
        """;

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string text, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private static string TempFile() => Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"), ExchangeRateApiSource.SavedFileName);

    [TestMethod]
    public void TheAnswer_IsRead_KeepingOnlyValidRates()
    {
        var table = ExchangeRateApiSource.Parse(Encoding.UTF8.GetBytes(Answer));

        Assert.AreEqual("USD", table.BaseCurrency);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1796860952), table.UpdatedAt);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1796949182), table.NextUpdateAt);
        CollectionAssert.AreEquivalent(new[] { "USD", "EUR", "UAH", "GBP" }, table.Rates.Keys.ToArray(), "lower-case, negative and non-numeric entries are dropped");
        Assert.AreEqual(45.146432, table.Rates["UAH"]);
    }

    [TestMethod]
    [DataRow("""{"result":"error","error-type":"unsupported-code"}""")]
    [DataRow("""{"result":"success","base_code":"USD","time_last_update_unix":1,"rates":{"USD":1}}""")]
    [DataRow("""{"result":"success","base_code":"usd","time_last_update_unix":1,"rates":{"USD":1,"EUR":1}}""")]
    [DataRow("""{"result":"success","base_code":"USD","rates":{"USD":1,"EUR":1}}""")]
    [DataRow("""[1,2,3]""")]
    [DataRow("""not json""")]
    public void AnythingElse_IsRefused(string json)
    {
        Assert.ThrowsExactly<FormatException>(() => ExchangeRateApiSource.Parse(Encoding.UTF8.GetBytes(json)));
    }

    [TestMethod]
    public async Task ADownload_IsSaved_AndLoadedNextTime()
    {
        var file = TempFile();
        var handler = new Handler(_ => Json(Answer));
        using var source = new ExchangeRateApiSource(file, handler);

        Assert.IsNull(await source.LoadSavedAsync(CancellationToken.None), "nothing saved yet");
        var downloaded = await source.DownloadAsync(CancellationToken.None);
        using var later = new ExchangeRateApiSource(file, handler);
        var saved = await later.LoadSavedAsync(CancellationToken.None);

        Assert.AreEqual(new Uri(ExchangeRateApiSource.LatestUrl), handler.Requests.Single());
        Assert.IsNotNull(saved);
        CollectionAssert.AreEquivalent(downloaded.Rates.ToArray(), saved.Rates.ToArray());
        Assert.IsFalse(File.Exists(file + ".tmp"), "written next to the file and moved over it");
        Assert.AreEqual("ExchangeRate-API", source.Name);
        Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
    }

    [TestMethod]
    public async Task ARefusal_KeepsTheStatus_AndSavesNothing()
    {
        var file = TempFile();
        using var source = new ExchangeRateApiSource(file, new Handler(_ => Json("{}", HttpStatusCode.TooManyRequests)));

        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => source.DownloadAsync(CancellationToken.None));

        Assert.AreEqual(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.IsFalse(File.Exists(file));
    }

    [TestMethod]
    public async Task ABrokenAnswer_DoesNotReplaceTheSavedRates()
    {
        var file = TempFile();
        using (var good = new ExchangeRateApiSource(file, new Handler(_ => Json(Answer))))
        {
            await good.DownloadAsync(CancellationToken.None);
        }

        using var broken = new ExchangeRateApiSource(file, new Handler(_ => Json("""{"result":"error"}""")));
        await Assert.ThrowsExactlyAsync<FormatException>(() => broken.DownloadAsync(CancellationToken.None));

        Assert.IsNotNull(await broken.LoadSavedAsync(CancellationToken.None));
        Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
    }

    [TestMethod]
    public async Task AnOversizedAnswer_IsRefused()
    {
        var huge = new string(' ', ExchangeRateApiSource.MaxResponseBytes + 1);
        using var source = new ExchangeRateApiSource(TempFile(), new Handler(_ => Json(huge)));

        await Assert.ThrowsExactlyAsync<FormatException>(() => source.DownloadAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task RatesThatCannotBeSaved_AreStillUsed()
    {
        // The data folder is a file: saving fails, the rates are good for this run anyway.
        var blocker = Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        await File.WriteAllTextAsync(blocker, "x");
        using var source = new ExchangeRateApiSource(Path.Combine(blocker, ExchangeRateApiSource.SavedFileName), new Handler(_ => Json(Answer)));

        var table = await source.DownloadAsync(CancellationToken.None);

        Assert.IsTrue(table.Contains("EUR"));
        File.Delete(blocker);
    }
}
