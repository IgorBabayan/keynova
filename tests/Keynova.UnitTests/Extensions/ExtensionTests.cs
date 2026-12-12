using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Keynova.Application.Commands;
using Keynova.Application.Extensions;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.Hosting;
using Keynova.Presentation.Services;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Extensions;

[TestClass]
public sealed class ManifestTests
{
    private const string Full = """
        {
          // Comments and trailing commas are allowed.
          "schemaVersion": 1,
          "id": "com.example.weather",
          "name": "Weather",
          "version": "0.3.1",
          "description": "Forecasts.",
          "author": "Example Co.",
          "permissions": ["open-urls", "clipboard"],
          "main": { "runtime": "node", "path": "dist/main.js", "args": ["--quiet"] },
          "commands": [
            { "id": "today", "title": "Weather Today", "keywords": ["forecast"], "icon": "globe" },
            { "id": "cities", "title": "Cities", "mode": "list", "hidesLauncher": false },
            { "id": "add", "title": "Add City", "mode": "form", "form": { "fields": [ { "id": "name", "label": "Name", "required": true } ] } },
          ],
          "themes": [ { "id": "sky", "name": "Sky", "base": "light", "colors": { "WindowBackground": "#EEF6FF", "PrimaryText": "#102030", "Accent": "#800080FF" } } ]
        }
        """;

    private static ExtensionManifest Parse(string json) => ExtensionManifest.Parse(Encoding.UTF8.GetBytes(json));

    [TestMethod]
    public void AFullManifest_IsRead()
    {
        var manifest = Parse(Full);

        Assert.AreEqual(("com.example.weather", "Weather", "0.3.1", "Example Co."), (manifest.Id, manifest.Name, manifest.Version, manifest.Author));
        CollectionAssert.AreEqual(new[] { ExtensionPermission.OpenUrls, ExtensionPermission.Clipboard }, manifest.Permissions.ToArray());
        Assert.AreEqual(new ExtensionMain(ExtensionRuntime.Node, "dist/main.js", ["--quiet"]).Path, manifest.Main!.Path);
        Assert.IsTrue(manifest.RunsCode);
        Assert.AreEqual(CommandMode.Action, manifest.Commands[0].Mode);
        Assert.AreEqual("globe", manifest.Commands[0].IconKey);
        Assert.IsFalse(manifest.Commands[1].HidesLauncher);
        Assert.AreEqual("Add City", manifest.Commands[2].Form!.Title, "the command title by default");
        Assert.IsTrue(manifest.Commands[2].Form!.Fields.Single().Required);
        Assert.AreEqual(0xFF102030u, manifest.Themes.Single().Colors["PrimaryText"]);
        Assert.AreEqual(0x800080FFu, manifest.Themes.Single().Colors["Accent"], "#AARRGGBB keeps its alpha");
        Assert.IsFalse(manifest.Themes.Single().IsDark);
    }

    [TestMethod]
    public void TheApprovalFingerprint_CoversVersionProgramAndPermissions()
    {
        var manifest = Parse(Full);

        Assert.AreEqual("0.3.1;Node:dist/main.js;clipboard,open-urls", manifest.ApprovalFingerprint);
        Assert.AreNotEqual(manifest.ApprovalFingerprint, Parse(Full.Replace("\"open-urls\", ", string.Empty, StringComparison.Ordinal)).ApprovalFingerprint);
        Assert.AreNotEqual(manifest.ApprovalFingerprint, Parse(Full.Replace("0.3.1", "0.3.2", StringComparison.Ordinal)).ApprovalFingerprint);
    }

