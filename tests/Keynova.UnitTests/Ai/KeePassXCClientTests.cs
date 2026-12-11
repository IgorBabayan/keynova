using System.Text;
using System.Text.Json.Nodes;
using Keynova.Application.Ai;
using Keynova.Application.Settings;
using Keynova.Infrastructure.Ai;

namespace Keynova.UnitTests.Ai;

[TestClass]
public sealed class NaClTests
{
    private static readonly byte[] AliceSecret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static readonly byte[] BobSecret = Enumerable.Range(101, 32).Select(i => (byte)i).ToArray();
    private static readonly byte[] Nonce = Enumerable.Range(200, 24).Select(i => (byte)i).ToArray();

    // Made with libsodium (PyNaCl): crypto_box_easy(Message, Nonce, public key of BobSecret, AliceSecret).
    private static readonly byte[] Message = Convert.FromBase64String(
        "eyJhY3Rpb24iOiJnZXQtbG9naW5zIiwidXJsIjoiaHR0cHM6Ly9hcGkub3BlbmFpLmNvbSJ9IOKckyAAAQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyAhIiMkJSYnKCkqKywtLi8wMTIzNDU2Nzg5Ojs8PT4/QEFCQ0RFRkdISUpLTE1OT1BRUlNUVVZXWFlaW1xdXl9gYWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXp7fH1+f4CBgoOEhYaHiImKi4yNjo+QkZKTlJU=");

    private static readonly byte[] Expected = Convert.FromBase64String(
        "znYSqIcKkMgE9i78yoOs8r2YUzaa0HS8EYMARIZ6UH8dm87E1BD63xvX1+/3Q9tEXLK8xssYlaH3nv9D/Bd9PGmWYglzrIX1JQcVBrBD5j+8HQLFUXp5LwfmP9mjrQon7T+jQFslR/uLzoc0cSd1wNS8u2mL7Qis9HgEIPpDuN2MGB54BtMwNv127NnW7cmlhR5EpIVPFWPmwVkM7nEoF1eexfhTbqI1pek3rUuIeCcEgM6M/Xalr8HgzuTbzgAM7Ph9RS0h6Pp2RxsXFpzYjLiokMzkEH1gDUDQ6TWPYSWe");

    [TestMethod]
    public void PublicKeys_MatchLibsodium()
    {
        Assert.AreEqual("07a37cbc142093c8b755dc1b10e86cb426374ad16aa853ed0bdfc0b2b86d1c7c", Convert.ToHexStringLower(NaCl.PublicKey(AliceSecret)));
        Assert.AreEqual("5714769d116bf76436ae74bc793d2c30ad1903c59ac5273805c7e2698b410c36", Convert.ToHexStringLower(NaCl.PublicKey(BobSecret)));
        Assert.AreEqual(
            "72da8bbbf5a0760cea2a1d1f2c5f19d54f292f8e7a1dd292b7a86a567ceabc69",
            Convert.ToHexStringLower(NaCl.SharedKey(NaCl.PublicKey(BobSecret), AliceSecret)));
    }

    [TestMethod]
    public void Boxes_MatchLibsodium_AndOpenOnTheOtherSide()
    {
        var box = NaCl.Box(Message, Nonce, NaCl.PublicKey(BobSecret), AliceSecret);

        CollectionAssert.AreEqual(Expected, box);
        CollectionAssert.AreEqual(Message, NaCl.Open(box, Nonce, NaCl.PublicKey(AliceSecret), BobSecret));
    }

    [TestMethod]
    public void TamperedBoxes_DontOpen()
    {
        var box = NaCl.Box("secret"u8, Nonce, NaCl.PublicKey(BobSecret), AliceSecret);
        box[^1] ^= 1;

        Assert.IsNull(NaCl.Open(box, Nonce, NaCl.PublicKey(AliceSecret), BobSecret));
        Assert.IsNull(NaCl.Open(new byte[3], Nonce, NaCl.PublicKey(AliceSecret), BobSecret));

        var (_, stranger) = NaCl.CreateKeyPair();
        Assert.IsNull(NaCl.Open(NaCl.Box("x"u8, Nonce, NaCl.PublicKey(BobSecret), AliceSecret), Nonce, NaCl.PublicKey(AliceSecret), stranger));
    }

    [TestMethod]
    public void EmptyAndMultiBlockMessages_RoundTrip()
    {
        var (bobPublic, bobSecret) = NaCl.CreateKeyPair();
        var (alicePublic, aliceSecret) = NaCl.CreateKeyPair();
        foreach (var length in new[] { 0, 1, 31, 32, 33, 63, 64, 65, 1000 })
        {
            var message = Enumerable.Range(0, length).Select(i => (byte)(i * 7)).ToArray();
            var box = NaCl.Box(message, Nonce, bobPublic, aliceSecret);
            Assert.HasCount(length + NaCl.MacBytes, box);
            CollectionAssert.AreEqual(message, NaCl.Open(box, Nonce, alicePublic, bobSecret), $"{length} bytes");
        }
    }

