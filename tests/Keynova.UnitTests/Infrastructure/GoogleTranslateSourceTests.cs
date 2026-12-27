using System.Net;
using System.Text;
using Keynova.Application.Translation;
using Keynova.Infrastructure.Translation;

namespace Keynova.UnitTests.Infrastructure;

[TestClass]
public sealed class GoogleTranslateSourceTests
{
    private const string Detected = """[["Привіт. Як справи?","en"]]""";
    private const string Named = """["Привіт"]""";

    private sealed class Handler(string answer, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") });
        }
    }

    [TestMethod]
    public async Task WithoutALanguage_GoogleDetectsIt()
    {
        var handler = new Handler(Detected);
        using var source = new GoogleTranslateSource(handler);

        var translation = await source.TranslateAsync(new TranslationRequest("Hello. How are you?", null, "uk"), CancellationToken.None);

        Assert.AreEqual(new Translation("Привіт. Як справи?", "en"), translation);
        Assert.AreEqual("https://translate.googleapis.com/translate_a/t?client=dict-chrome-ex&sl=auto&tl=uk&q=Hello.%20How%20are%20you%3F", handler.Requests.Single().AbsoluteUri);
    }

    [TestMethod]
    public async Task ANamedLanguage_IsSent_AndTheTextCantChangeTheRequest()
    {
        var handler = new Handler(Named);
        using var source = new GoogleTranslateSource(handler);

        var translation = await source.TranslateAsync(new TranslationRequest("a&tl=fr#b", "pl", "uk"), CancellationToken.None);

        Assert.AreEqual(new Translation("Привіт", "pl"), translation);
        StringAssert.EndsWith(handler.Requests.Single().AbsoluteUri, "&sl=pl&tl=uk&q=a%26tl%3Dfr%23b");
    }

    [TestMethod]
    public async Task ARefusal_KeepsTheStatus()
    {
        var handler = new Handler("<html>", HttpStatusCode.TooManyRequests);
        using var source = new GoogleTranslateSource(handler);

        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => source.TranslateAsync(new TranslationRequest("a", null, "uk"), CancellationToken.None));

        Assert.AreEqual(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.HasCount(1, handler.Requests, "a refused request isn't repeated");
    }

    [TestMethod]
    public async Task AnOversizedAnswer_IsRefused()
    {
        using var source = new GoogleTranslateSource(new Handler(new string(' ', GoogleTranslateSource.MaxResponseBytes + 1)));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => source.TranslateAsync(new TranslationRequest("a", null, "uk"), CancellationToken.None));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<html>")]
    [DataRow("{}")]
    [DataRow("[]")]
    [DataRow("[null,null,\"en\"]")]
    [DataRow("[[]]")]
    [DataRow("[[null,\"en\"]]")]
    [DataRow("[[\" \",\"en\"]]")]
    public void AnythingElse_IsRefused(string json) =>
        Assert.ThrowsExactly<FormatException>(() => GoogleTranslateSource.Parse(Encoding.UTF8.GetBytes(json)));

    [TestMethod]
    public void ThePage_ShowsTheSameTranslation()
    {
        using var source = new GoogleTranslateSource();

        Assert.AreEqual("https://translate.google.com/?sl=auto&tl=uk&text=a%26b&op=translate", source.PageFor(new TranslationRequest("a&b", null, "uk")).AbsoluteUri);
    }
}
