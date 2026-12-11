using System.Text.Json;
using Keynova.Application.Reminders;

namespace Keynova.Infrastructure.Reminders;

/// <summary>
/// Timers and reminders in a small JSON file in the data folder. Written next to the old file and moved over it, so a
/// crash never leaves half a file; entries that can't be read are skipped.
/// </summary>
public sealed class JsonReminderStore(string path) : IReminderStore
{
    public const string FileName = "reminders.json";

    public JsonReminderStore(AppPaths paths)
        : this(Path.Combine(paths.DataDirectory, FileName))
    {
    }

    public async Task<IReadOnlyList<Reminder>> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Parse(bytes);
    }

    public async Task SaveAsync(IReadOnlyList<Reminder> reminders, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + ".tmp";
        await File.WriteAllBytesAsync(temporary, Serialize(reminders), cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    public static byte[] Serialize(IReadOnlyList<Reminder> reminders)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("reminders");
            foreach (var reminder in reminders)
            {
                writer.WriteStartObject();
                writer.WriteString("id", reminder.Id);
                writer.WriteString("kind", reminder.Kind == ReminderKind.Timer ? "timer" : "reminder");
                writer.WriteString("message", reminder.Message);
                writer.WriteString("dueAt", reminder.DueAt.ToUniversalTime());
                writer.WriteString("createdAt", reminder.CreatedAt.ToUniversalTime());
                writer.WriteBoolean("ringing", reminder.IsRinging);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <exception cref="FormatException">The file isn't a reminders file at all.</exception>
    public static IReadOnlyList<Reminder> Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            using var document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("reminders", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("Not a reminders file.");
            }

            var result = new List<Reminder>();
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object
                    && Text(item, "id") is { Length: > 0 } id
                    && Text(item, "message") is { Length: > 0 } message
                    && item.TryGetProperty("dueAt", out var due) && due.ValueKind == JsonValueKind.String && due.TryGetDateTimeOffset(out var dueAt)
                    && item.TryGetProperty("createdAt", out var created) && created.ValueKind == JsonValueKind.String && created.TryGetDateTimeOffset(out var createdAt))
                {
                    var kind = Text(item, "kind") == "timer" ? ReminderKind.Timer : ReminderKind.Reminder;
                    var ringing = item.TryGetProperty("ringing", out var r) && r.ValueKind == JsonValueKind.True;
                    result.Add(new Reminder(id, kind, message, dueAt, createdAt, ringing));
                }
            }

            return result;
        }
        catch (JsonException ex)
        {
            throw new FormatException("The reminders file couldn't be read.", ex);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