    [TestMethod]
    public void Nonces_IncrementLittleEndian()
    {
        CollectionAssert.AreEqual(new byte[] { 1, 0, 0 }, NaCl.Increment([0, 0, 0]));
        CollectionAssert.AreEqual(new byte[] { 0, 0, 1 }, NaCl.Increment([255, 255, 0]));
        CollectionAssert.AreEqual(new byte[] { 0, 0 }, NaCl.Increment([255, 255]), "wraps around");
    }
}

/// <summary>A KeePassXC browser server in memory: answers the protocol over a stream, the way KeePassXC does.</summary>
internal sealed class FakeKeePassXCServer : Stream
{
    private readonly (byte[] Public, byte[] Secret) _keys = NaCl.CreateKeyPair();
    private readonly Queue<byte> _outgoing = new();
    private readonly SemaphoreSlim _available = new(0);
    private byte[]? _clientKey;

    public Dictionary<string, string> Associations { get; } = [];

    public Dictionary<string, string> Passwords { get; } = [];

    public List<string> Actions { get; } = [];

    public bool Locked { get; set; }

    public bool TamperNonce { get; set; }

    public bool Deny { get; set; }

    /// <summary>Sends a "database-locked" notice before every answer, which the client must skip.</summary>
    public bool Chatty { get; set; }

    public string AssociationName { get; set; } = "Keynova laptop";

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await _available.WaitAsync(cancellationToken);
        lock (_outgoing)
        {
            // Hand out at most 7 bytes at a time: messages arrive split, as they may from a socket.
            var count = Math.Min(Math.Min(buffer.Length, 7), _outgoing.Count);
            for (var i = 0; i < count; i++)
            {
                buffer.Span[i] = _outgoing.Dequeue();
            }

            if (_outgoing.Count > 0)
            {
                _available.Release();
            }

            return count;
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
        var request = (JsonObject)JsonNode.Parse(buffer.AsSpan(offset, count))!;
        var action = request["action"]!.GetValue<string>();
        Actions.Add(action);
        if (Chatty)
        {
            Send(new JsonObject { ["action"] = "database-locked" });
        }

        var nonce = Convert.FromBase64String(request["nonce"]!.GetValue<string>());
        var replyNonce = TamperNonce ? nonce : NaCl.Increment(nonce);
        if (action == "change-public-keys")
        {
            _clientKey = Convert.FromBase64String(request["publicKey"]!.GetValue<string>());
            Send(new JsonObject
            {
                ["action"] = action,
                ["version"] = "2.7.10",
                ["publicKey"] = Convert.ToBase64String(_keys.Public),
                ["nonce"] = Convert.ToBase64String(replyNonce),
                ["success"] = "true",
            });
            return;
        }

        var plain = NaCl.Open(Convert.FromBase64String(request["message"]!.GetValue<string>()), nonce, _clientKey!, _keys.Secret)
            ?? throw new InvalidOperationException("The client's box didn't open.");
        var inner = (JsonObject)JsonNode.Parse(plain)!;
        Assert.AreEqual(action, inner["action"]!.GetValue<string>());
        if (Locked)
        {
            Assert.AreEqual("true", request["triggerUnlock"]?.GetValue<string>(), "asks KeePassXC to show its unlock dialog");
            Send(new JsonObject { ["action"] = action, ["errorCode"] = "1", ["error"] = "Database not opened" });
            Locked = false;
            Send(new JsonObject { ["action"] = "database-unlocked" });
            return;
        }

        if (Deny)
        {
            Send(new JsonObject { ["action"] = action, ["errorCode"] = 6, ["error"] = "Action cancelled or denied" });
            return;
        }

        JsonObject answer;
        if (action == "associate")
        {
            Associations[AssociationName] = inner["idKey"]!.GetValue<string>();
            Assert.AreEqual(Convert.ToBase64String(_clientKey!), inner["key"]!.GetValue<string>());
            answer = new JsonObject { ["hash"] = "db", ["version"] = "2.7.10", ["success"] = "true", ["id"] = AssociationName };
        }
        else
        {
            var key = (JsonObject)inner["keys"]![0]!;
            var known = Associations.TryGetValue(key["id"]!.GetValue<string>(), out var idKey) && idKey == key["key"]!.GetValue<string>();
            if (!known || !Passwords.TryGetValue(inner["url"]!.GetValue<string>(), out var password))
            {
                Send(new JsonObject { ["action"] = action, ["errorCode"] = 15, ["error"] = "No logins found" });
                return;
            }

            answer = new JsonObject
            {
                ["count"] = 1,
                ["entries"] = new JsonArray(new JsonObject { ["login"] = string.Empty, ["name"] = "API", ["password"] = password, ["uuid"] = "1" }),
                ["success"] = "true",
            };
        }

        answer["nonce"] = Convert.ToBase64String(replyNonce);
        Send(new JsonObject
        {
            ["action"] = action,
            ["message"] = Convert.ToBase64String(NaCl.Box(Encoding.UTF8.GetBytes(answer.ToJsonString()), replyNonce, _clientKey!, _keys.Secret)),
            ["nonce"] = Convert.ToBase64String(replyNonce),
        });
    }

