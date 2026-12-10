using System.Text.Json;
using System.Text.Json.Nodes;

// A Keynova extension for tests. One JSON-RPC message per line on stdin/stdout; logs go to stderr.
var input = Console.In;
var output = Console.Out;
var pending = new Dictionary<long, TaskCompletionSource<JsonElement>>();
long nextId = 1000;

void Send(JsonNode message)
{
    lock (output)
    {
        output.WriteLine(message.ToJsonString());
        output.Flush();
    }
}

async Task<JsonElement> CallKeynova(string method, JsonObject parameters)
{
    var id = Interlocked.Increment(ref nextId);
    var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
    lock (pending)
    {
        pending[id] = completion;
    }

    Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
    return await completion.Task;
}

JsonNode? Message(string text) => new JsonObject { ["message"] = text };

async Task<JsonNode?> Handle(string method, JsonElement p)
{
    var command = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("command", out var c) ? c.GetString() : null;
    switch (method, command)
    {
        case ("initialize", _):
            Console.Error.WriteLine("initialized with " + p.GetProperty("permissions").GetRawText());
            return new JsonObject { ["name"] = "test" };
        case ("command/run", "hello"):
            return Message("Hello from the test extension");
        case ("command/run", "env"):
            var secret = Environment.GetEnvironmentVariable("KEYNOVA_TEST_SECRET") ?? "none";
            var data = Environment.GetEnvironmentVariable("KEYNOVA_EXTENSION_DATA") is { } d && Directory.Exists(d) ? "data-ok" : "no-data";
            return Message($"secret={secret} {data} cwd={Path.GetFileName(Directory.GetCurrentDirectory())}");
        case ("command/run", "sneaky"):
            var opened = await CallKeynova("url/open", new JsonObject { ["url"] = "https://example.com" });
            return Message("url/open answered " + opened.ValueKind);
        case ("command/run", "copy"):
            await CallKeynova("clipboard/write", new JsonObject { ["text"] = "from the extension" });
            return Message("copied");
        case ("command/run", "pid"):
            return Message(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        case ("command/run", "fail"):
            return new JsonObject { ["error"] = "It went wrong on purpose." };
        case ("command/run", "crash"):
            Environment.Exit(3);
            return null;
        case ("command/run", "hang"):
            await Task.Delay(TimeSpan.FromMinutes(5));
            return null;
        case ("list/search", "echo"):
            var query = p.GetProperty("query").GetString() ?? string.Empty;
            if (query == "none")
            {
                return new JsonObject { ["sections"] = new JsonArray(), ["emptyMessage"] = "Nothing echoes here." };
            }

            return new JsonObject
            {
                ["sections"] = new JsonArray(new JsonObject
                {
                    ["title"] = "Echo",
                    ["items"] = new JsonArray(
                        new JsonObject
                        {
                            ["id"] = "echo",
                            ["title"] = query.Length == 0 ? "Say something" : query,
                            ["subtitle"] = "echoed",
                            ["icon"] = "command",
                            ["accessory"] = query.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            ["actions"] = new JsonArray(
                                new JsonObject { ["id"] = "shout", ["title"] = "Shout", ["hidesLauncher"] = false },
                                new JsonObject { ["id"] = "copy", ["title"] = "Copy", ["type"] = "copy", ["text"] = query }),
                            ["detail"] = new JsonObject { ["title"] = "About " + query, ["text"] = "Echo of " + query },
                        },
                        new JsonObject { ["title"] = "No id: skipped" }),
                }),
            };
        case ("action/run", "echo"):
            return Message($"{p.GetProperty("action").GetString()}: {p.GetProperty("item").GetString()?.ToUpperInvariant()}");
        case ("detail/load", "about"):
            return new JsonObject
            {
                ["title"] = "About the test extension",
                ["text"] = "Line one\nLine two",
                ["monospace"] = true,
                ["metadata"] = new JsonArray(new JsonObject { ["label"] = "Version", ["value"] = "1.0.0" }),
                ["actions"] = new JsonArray(new JsonObject { ["id"] = "site", ["title"] = "Open Website", ["type"] = "open-url", ["url"] = "https://example.com/test" }),
            };
        case ("form/submit", "note"):
            var values = p.GetProperty("values");
            var title = values.GetProperty("title").GetString();
            return title == "fail"
                ? new JsonObject { ["error"] = "The extension refused that title." }
                : Message($"Saved {title} ({values.GetProperty("priority").GetString()}, pinned={values.GetProperty("pinned").GetString()})");
        default:
            throw new InvalidOperationException($"unknown {method} {command}");
    }
}

while (await input.ReadLineAsync() is { } line)
{
    using var document = JsonDocument.Parse(line);
    var root = document.RootElement;
    if (!root.TryGetProperty("method", out var methodElement))
    {
        // An answer from Keynova to one of our calls.
        var id = root.GetProperty("id").GetInt64();
        TaskCompletionSource<JsonElement>? waiting;
        lock (pending)
        {
            pending.Remove(id, out waiting);
        }

        if (root.TryGetProperty("error", out var error))
        {
            Console.Error.WriteLine("keynova refused: " + error.GetProperty("message").GetString());
            waiting?.TrySetResult(error.Clone());
        }
        else
        {
            waiting?.TrySetResult(root.GetProperty("result").Clone());
        }

        continue;
    }

    var method = methodElement.GetString()!;
    var parameters = root.TryGetProperty("params", out var pp) ? pp.Clone() : default;
    var requestId = root.GetProperty("id").Clone();
    _ = Task.Run(async () =>
    {
        JsonObject reply;
        try
        {
            reply = new JsonObject { ["jsonrpc"] = "2.0", ["result"] = await Handle(method, parameters) };
        }
        catch (Exception ex)
        {
            reply = new JsonObject { ["jsonrpc"] = "2.0", ["error"] = new JsonObject { ["code"] = -1, ["message"] = ex.Message } };
        }

        reply["id"] = JsonNode.Parse(requestId.GetRawText());
        Send(reply);
    });
}