    [TestMethod]
    [DataRow("""{ "id": "Bad Id", "name": "x", "version": "1.0.0", "themes": [] }""", "id must be")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "one", "themes": [] }""", "version must")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0" }""", "adds nothing")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "commands": [ { "id": "a", "title": "A" } ] }""", "need a \"main\"")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "permissions": ["network"], "themes": [] }""", "Unknown permission")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "main": { "runtime": "dotnet", "path": "../evil.dll" }, "commands": [ { "id": "a", "title": "A" } ] }""", "inside the extension's folder")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "main": { "runtime": "dotnet", "path": "/usr/bin/evil" }, "commands": [ { "id": "a", "title": "A" } ] }""", "inside the extension's folder")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "main": { "runtime": "bash", "path": "x.sh" }, "commands": [ { "id": "a", "title": "A" } ] }""", "Unknown runtime")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "main": { "runtime": "dotnet", "path": "x.dll" }, "commands": [ { "id": "a", "title": "A" }, { "id": "a", "title": "B" } ] }""", "same id")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "main": { "runtime": "dotnet", "path": "x.dll" }, "commands": [ { "id": "a", "title": "A", "mode": "form" } ] }""", "has no \"form\"")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "themes": [ { "id": "t", "name": "T", "base": "dark", "colors": { "WindowBackground": "#000000", "PrimaryText": "#FFFFFF", "FontSize": "#000000" } } ] }""", "unknown colour")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "themes": [ { "id": "t", "name": "T", "base": "dark", "colors": { "WindowBackground": "black", "PrimaryText": "#FFFFFF" } } ] }""", "must be a colour")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "themes": [ { "id": "t", "name": "T", "base": "dark", "colors": { "WindowBackground": "#000000" } } ] }""", "needs at least")]
    [DataRow("""{ "id": "abc", "name": "x", "version": "1.0.0", "themes": [ { "id": "t", "name": "T", "base": "dark" } ] }""", "has no colors")]
    [DataRow("""[1, 2]""", "must be an object")]
    [DataRow("""{ "id": 5 }""", "must be text")]
    [DataRow("""not json""", "isn't valid JSON")]
    public void BadManifests_AreRejected_WithAReason(string json, string reason)
    {
        var problem = Assert.ThrowsExactly<ManifestException>(() => Parse(json));

        StringAssert.Contains(problem.Message, reason);
    }

    [TestMethod]
    public void Permissions_AreDescribedInPlainWords()
    {
        Assert.AreEqual("Copy text to the clipboard", ExtensionManifest.Describe(ExtensionPermission.Clipboard));
        Assert.AreEqual("Open web links in your browser", ExtensionManifest.Describe(ExtensionPermission.OpenUrls));
    }

    [TestMethod]
    public void TheBundledThemes_AreValid_AndReadable()
    {
        var manifest = ExtensionManifest.Load(BundledThemesDirectory());

        Assert.IsFalse(manifest.RunsCode, "themes never run code");
        Assert.HasCount(6, manifest.Themes);
        foreach (var theme in manifest.Themes)
        {
            CollectionAssert.AreEquivalent(ExtensionManifest.ColorTokens.ToArray(), theme.Colors.Keys.ToArray(), $"{theme.Name} sets every token");
            var background = Avalonia.Media.Color.FromUInt32(theme.Colors["WindowBackground"]);
            double Contrast(string token) => HighContrastTheme.ContrastRatio(Avalonia.Media.Color.FromUInt32(theme.Colors[token]), background);
            Assert.IsGreaterThanOrEqualTo(7.0, Contrast("PrimaryText"), $"{theme.Name}: body text");
            Assert.IsGreaterThanOrEqualTo(4.5, Contrast("SecondaryText"), $"{theme.Name}: subtitles");
            Assert.IsGreaterThanOrEqualTo(3.0, Contrast("MutedText"), $"{theme.Name}: hints");
            Assert.IsGreaterThanOrEqualTo(3.0, Contrast("Accent"), $"{theme.Name}: accent");

            // Hover shows on launcher rows (window background) and on the Settings sidebar (surface background).
            foreach (var surface in new[] { "WindowBackground", "SurfaceBackground", "SelectedBackground" })
            {
                Assert.AreNotEqual(theme.Colors[surface], theme.Colors["HoverBackground"], $"{theme.Name}: hover differs from {surface}");
            }
        }
    }

    internal static string BundledThemesDirectory([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "src", "Keynova.Desktop", "extensions", "keynova.themes"));
}