    private void Send(JsonObject message)
    {
        lock (_outgoing)
        {
            var wasEmpty = _outgoing.Count == 0;
            foreach (var b in Encoding.UTF8.GetBytes(message.ToJsonString()))
            {
                _outgoing.Enqueue(b);
            }

            if (wasEmpty)
            {
                _available.Release();
            }
        }
    }
}

[TestClass]
public sealed class KeePassXCClientTests
{
    private static KeePassXCClient ClientFor(FakeKeePassXCServer server) => new(_ => Task.FromResult<Stream>(server));

    [TestMethod]
    public async Task Connecting_RegistersKeynova_UnderTheNameTheUserGives()
    {
        var server = new FakeKeePassXCServer { AssociationName = "Igor's Keynova" };

        var association = await ClientFor(server).AssociateAsync(CancellationToken.None);

        Assert.AreEqual("Igor's Keynova", association.Id);
        Assert.AreEqual(server.Associations["Igor's Keynova"], association.Key);
        CollectionAssert.AreEqual(new[] { "change-public-keys", "associate" }, server.Actions);
    }

    [TestMethod]
    public async Task ThePasswordOfTheMatchingEntry_IsTheKey()
    {
        var server = new FakeKeePassXCServer { Chatty = true };
        var association = await ClientFor(server).AssociateAsync(CancellationToken.None);
        server.Passwords["https://api.openai.com"] = "sk-in-keepass";

        Assert.AreEqual("sk-in-keepass", await ClientFor(server).GetPasswordAsync("https://api.openai.com", association, CancellationToken.None));
        Assert.IsNull(await ClientFor(server).GetPasswordAsync("https://api.anthropic.com", association, CancellationToken.None), "no entry for that URL");
    }

    [TestMethod]
    public async Task ARemovedConnection_FindsNothing()
    {
        var server = new FakeKeePassXCServer();
        server.Passwords["https://api.openai.com"] = "sk";

        var stale = new KeePassXCAssociation { Id = "gone", Key = Convert.ToBase64String(new byte[32]) };

        Assert.IsNull(await ClientFor(server).GetPasswordAsync("https://api.openai.com", stale, CancellationToken.None));
    }

    [TestMethod]
    public async Task ALockedDatabase_IsUnlockedInKeePassXC_ThenAskedAgain()
    {
        var server = new FakeKeePassXCServer();
        var association = await ClientFor(server).AssociateAsync(CancellationToken.None);
        server.Passwords["https://api.openai.com"] = "sk-after-unlock";
        server.Locked = true;

        Assert.AreEqual("sk-after-unlock", await ClientFor(server).GetPasswordAsync("https://api.openai.com", association, CancellationToken.None));
        Assert.AreEqual(2, server.Actions.Count(a => a == "get-logins"));
    }

    [TestMethod]
    public async Task Refusals_AreExplained()
    {
        var server = new FakeKeePassXCServer { Deny = true };

        var error = await Assert.ThrowsExactlyAsync<KeePassXCException>(() => ClientFor(server).AssociateAsync(CancellationToken.None));

        StringAssert.Contains(error.Message, "cancelled or denied");
    }

    [TestMethod]
    public async Task AnswersToADifferentNonce_AreRejected()
    {
        var server = new FakeKeePassXCServer { TamperNonce = true };

        var error = await Assert.ThrowsExactlyAsync<KeePassXCException>(() => ClientFor(server).AssociateAsync(CancellationToken.None));

        StringAssert.Contains(error.Message, "didn't match");
    }

    [TestMethod]
    public async Task WhenKeePassXCIsntRunning_TheUserIsToldHowToFixIt()
    {
        var client = new KeePassXCClient(_ => Task.FromException<Stream>(new IOException("No such file")));

        var error = await Assert.ThrowsExactlyAsync<KeePassXCException>(() => client.AssociateAsync(CancellationToken.None));

        StringAssert.Contains(error.Message, "Browser Integration");
    }

    [TestMethod]
    public async Task EntriesAreFoundByUrl_OnlyForRealUrls()
    {
        var client = ClientFor(new FakeKeePassXCServer());

        await Assert.ThrowsExactlyAsync<KeePassXCException>(() => client.GetPasswordAsync("openai", new KeePassXCAssociation { Id = "a", Key = "b" }, CancellationToken.None));
    }

    [TestMethod]
    public void TheSocket_IsLookedForWhereKeePassXCPutsIt()
    {
        var paths = KeePassXCClient.SocketPaths("/run/user/1000", "/tmp").ToArray();

        CollectionAssert.AreEqual(
            new[]
            {
                Path.Combine("/run/user/1000", "app", "org.keepassxc.KeePassXC", KeePassXCClient.ServerName),
                Path.Combine("/run/user/1000", KeePassXCClient.ServerName),
                Path.Combine("/tmp", KeePassXCClient.ServerName),
            },
            paths);
        CollectionAssert.AreEqual(new[] { Path.Combine("/tmp", KeePassXCClient.ServerName) }, KeePassXCClient.SocketPaths(null, "/tmp").ToArray());
    }
}
