using Keynova.Application.Settings;
using Keynova.Infrastructure.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class SettingsPersistenceTests
{
    private static JsonSettingsService Open(string path) => new(path, NullLogger<JsonSettingsService>.Instance);

    [TestMethod]
    public void MissingFile_YieldsDefaultsWithoutCreatingIt()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("settings.json");

        using var service = Open(path);

        Assert.AreEqual(new KeynovaSettings().Normalize().Appearance, service.Current.Appearance);
        Assert.IsFalse(File.Exists(path));
    }

    [TestMethod]
    public async Task Updates_ArePersistedAndSurviveARestart()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("nested", "settings.json");

        using (var service = Open(path))
        {
            await service.UpdateAsync(s => s with
            {
                Favorites = ["app:win:programs/firefox.lnk"],
                Appearance = s.Appearance with { Theme = ThemeMode.Light, WindowWidth = 900 },
            });
        }

        using var reopened = Open(path);
        CollectionAssert.AreEqual(new[] { "app:win:programs/firefox.lnk" }, reopened.Current.Favorites.ToArray());
        Assert.AreEqual(ThemeMode.Light, reopened.Current.Appearance.Theme);
        Assert.AreEqual(900, reopened.Current.Appearance.WindowWidth);
    }

    [TestMethod]
    public async Task Writes_LeaveNoTemporaryFilesBehind()
    {
        using var temp = new TempDirectory();
        using var service = Open(temp.Combine("settings.json"));

        for (var i = 0; i < 5; i++)
        {
            await service.UpdateAsync(s => s with { Appearance = s.Appearance with { WindowWidth = 700 + i } });
        }

        CollectionAssert.AreEqual(new[] { "settings.json" }, Directory.GetFiles(temp.Path).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public async Task ConcurrentUpdates_AreSerialized()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("settings.json");
        using var service = Open(path);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            service.UpdateAsync(s => s with { Favorites = [.. s.Favorites, $"app:{i}"] })));

        Assert.HasCount(20, service.Current.Favorites);
        using var reopened = Open(path);
        Assert.HasCount(20, reopened.Current.Favorites);
    }

    [TestMethod]
    public async Task Changes_AreAppliedImmediatelyAndAnnounced()
    {
        using var temp = new TempDirectory();
        using var service = Open(temp.Combine("settings.json"));
        KeynovaSettings? announced = null;
        service.Changed += (_, s) => announced = s;

        await service.UpdateAsync(s => s with { General = s.General with { HideOnFocusLoss = false } });

        Assert.IsFalse(service.Current.General.HideOnFocusLoss);
        Assert.AreSame(service.Current, announced);
    }

    [TestMethod]
    public void CorruptedFile_IsKeptAsideAndDefaultsAreUsed()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("settings.json");
        File.WriteAllText(path, "{ this is not json");

        using var service = Open(path);

        Assert.AreEqual(760, service.Current.Appearance.WindowWidth);
        Assert.IsFalse(File.Exists(path));
        var backup = Directory.GetFiles(temp.Path, "settings.json.corrupt-*").Single();
        Assert.AreEqual("{ this is not json", File.ReadAllText(backup));
    }

    [TestMethod]
    public async Task AfterRecovery_NewSettingsAreSavedNormally()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("settings.json");
        File.WriteAllText(path, "[]");
        using var service = Open(path);

        await service.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { LauncherShortcut = "Ctrl+Space" } });

        StringAssert.Contains(File.ReadAllText(path), "\"launcherShortcut\": \"Ctrl+Space\"");
    }

    [TestMethod]
    public void HandEditedOutOfRangeValues_AreClampedOnLoad()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("settings.json");
        File.WriteAllText(path, """{ "appearance": { "windowWidth": 10, "opacity": 4 } }""");

        using var service = Open(path);

        Assert.AreEqual(AppearanceSettings.MinWidth, service.Current.Appearance.WindowWidth);
        Assert.AreEqual(1.0, service.Current.Appearance.Opacity);
    }
}