[TestClass]
public sealed class ExtensionHostTests
{
    [TestMethod]
    public void Programs_MustBeInsideTheExtensionsFolder()
    {
        using var temp = new TempDir();
        File.WriteAllText(Path.Combine(temp.Path, "main.dll"), string.Empty);
        Func<string, string?> env = name => name == "DOTNET_HOST_PATH" ? temp.File("dotnet") : null;
        File.WriteAllText(temp.File("dotnet"), string.Empty);

        var (program, arguments) = ExtensionHost.ResolveCommand(new ExtensionMain(ExtensionRuntime.Dotnet, "main.dll", ["--x"]), temp.Path, env);

        Assert.AreEqual(temp.File("dotnet"), program);
        CollectionAssert.AreEqual(new[] { Path.Combine(temp.Path, "main.dll"), "--x" }, arguments.ToArray());
        StringAssert.Contains(Assert.ThrowsExactly<ExtensionException>(() => ExtensionHost.ResolveCommand(new ExtensionMain(ExtensionRuntime.Executable, "missing", []), temp.Path, env)).Message, "missing");
        StringAssert.Contains(Assert.ThrowsExactly<ExtensionException>(() => ExtensionHost.ResolveCommand(new ExtensionMain(ExtensionRuntime.Executable, Path.Combine("..", "x"), []), temp.Path, env)).Message, "outside");
        StringAssert.Contains(Assert.ThrowsExactly<ExtensionException>(() => ExtensionHost.ResolveCommand(new ExtensionMain(ExtensionRuntime.Node, "main.dll", []), temp.Path, _ => "/nonexistent")).Message, "Node.js");
    }

    [TestMethod]
    public void Extensions_GetAMinimalEnvironment()
    {
        var environment = ExtensionHost.BuildEnvironment("/data/x", name => name switch
        {
            "PATH" => "/usr/bin",
            "HOME" => "/home/igor",
            "GITHUB_TOKEN" => "secret",
            "AWS_SECRET_ACCESS_KEY" => "secret",
            _ => null,
        });

        CollectionAssert.AreEquivalent(new[] { "PATH", "HOME", "KEYNOVA_EXTENSION_DATA", "KEYNOVA_PROTOCOL" }, environment.Keys.ToArray());
        Assert.AreEqual("/data/x", environment["KEYNOVA_EXTENSION_DATA"]);
    }

    [TestMethod]
    [DataRow("https://example.com/a?b=c", true)]
    [DataRow("http://localhost:8080", true)]
    [DataRow("file:///etc/passwd", false)]
    [DataRow("javascript:alert(1)", false)]
    [DataRow("C:\\Windows\\notepad.exe", false)]
    [DataRow("not a url", false)]
    public void OnlyWebLinks_CanBeOpened(string url, bool allowed)
    {
        if (allowed)
        {
            Assert.AreEqual(new Uri(url), ExtensionHost.WebUrl(url));
        }
        else
        {
            Assert.ThrowsExactly<ExtensionException>(() => ExtensionHost.WebUrl(url));
        }
    }

    [TestMethod]
    [DataRow("""{ "message": "Saved" }""", CommandStatus.Success, "Saved", null)]
    [DataRow("""{ "error": "Nope" }""", CommandStatus.Failed, "Nope", null)]
    [DataRow("""{ "query": "gh keynova" }""", CommandStatus.Success, null, "gh keynova")]
    [DataRow("""{}""", CommandStatus.Success, null, null)]
    [DataRow("""null""", CommandStatus.Success, null, null)]
    [DataRow("""{ "message": 5 }""", CommandStatus.Success, null, null)]
    public void Answers_BecomeResults(string json, CommandStatus status, string? message, string? query)
    {
        using var document = JsonDocument.Parse(json);

        var result = ExternalCommands.ToResult(document.RootElement);

        Assert.AreEqual((status, message, query), (result.Status, result.Message, result.Query));
    }

