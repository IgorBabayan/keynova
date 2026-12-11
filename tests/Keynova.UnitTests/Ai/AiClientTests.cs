using System.Net;
using System.Text;
using System.Text.Json;
using Keynova.Application.Ai;
using Keynova.Application.Settings;
using Keynova.Infrastructure.Ai;

namespace Keynova.UnitTests.Ai;

/// <summary>Answers every request with a fixed status and body, and keeps what was sent.</summary>
internal sealed class ScriptedHandler(HttpStatusCode status, string body, string contentType = "text/event-stream") : HttpMessageHandler
{
    public HttpRequestMessage? Request { get; private set; }

    public string? RequestBody { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Request = request;
        RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
    }
}

[TestClass]
public sealed class AiClientTests
{
    private static readonly AiRequest OpenAIQuestion = new(AiProvider.OpenAI, "gpt-6-luna", "Why is the sky blue?", "Be brief.");
    private static readonly AiRequest AnthropicQuestion = new(AiProvider.Anthropic, "claude-haiku-5-5", "Why is the sky blue?", "Be brief.");

    private static async Task<string> AnswerAsync(HttpMessageHandler handler, AiRequest request)
    {
        using var client = new AiClient(handler);
        var text = new StringBuilder();
        await foreach (var piece in client.StreamAsync(request, "sk-test", CancellationToken.None))
        {
            text.Append(piece);
        }

        return text.ToString();
    }

    [TestMethod]
    public async Task OpenAI_StreamsTheResponsesApiTextDeltas()
    {
        var handler = new ScriptedHandler(HttpStatusCode.OK, """
            event: response.created
            data: {"type":"response.created","response":{"id":"r1"}}

            event: response.output_text.delta
            data: {"type":"response.output_text.delta","delta":"Rayleigh "}

            : a comment line
            event: response.output_text.delta
            data: {"type":"response.output_text.delta","delta":"scattering."}

            event: response.completed
            data: {"type":"response.completed","response":{"id":"r1"}}

            event: response.output_text.delta
            data: {"type":"response.output_text.delta","delta":"never read"}

            """.Replace("\r\n", "\n", StringComparison.Ordinal));

        Assert.AreEqual("Rayleigh scattering.", await AnswerAsync(handler, OpenAIQuestion));

        Assert.AreEqual(AiClient.OpenAIEndpoint, handler.Request!.RequestUri);
        Assert.AreEqual("Bearer sk-test", handler.Request.Headers.Authorization!.ToString());
        using var body = JsonDocument.Parse(handler.RequestBody!);
        var root = body.RootElement;
        Assert.AreEqual("gpt-6-luna", root.GetProperty("model").GetString());
        Assert.AreEqual("Be brief.", root.GetProperty("instructions").GetString());
        Assert.AreEqual("Why is the sky blue?", root.GetProperty("input").GetString());
        Assert.IsTrue(root.GetProperty("stream").GetBoolean());
        Assert.IsFalse(root.GetProperty("store").GetBoolean(), "the question isn't kept by the provider for later retrieval");
    }

