using Keynova.Application.Settings;

namespace Keynova.UnitTests.Application;

[TestClass]
public sealed class SettingsModelTests
{
    [TestMethod]
    public void Defaults_MatchTheDesignSpecification()
    {
        var settings = new KeynovaSettings().Normalize();

        Assert.AreEqual(KeynovaSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.AreEqual(760, settings.Appearance.WindowWidth);
        Assert.AreEqual(520, settings.Appearance.MaxWindowHeight);
        Assert.AreEqual(LauncherPosition.TopCenter, settings.Appearance.Position);
        Assert.AreEqual(ThemeMode.System, settings.Appearance.Theme);
        Assert.AreEqual("Meta+Space", settings.Shortcuts.LauncherShortcut, "Win+Space, Super+Space or Command+Space");
        Assert.AreEqual(ShortcutSettings.DefaultLauncherShortcut, settings.Shortcuts.LauncherShortcut);
        Assert.IsTrue(settings.General.HideOnFocusLoss);
        Assert.IsTrue(settings.General.ClearSearchOnOpen);
        Assert.IsFalse(settings.Appearance.EnableBlur);
        Assert.IsTrue(settings.General.ShowTrayIcon);
    }

    [TestMethod]
    public void Normalize_ClampsOutOfRangeValues()
    {
        var settings = new KeynovaSettings
        {
            Appearance = new AppearanceSettings { WindowWidth = 50, MaxWindowHeight = 99999, VerticalOffset = 3, Opacity = 0.1 },
        }.Normalize();

        Assert.AreEqual(AppearanceSettings.MinWidth, settings.Appearance.WindowWidth);
        Assert.AreEqual(AppearanceSettings.MaxHeight, settings.Appearance.MaxWindowHeight);
        Assert.AreEqual(0.6, settings.Appearance.VerticalOffset);
        Assert.AreEqual(0.6, settings.Appearance.Opacity);
    }

    [TestMethod]
    public void Normalize_ReplacesNonFiniteValuesWithDefaults()
    {
        var settings = new KeynovaSettings
        {
            Appearance = new AppearanceSettings { WindowWidth = double.NaN, MaxWindowHeight = double.PositiveInfinity },
        }.Normalize();

        Assert.AreEqual(760, settings.Appearance.WindowWidth);
        Assert.AreEqual(520, settings.Appearance.MaxWindowHeight);
    }

    [TestMethod]
    public void Normalize_RemovesBlankAndDuplicateFavorites()
    {
        var settings = new KeynovaSettings { Favorites = ["app:a", " ", "app:b", "app:a"] }.Normalize();

        CollectionAssert.AreEqual(new[] { "app:a", "app:b" }, settings.Favorites.ToArray());
    }

    [TestMethod]
    public void Normalize_RepairsMissingSections()
    {
        var settings = new KeynovaSettings { General = null!, Appearance = null!, Shortcuts = null!, Favorites = null! }.Normalize();

        Assert.IsNotNull(settings.General);
        Assert.IsNotNull(settings.Appearance);
        Assert.IsNotNull(settings.Shortcuts);
        Assert.IsEmpty(settings.Favorites);
    }
}