    [TestMethod]
    public void ApprovalState_FollowsSettings()
    {
        var manifest = ExtensionManifest.Parse("""{ "id": "abc", "name": "A", "version": "1.0.0", "main": { "runtime": "dotnet", "path": "a.dll" }, "commands": [ { "id": "a", "title": "A" } ] }"""u8);
        var themes = ExtensionManifest.Parse("""{ "id": "colours", "name": "C", "version": "1.0.0", "themes": [ { "id": "t", "name": "T", "base": "dark", "colors": { "WindowBackground": "#000000", "PrimaryText": "#FFFFFF" } } ] }"""u8);

        Assert.AreEqual(ExtensionState.NeedsApproval, ExtensionRegistry.StateOf(manifest, new ExtensionSettings()));
        Assert.AreEqual(ExtensionState.Enabled, ExtensionRegistry.StateOf(manifest, new ExtensionSettings { Approvals = new Dictionary<string, string> { ["abc"] = manifest.ApprovalFingerprint } }));
        Assert.AreEqual(ExtensionState.NeedsApproval, ExtensionRegistry.StateOf(manifest, new ExtensionSettings { Approvals = new Dictionary<string, string> { ["abc"] = "0.9.0;Dotnet:a.dll;" } }), "approved an older version");
        Assert.AreEqual(ExtensionState.Disabled, ExtensionRegistry.StateOf(manifest, new ExtensionSettings { Disabled = ["abc"], Approvals = new Dictionary<string, string> { ["abc"] = manifest.ApprovalFingerprint } }));
        Assert.AreEqual(ExtensionState.Enabled, ExtensionRegistry.StateOf(themes, new ExtensionSettings()), "nothing to approve");
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("keynova-ext-").FullName;

        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

[TestClass]
public sealed class CommandRegistryProviderTests
{
    private sealed class Provider : ICommandProvider
    {
        public event EventHandler? Changed;

        public List<IKeynovaCommand> Commands { get; } = [];

        public IReadOnlyList<IKeynovaCommand> GetCommands() => [.. Commands];

        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    }

    [TestMethod]
    public void ProviderCommands_ComeAndGo_WithoutReplacingBuiltIns()
    {
        var provider = new Provider();
        var registry = new CommandRegistry([new FakeCommand("keynova.quit", "Quit", "power")], [provider]);
        var changes = 0;
        registry.Changed += (_, _) => changes++;

        provider.Commands.Add(new FakeCommand("ext.a.hello", "Hello", "puzzle"));
        provider.Commands.Add(new FakeCommand("keynova.quit", "Fake Quit", "power"));
        provider.Raise();

        Assert.AreEqual(1, changes);
        CollectionAssert.AreEqual(new[] { "keynova.quit", "ext.a.hello" }, registry.Commands.Select(c => c.Id).ToArray());
        Assert.AreEqual("Quit", registry.Find("keynova.quit")!.Title, "a built-in can't be replaced");

        provider.Commands.Clear();
        provider.Raise();
        Assert.IsNull(registry.Find("ext.a.hello"));
        Assert.Throws<ArgumentException>(() => new CommandRegistry([new FakeCommand("x", "A", "a"), new FakeCommand("x", "B", "b")]));
    }

    [TestMethod]
    public void Forms_ValidateTheirValues()
    {
        var form = new FormView("Note",
        [
            new FormField { Id = "title", Label = "Title", Required = true, MaxLength = 5 },
            new FormField { Id = "kind", Label = "Kind", Kind = FormFieldKind.Dropdown, Options = [new FormOption("a", "A")] },
            new FormField { Id = "pin", Label = "Pin", Kind = FormFieldKind.Checkbox, Required = true },
        ]);

        Assert.AreEqual("Title is required.", form.Validate(new Dictionary<string, string> { ["title"] = " " }));
        Assert.AreEqual("Title is too long.", form.Validate(new Dictionary<string, string> { ["title"] = "123456" }));
        Assert.AreEqual("Choose one of the options for Kind.", form.Validate(new Dictionary<string, string> { ["title"] = "x", ["kind"] = "zzz" }));
        Assert.AreEqual("Pin must be on or off.", form.Validate(new Dictionary<string, string> { ["title"] = "x", ["pin"] = "maybe" }));
        Assert.IsNull(form.Validate(new Dictionary<string, string> { ["title"] = "x", ["kind"] = "a", ["pin"] = "false" }), "a required checkbox may be off");
    }
}

[TestClass]
public sealed class ColorSchemeTests
{
    private static readonly ColorScheme NightOwl = new("keynova.themes/night-owl", "Night Owl", true, new Dictionary<string, uint> { ["WindowBackground"] = 0xFF011627, ["Accent"] = 0xFF82AAFF }, "Themes");
    private static readonly ColorScheme Latte = new("keynova.themes/catppuccin-latte", "Catppuccin Latte", false, new Dictionary<string, uint> { ["WindowBackground"] = 0xFFEFF1F5 }, "Themes");

    [TestMethod]
    [DataRow(ThemeMode.Dark, false, "Night Owl")]
    [DataRow(ThemeMode.Light, true, "Catppuccin Latte")]
    [DataRow(ThemeMode.System, true, "Night Owl")]
    [DataRow(ThemeMode.System, false, "Catppuccin Latte")]
    [DataRow(ThemeMode.HighContrast, true, null)]
    public void TheSchemeFollowsTheTheme(ThemeMode mode, bool systemIsDark, string? expected)
    {
        var appearance = new AppearanceSettings { Theme = mode, DarkScheme = NightOwl.Id, LightScheme = Latte.Id };

        Assert.AreEqual(expected, ThemeController.ChooseScheme(appearance, systemIsDark, [NightOwl, Latte])?.Name);
    }

    [TestMethod]
    public void MissingOrMismatchedSchemes_FallBackToKeynova()
    {
        Assert.IsNull(ThemeController.ChooseScheme(new AppearanceSettings { Theme = ThemeMode.Dark, DarkScheme = "gone/theme" }, true, [NightOwl]), "uninstalled");
        Assert.IsNull(ThemeController.ChooseScheme(new AppearanceSettings { Theme = ThemeMode.Dark, DarkScheme = Latte.Id }, true, [Latte]), "a light scheme isn't used as a dark one");
        Assert.IsNull(ThemeController.ChooseScheme(new AppearanceSettings { Theme = ThemeMode.Dark }, true, [NightOwl]));
    }

    [TestMethod]
    public void Schemes_BecomeThemeVariants_OverKeynovasOwn()
    {
        var variant = SchemeTheme.VariantFor(NightOwl);
        var tokens = SchemeTheme.Build(NightOwl);

        Assert.AreSame(variant, SchemeTheme.VariantFor(NightOwl), "one variant per scheme");
        Assert.AreEqual(Avalonia.Styling.ThemeVariant.Dark, variant.InheritVariant, "tokens it leaves out come from Keynova's dark theme");
        Assert.IsTrue(SchemeTheme.IsScheme(variant));
        Assert.AreEqual(Avalonia.Media.Color.FromUInt32(0xFF011627), tokens["WindowBackgroundColor"]);
        Assert.AreEqual(Avalonia.Media.Color.FromUInt32(0xD6011627), ((Avalonia.Media.SolidColorBrush)tokens["WindowBackgroundTranslucentBrush"]!).Color);
        Assert.IsFalse(tokens.ContainsKey("PrimaryTextColor"));
        Assert.AreEqual(Avalonia.Styling.ThemeVariant.Light, SchemeTheme.VariantFor(Latte).InheritVariant);
    }

    [TestMethod]
    public void SchemeSettings_AreNormalized()
    {
        var appearance = new AppearanceSettings { DarkScheme = "  ", LightScheme = " keynova.themes/catppuccin-latte " }.Normalize();

        Assert.IsNull(appearance.DarkScheme);
        Assert.AreEqual("keynova.themes/catppuccin-latte", appearance.LightScheme);
    }
}

[TestClass]
public sealed class ExtensionDirectoriesTests
{
    [TestMethod]
    public void BundledExtensions_AreFoundBesideTheProgramOrInTheAppBundle()
    {
        var root = Directory.CreateTempSubdirectory("keynova-bundled-");
        try
        {
            var program = Path.Combine(root.FullName, "Keynova.app", "Contents", "MacOS");
            Directory.CreateDirectory(program);
            var beside = Path.Combine(program, "extensions");
            Assert.AreEqual(beside, ExtensionDirectories.BundledDirectory(program), "nothing shipped: the usual place, empty");

            var resources = Path.Combine(root.FullName, "Keynova.app", "Contents", "Resources", "extensions");
            Directory.CreateDirectory(resources);
            Assert.AreEqual(resources, ExtensionDirectories.BundledDirectory(program), "Keynova.app keeps them in Contents/Resources");

            Directory.CreateDirectory(beside);
            Assert.AreEqual(beside, ExtensionDirectories.BundledDirectory(program), "Windows and Linux keep them beside the program");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
