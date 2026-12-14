using Keynova.Application.Settings;
using Keynova.Infrastructure.Settings;

namespace Keynova.UnitTests.Infrastructure;

[TestClass]
public sealed class SettingsSerializationTests
{
    [TestMethod]
    public void Settings_RoundTrip()
    {
        var settings = new KeynovaSettings
        {
            Favorites = ["app:win:programs/firefox.lnk", "cmd:keynova.reindex"],
            Appearance = new AppearanceSettings { Theme = ThemeMode.Light, WindowWidth = 820, Position = LauncherPosition.ScreenCenter },
            Shortcuts = new ShortcutSettings { LauncherShortcut = "Ctrl+Space" },
            General = new GeneralSettings { StartHidden = true },
        }.Normalize();

        var restored = JsonSettingsService.Deserialize(JsonSettingsService.Serialize(settings));

        Assert.IsNotNull(restored);
        CollectionAssert.AreEqual(settings.Favorites.ToArray(), restored.Favorites.ToArray());
        Assert.AreEqual(settings.Appearance, restored.Appearance);
        Assert.AreEqual(settings.Shortcuts, restored.Shortcuts);
        Assert.AreEqual(settings.General, restored.General);
    }

    [TestMethod]
    public void Snippets_RoundTrip_WithLineBreaksAndPlaceholders()
    {
        var settings = new KeynovaSettings
        {
            Snippets = [new Snippet { Id = "s1", Name = "Signature", Keyword = "sig", Text = "Kind regards,\r\nIgor — {date:yyyy-MM-dd}" }],
        }.Normalize();

        var restored = JsonSettingsService.Deserialize(JsonSettingsService.Serialize(settings));

        Assert.AreEqual(settings.Snippets.Single(), restored!.Snippets.Single());
        Assert.AreEqual(0, JsonSettingsService.Deserialize("{}")!.Normalize().Snippets.Count, "a file without snippets has none");
    }

    [TestMethod]
    public void Json_UsesCamelCaseAndEnumNames()
    {
        var json = JsonSettingsService.Serialize(new KeynovaSettings { Appearance = new AppearanceSettings { Theme = ThemeMode.Dark } });

        StringAssert.Contains(json, "\"schemaVersion\": 1");
        StringAssert.Contains(json, "\"theme\": \"Dark\"");
        StringAssert.Contains(json, "\"launcherShortcut\": \"Meta+Space\"");
    }

    [TestMethod]
    public void PartialJson_FillsMissingValuesWithDefaults()
    {
        var restored = JsonSettingsService.Deserialize("""{ "appearance": { "windowWidth": 900 } }""");

        Assert.IsNotNull(restored);
        Assert.AreEqual(900, restored.Appearance.WindowWidth);
        Assert.AreEqual(520, restored.Appearance.MaxWindowHeight);
        Assert.AreEqual("Meta+Space", restored.Shortcuts.LauncherShortcut);
    }

    [TestMethod]
    public void CommentsTrailingCommasAndUnknownProperties_AreTolerated()
    {
        var restored = JsonSettingsService.Deserialize("""
            {
              // hand-edited
              "futureSetting": true,
              "favorites": ["app:x",],
            }
            """);

        Assert.IsNotNull(restored);
        CollectionAssert.AreEqual(new[] { "app:x" }, restored.Favorites.ToArray());
    }

    [TestMethod]
    [DataRow("not json")]
    [DataRow("""{ "appearance": { "theme": "Purple" } }""")]
    [DataRow("""{ "favorites": 42 }""")]
    public void InvalidJson_ReturnsNull(string json)
    {
        Assert.IsNull(JsonSettingsService.Deserialize(json));
    }

    [TestMethod]
    public void OlderSchemaVersions_AreUpgraded()
    {
        var restored = JsonSettingsService.Deserialize("""{ "schemaVersion": 0 }""");

        Assert.AreEqual(KeynovaSettings.CurrentSchemaVersion, restored!.SchemaVersion);
    }
}
