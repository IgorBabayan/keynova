using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keynova.Application.Settings;

// Source-generated serialization: no reflection at startup.
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(KeynovaSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>The settings file format, shared by the settings store and export/import.</summary>
public static class SettingsJson
{
    // Relaxed escaping keeps the file readable ("Alt+Space", not "Alt+Space"); it is never embedded in HTML.
    private static readonly SettingsJsonContext Context = new(new JsonSerializerOptions(SettingsJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static System.Text.Json.Serialization.Metadata.JsonTypeInfo<KeynovaSettings> TypeInfo => Context.KeynovaSettings;

    public static string Serialize(KeynovaSettings settings) => JsonSerializer.Serialize(settings, Context.KeynovaSettings);

    /// <summary>Parses settings JSON; returns null when the content is not valid settings.</summary>
    public static KeynovaSettings? Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, Context.KeynovaSettings)?.Normalize();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