    [TestMethod]
    public void FollowUps_SendTheEarlierExchangesAsMessages()
    {
        AiTurn[] history = [new("Why is the sky blue?", "Rayleigh scattering."), new("And sunsets?", "Longer path, more red.")];

        using var openAI = AiClient.OpenAIRequest(OpenAIQuestion with { Prompt = "Is it the same on Mars?", History = history }, "sk-test");
        using var anthropic = AiClient.AnthropicRequest(AnthropicQuestion with { Prompt = "Is it the same on Mars?", History = history }, "sk-ant");

        string[] expected = ["user:Why is the sky blue?", "assistant:Rayleigh scattering.", "user:And sunsets?", "assistant:Longer path, more red.", "user:Is it the same on Mars?"];
        using var openAIBody = JsonDocument.Parse(openAI.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        CollectionAssert.AreEqual(expected, Messages(openAIBody.RootElement.GetProperty("input")));
        Assert.AreEqual("Be brief.", openAIBody.RootElement.GetProperty("instructions").GetString());
        Assert.IsFalse(openAIBody.RootElement.GetProperty("store").GetBoolean(), "nothing is kept server-side for the conversation");

        using var anthropicBody = JsonDocument.Parse(anthropic.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        CollectionAssert.AreEqual(expected, Messages(anthropicBody.RootElement.GetProperty("messages")));
    }

    [TestMethod]
    public void ANewQuestion_IsSentAsBefore()
    {
        using var openAI = AiClient.OpenAIRequest(OpenAIQuestion with { History = [] }, "sk-test");
        using var body = JsonDocument.Parse(openAI.Content!.ReadAsStringAsync().GetAwaiter().GetResult());

        Assert.AreEqual(JsonValueKind.String, body.RootElement.GetProperty("input").ValueKind);
    }

    private static string[] Messages(JsonElement array) =>
        array.EnumerateArray().Select(m => m.GetProperty("role").GetString() + ":" + m.GetProperty("content").GetString()).ToArray();

    [TestMethod]
    public async Task Anthropic_StreamsTheMessagesApiTextDeltas()
    {
        var handler = new ScriptedHandler(HttpStatusCode.OK, """
            event: message_start
            data: {"type":"message_start","message":{"id":"m1"}}

            event: content_block_start
            data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

            event: ping
            data: {"type":"ping"}

            event: content_block_delta
            data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Short "}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"waves scatter."}}

            event: message_delta
            data: {"type":"message_delta","delta":{"stop_reason":"end_turn"}}

            event: message_stop
            data: {"type":"message_stop"}

            """.Replace("\r\n", "\n", StringComparison.Ordinal));

        Assert.AreEqual("Short waves scatter.", await AnswerAsync(handler, AnthropicQuestion));

        Assert.AreEqual(AiClient.AnthropicEndpoint, handler.Request!.RequestUri);
        Assert.AreEqual("sk-test", handler.Request.Headers.GetValues("x-api-key").Single());
        Assert.AreEqual(AiClient.AnthropicVersion, handler.Request.Headers.GetValues("anthropic-version").Single());
        Assert.IsNull(handler.Request.Headers.Authorization, "Anthropic takes the key in x-api-key only");
        using var body = JsonDocument.Parse(handler.RequestBody!);
        var root = body.RootElement;
        Assert.AreEqual("Be brief.", root.GetProperty("system").GetString());
        var message = root.GetProperty("messages")[0];
        Assert.AreEqual(("user", "Why is the sky blue?"), (message.GetProperty("role").GetString(), message.GetProperty("content").GetString()));
        Assert.AreEqual(AiClient.MaxOutputTokens, root.GetProperty("max_tokens").GetInt32());
    }

    [TestMethod]
    public async Task ACutOffAnswer_SaysSo()
    {
        var handler = new ScriptedHandler(HttpStatusCode.OK, "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"Long\"}}\n\n" +
            "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"max_tokens\"}}\n\nevent: message_stop\ndata: {}\n\n");

        StringAssert.EndsWith(await AnswerAsync(handler, AnthropicQuestion), "(The answer was cut off at its maximum length.)");
    }

    [TestMethod]
    public async Task ARejectedKey_IsUnauthorized_WithTheProvidersReason()
    {
        var handler = new ScriptedHandler(HttpStatusCode.Unauthorized, """{"error":{"message":"Incorrect API key provided.","type":"invalid_request_error"}}""", "application/json");

        var error = await Assert.ThrowsExactlyAsync<AiException>(() => AnswerAsync(handler, OpenAIQuestion));

        Assert.AreEqual(AiErrorKind.Unauthorized, error.Kind);
        StringAssert.Contains(error.Message, "OpenAI rejected the API key (Incorrect API key provided.)");
        Assert.IsFalse(error.Message.Contains("sk-test", StringComparison.Ordinal), "the key never appears in a message");
    }

    [TestMethod]
    [DataRow(HttpStatusCode.TooManyRequests, AiErrorKind.RateLimited, "limiting requests")]
    [DataRow(HttpStatusCode.NotFound, AiErrorKind.Failed, "Check the model name")]
    [DataRow(HttpStatusCode.InternalServerError, AiErrorKind.Failed, "answered 500")]
    public async Task OtherRefusals_AreExplained(HttpStatusCode status, AiErrorKind kind, string text)
    {
        var handler = new ScriptedHandler(status, "not json", "text/plain");

        var error = await Assert.ThrowsExactlyAsync<AiException>(() => AnswerAsync(handler, AnthropicQuestion));

        Assert.AreEqual(kind, error.Kind);
        StringAssert.Contains(error.Message, text);
    }

    [TestMethod]
    public async Task ErrorEvents_InTheStream_StopIt()
    {
        var anthropic = new ScriptedHandler(HttpStatusCode.OK, "event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}\n\n");
        var overloaded = await Assert.ThrowsExactlyAsync<AiException>(() => AnswerAsync(anthropic, AnthropicQuestion));
        Assert.AreEqual((AiErrorKind.RateLimited, "Overloaded"), (overloaded.Kind, overloaded.Message));

        var openAI = new ScriptedHandler(HttpStatusCode.OK, "event: response.failed\ndata: {\"type\":\"response.failed\",\"response\":{\"error\":{\"message\":\"The model failed.\"}}}\n\n");
        Assert.AreEqual("The model failed.", (await Assert.ThrowsExactlyAsync<AiException>(() => AnswerAsync(openAI, OpenAIQuestion))).Message);
    }

    [TestMethod]
    public async Task ServerSentEvents_JoinDataLines_AndIgnoreComments()
    {
        using var reader = new StringReader(": hello\nevent: a\ndata: one\ndata:two\n\ndata: three\n\nretry: 10\n");
        var events = new List<ServerSentEvent>();
        await foreach (var e in ServerSentEvents.ReadAsync(reader, TimeSpan.FromSeconds(5), CancellationToken.None))
        {
            events.Add(e);
        }

        CollectionAssert.AreEqual(new[] { new ServerSentEvent("a", "one\ntwo"), new ServerSentEvent(null, "three") }, events);
    }

    [TestMethod]
    public void OpenAI_EventsWithoutText_AreSkipped()
    {
        Assert.IsNull(AiClient.OpenAIPiece(new ServerSentEvent("response.in_progress", "{}")));
        Assert.AreEqual((string.Empty, true), AiClient.OpenAIPiece(new ServerSentEvent(null, "[DONE]"))!.Value);
    }
}
