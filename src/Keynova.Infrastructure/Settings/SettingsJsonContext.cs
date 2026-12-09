using System.Text.Json.Serialization;
using Keynova.Application.Settings;

namespace Keynova.Infrastructure.Settings;

// Source-generated serialization: no reflection at startup.
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(KeynovaSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
