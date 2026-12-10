using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Keynova.Extensions.Abstractions;

namespace Keynova.Extensions.Hosting;

/// <summary>What an extension may ask Keynova to do for it. Each one is shown to the user before it's turned on.</summary>
public enum ExtensionPermission
{
    /// <summary>Put text on the clipboard.</summary>
    Clipboard,

    /// <summary>Open web links (http and https) in the browser.</summary>
    OpenUrls,
}

public enum ExtensionRuntime
{
    /// <summary>A program inside the extension's folder.</summary>
    Executable,

    /// <summary>A .NET assembly run with the dotnet host.</summary>
    Dotnet,

    Node,

    Python,
}

public enum CommandMode
{
    /// <summary>Runs straight away (like "Quit Keynova").</summary>
    Action,

    /// <summary>Opens a searchable list.</summary>
    List,

    /// <summary>Opens a detail page.</summary>
    Detail,

    /// <summary>Asks for input in a form, then runs.</summary>
    Form,
}

public sealed record ExtensionMain(ExtensionRuntime Runtime, string Path, IReadOnlyList<string> Arguments);

public sealed record ExtensionCommandManifest(
    string Id,
    string Title,
    string? Subtitle,
    string IconKey,
    IReadOnlyList<string> Keywords,
    CommandMode Mode,
    string? Placeholder,
    bool HidesLauncher,
    FormView? Form);

public sealed record ExtensionThemeManifest(string Id, string Name, bool IsDark, IReadOnlyDictionary<string, uint> Colors);

/// <summary>
/// An extension's <c>extension.json</c>: who it is, what it adds (commands, colour schemes), what it may ask for,
/// and, for extensions with commands, the program that answers them. Read without reflection and validated
/// strictly: anything unexpected makes the whole extension unusable, with the reason shown in Settings.
/// </summary>
public sealed partial record ExtensionManifest
{
    public const string FileName = "extension.json";
    public const int MaxFileBytes = 256 * 1024;

