using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using Keynova.Application.Instance;

namespace Keynova.Infrastructure.Instance;

internal sealed record WireRequest(int Version, InstanceAction Action, string? Argument);

internal sealed record WireReply(bool Ok, string? Message);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(WireRequest))]
[JsonSerializable(typeof(WireReply))]
internal sealed partial class InstanceJsonContext : JsonSerializerContext;

/// <summary>Length-prefixed UTF-8 JSON messages. Small, versioned and size-capped.</summary>
internal static class InstanceProtocol
{
    public const int Version = 1;
    public const int MaxMessageBytes = 16 * 1024;

    public static async Task WriteAsync<T>(Stream stream, T message, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, type);
        if (payload.Length > MaxMessageBytes)
        {
            throw new InvalidDataException("Message is too large.");
        }

        var buffer = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, payload.Length);
        payload.CopyTo(buffer, 4);
        await stream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns null for malformed or oversized messages.</summary>
    public static async Task<T?> ReadAsync<T>(Stream stream, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken cancellationToken)
        where T : class
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxMessageBytes)
        {
            return null;
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize(payload, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