    /// <summary>Colour tokens a theme may set; everything else in Keynova keeps its own value.</summary>
    public static IReadOnlyList<string> ColorTokens { get; } =
    [
        "WindowBackground", "SurfaceBackground", "SelectedBackground", "HoverBackground", "Border",
        "PrimaryText", "SecondaryText", "MutedText", "Accent", "Error", "Success", "NoticeBackground", "SegmentBackground",
    ];

    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }

    public string? Description { get; init; }

    public string? Author { get; init; }

    public string? License { get; init; }

    public IReadOnlyList<ExtensionPermission> Permissions { get; init; } = [];

    public ExtensionMain? Main { get; init; }

    public IReadOnlyList<ExtensionCommandManifest> Commands { get; init; } = [];

    public IReadOnlyList<ExtensionThemeManifest> Themes { get; init; } = [];

    /// <summary>True when the extension starts a program (it has commands); themes alone never run anything.</summary>
    public bool RunsCode => Main is not null;

    /// <summary>
    /// What the user approves: the version, the program and the permissions. A change to any of them asks again.
    /// </summary>
    public string ApprovalFingerprint =>
        string.Join(';', Version, Main is { } main ? $"{main.Runtime}:{main.Path}" : "-", string.Join(',', Permissions.Select(PermissionName).Order(StringComparer.Ordinal)));

    public static string PermissionName(ExtensionPermission permission) => permission switch
    {
        ExtensionPermission.Clipboard => "clipboard",
        ExtensionPermission.OpenUrls => "open-urls",
        _ => throw new ArgumentOutOfRangeException(nameof(permission)),
    };

    public static string Describe(ExtensionPermission permission) => permission switch
    {
        ExtensionPermission.Clipboard => "Copy text to the clipboard",
        ExtensionPermission.OpenUrls => "Open web links in your browser",
        _ => permission.ToString(),
    };

    public static ExtensionManifest Load(string directory)
    {
        var path = System.IO.Path.Combine(directory, FileName);
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new ManifestException($"There's no {FileName}.");
        }

        if (info.Length > MaxFileBytes)
        {
            throw new ManifestException($"{FileName} is too large.");
        }

        return Parse(File.ReadAllBytes(path));
    }

    /// <exception cref="ManifestException">The manifest is malformed or asks for something Keynova doesn't allow.</exception>
    public static ExtensionManifest Parse(ReadOnlySpan<byte> json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json.ToArray(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 16 });
        }
        catch (JsonException ex)
        {
            throw new ManifestException($"{FileName} isn't valid JSON: {ex.Message}");
        }

        using (document)
        {
            var root = Object(document.RootElement, FileName);
            if (root.TryGetProperty("schemaVersion", out var schema) && (schema.ValueKind != JsonValueKind.Number || schema.GetInt32() != 1))
            {
                throw new ManifestException("schemaVersion must be 1.");
            }

            var id = RequiredString(root, "id");
            if (!IdPattern().IsMatch(id))
            {
                throw new ManifestException("id must be 3–64 lowercase letters, digits, dots or dashes, starting with a letter or digit.");
            }

            var version = RequiredString(root, "version");
            if (!VersionPattern().IsMatch(version))
            {
                throw new ManifestException("version must look like 1.2.3.");
            }

            var permissions = Strings(root, "permissions").Select(p => p switch
            {
                "clipboard" => ExtensionPermission.Clipboard,
                "open-urls" => ExtensionPermission.OpenUrls,
                _ => throw new ManifestException($"Unknown permission \"{p}\"."),
            }).Distinct().ToArray();

            var commands = Array(root, "commands").Select(ParseCommand).ToArray();
            if (commands.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() != commands.Length)
            {
                throw new ManifestException("Two commands have the same id.");
            }

            var themes = Array(root, "themes").Select(ParseTheme).ToArray();
            if (themes.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != themes.Length)
            {
                throw new ManifestException("Two themes have the same id.");
            }

            ExtensionMain? main = null;
            if (root.TryGetProperty("main", out var mainElement))
            {
                main = ParseMain(Object(mainElement, "main"));
            }

            if (commands.Length > 0 && main is null)
            {
                throw new ManifestException("Commands need a \"main\" program to answer them.");
            }

            if (commands.Length == 0 && themes.Length == 0)
            {
                throw new ManifestException("The extension adds nothing: no commands and no themes.");
            }

            return new ExtensionManifest
            {
                Id = id,
                Name = Limit(RequiredString(root, "name"), 80),
                Version = version,
                Description = OptionalString(root, "description") is { } description ? Limit(description, 400) : null,
                Author = OptionalString(root, "author") is { } author ? Limit(author, 80) : null,
                License = OptionalString(root, "license") is { } license ? Limit(license, 40) : null,
                Permissions = permissions,
                Main = main,
                Commands = commands,
                Themes = themes,
            };
        }
    }

    private static ExtensionMain ParseMain(JsonElement element)
    {
        var runtime = RequiredString(element, "runtime") switch
        {
            "executable" => ExtensionRuntime.Executable,
            "dotnet" => ExtensionRuntime.Dotnet,
            "node" => ExtensionRuntime.Node,
            "python" => ExtensionRuntime.Python,
            var other => throw new ManifestException($"Unknown runtime \"{other}\"; use executable, dotnet, node or python."),
        };
        var path = RequiredString(element, "path");
        if (System.IO.Path.IsPathRooted(path) || path.Split('/', '\\').Any(part => part is ".." or ""))
        {
            throw new ManifestException("main.path must be a relative path inside the extension's folder.");
        }

        return new ExtensionMain(runtime, path, Strings(element, "args"));
    }

    private static ExtensionCommandManifest ParseCommand(JsonElement element)
    {
        var command = Object(element, "command");
        var id = RequiredString(command, "id");
        if (!CommandIdPattern().IsMatch(id))
        {
            throw new ManifestException($"Command id \"{id}\" must be lowercase letters, digits and dashes.");
        }

        var mode = (OptionalString(command, "mode") ?? "action") switch
        {
            "action" => CommandMode.Action,
            "list" => CommandMode.List,
            "detail" => CommandMode.Detail,
            "form" => CommandMode.Form,
            var other => throw new ManifestException($"Command \"{id}\": unknown mode \"{other}\"."),
        };

        FormView? form = null;
        if (mode == CommandMode.Form)
        {
            if (!command.TryGetProperty("form", out var formElement))
            {
                throw new ManifestException($"Command \"{id}\" is a form but has no \"form\".");
            }

            form = ParseForm(Object(formElement, "form"), RequiredString(command, "title"));
        }

        return new ExtensionCommandManifest(
            id,
            Limit(RequiredString(command, "title"), 80),
            OptionalString(command, "subtitle") is { } subtitle ? Limit(subtitle, 120) : null,
            OptionalString(command, "icon") ?? "puzzle",
            Strings(command, "keywords").Take(20).Select(k => Limit(k, 40)).ToArray(),
            mode,
            OptionalString(command, "placeholder"),
            !command.TryGetProperty("hidesLauncher", out var hides) || hides.ValueKind != JsonValueKind.False,
            form);
    }

    internal static FormView ParseForm(JsonElement form, string fallbackTitle)
    {
        var fields = Array(form, "fields").Select(f =>
        {
            var field = Object(f, "field");
            var kind = (OptionalString(field, "type") ?? "text") switch
            {
                "text" => FormFieldKind.Text,
                "multiline" => FormFieldKind.MultilineText,
                "checkbox" => FormFieldKind.Checkbox,
                "dropdown" => FormFieldKind.Dropdown,
                var other => throw new ManifestException($"Unknown field type \"{other}\"."),
            };
            var options = Array(field, "options").Select(o =>
            {
                var option = Object(o, "option");
                return new FormOption(RequiredString(option, "value"), RequiredString(option, "label"));
            }).ToArray();
            if (kind == FormFieldKind.Dropdown && options.Length == 0)
            {
                throw new ManifestException("A dropdown field needs options.");
            }

            return new FormField
            {
                Id = RequiredString(field, "id"),
                Label = Limit(RequiredString(field, "label"), 80),
                Kind = kind,
                Placeholder = OptionalString(field, "placeholder"),
                DefaultValue = OptionalString(field, "default"),
                Required = field.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True,
                Options = options,
                Info = OptionalString(field, "info"),
            };
        }).ToArray();
        if (fields.Length is 0 or > 20 || fields.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count() != fields.Length)
        {
            throw new ManifestException("A form needs 1–20 fields with different ids.");
        }

        return new FormView(OptionalString(form, "title") ?? fallbackTitle, fields, OptionalString(form, "submitLabel") ?? "Submit");
    }

    private static ExtensionThemeManifest ParseTheme(JsonElement element)
    {
        var theme = Object(element, "theme");
        var id = RequiredString(theme, "id");
        if (!CommandIdPattern().IsMatch(id))
        {
            throw new ManifestException($"Theme id \"{id}\" must be lowercase letters, digits and dashes.");
        }

        var isDark = RequiredString(theme, "base") switch
        {
            "dark" => true,
            "light" => false,
            _ => throw new ManifestException($"Theme \"{id}\": base must be dark or light."),
        };

        var colors = new Dictionary<string, uint>(StringComparer.Ordinal);
        if (!theme.TryGetProperty("colors", out var colorsElement))
        {
            throw new ManifestException($"Theme \"{id}\" has no colors.");
        }

        foreach (var property in Object(colorsElement, "colors").EnumerateObject())
        {
            if (!ColorTokens.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new ManifestException($"Theme \"{id}\": unknown colour \"{property.Name}\".");
            }

            colors[property.Name] = ParseColor(property.Value.GetString(), id, property.Name);
        }

        if (!colors.ContainsKey("WindowBackground") || !colors.ContainsKey("PrimaryText"))
        {
            throw new ManifestException($"Theme \"{id}\" needs at least WindowBackground and PrimaryText.");
        }

        return new ExtensionThemeManifest(id, Limit(RequiredString(theme, "name"), 60), isDark, colors);
    }

    /// <summary>#RRGGBB or #AARRGGBB → 0xAARRGGBB.</summary>
    public static uint ParseColor(string? value, string theme, string token)
    {
        if (value is { Length: 7 or 9 } && value[0] == '#'
            && uint.TryParse(value.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
        {
            return value.Length == 7 ? 0xFF000000u | parsed : parsed;
        }

        throw new ManifestException($"Theme \"{theme}\": {token} must be a colour like #1E1E2E.");
    }

    private static JsonElement Object(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object ? element : throw new ManifestException($"\"{name}\" must be an object.");

    private static IEnumerable<JsonElement> Array(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var array))
        {
            return [];
        }

        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 200)
        {
            throw new ManifestException($"\"{name}\" must be a list of at most 200 entries.");
        }

        return array.EnumerateArray().ToArray();
    }

    private static string[] Strings(JsonElement parent, string name) =>
        Array(parent, name).Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new ManifestException($"\"{name}\" must be a list of text.")).ToArray();

    private static string RequiredString(JsonElement parent, string name) =>
        OptionalString(parent, name) is { Length: > 0 } value ? value : throw new ManifestException($"\"{name}\" is missing.");

    private static string? OptionalString(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : throw new ManifestException($"\"{name}\" must be text.");
    }

    private static string Limit(string value, int length) => value.Length <= length ? value : value[..length];

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{2,63}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,47}$")]
    private static partial Regex CommandIdPattern();

    [GeneratedRegex(@"^\d{1,5}\.\d{1,5}\.\d{1,5}([-+][0-9A-Za-z.-]{1,40})?$")]
    private static partial Regex VersionPattern();
}

public sealed class ManifestException(string message) : Exception(message);
