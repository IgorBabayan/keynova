using Avalonia.Media;
using Avalonia.Styling;
using Keynova.Application.Settings;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;
using Keynova.Presentation.ViewModels.Settings;

namespace Keynova.UnitTests.Presentation;

[TestClass]
public sealed class AnnouncementTests
{
    [TestMethod]
    public void TheSelectedResult_IsAnnounced_WithItsPosition()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;

        vm.Query = "vsc";
        StringAssert.StartsWith(vm.Announcement, "Visual Studio Code, ");
        StringAssert.EndsWith(vm.Announcement, $", 1 of {vm.Results.Count}");

        vm.Query = string.Empty;
        vm.MoveSelection(1);
        var second = vm.Results[1];
        Assert.AreEqual(LauncherViewModel.Describe(second, 1, vm.Results.Count), vm.Announcement);
        StringAssert.Contains(vm.Announcement, "Application", "the kind is read out");
    }

    [TestMethod]
    public void Shortcuts_AreReadAsShortcuts()
    {
        var row = new ResultRow(new Keynova.Application.Search.SearchItem { Id = "a", Title = "Rider", Subtitle = "JetBrains", Kind = Keynova.Application.Search.SearchItemKind.Application, Payload = new object() }, [], "Ctrl Alt R", true);

        Assert.AreEqual("Rider, JetBrains, shortcut Ctrl Alt R, 3 of 9", LauncherViewModel.Describe(row, 2, 9));
    }

    [TestMethod]
    public void Captions_AreReadAfterTheSubtitle()
    {
        var row = new ResultRow(new Keynova.Application.Search.SearchItem { Id = "a", Title = "Files", Subtitle = "fm", Caption = "Access and organize files", Kind = Keynova.Application.Search.SearchItemKind.Application, Payload = new object() }, [], "Application", false);

        Assert.IsTrue(row.HasCaption);
        Assert.AreEqual("Files, fm, Access and organize files, Application, 1 of 2", LauncherViewModel.Describe(row, 0, 2));
    }

    [TestMethod]
    public void RowsWithoutACaption_HideIt()
    {
        var row = new ResultRow(new Keynova.Application.Search.SearchItem { Id = "a", Title = "Rider", Kind = Keynova.Application.Search.SearchItemKind.Application, Payload = new object() }, [], "Application", false);

        Assert.IsFalse(row.HasCaption);
        Assert.AreEqual("Rider, Application, 1 of 1", LauncherViewModel.Describe(row, 0, 1));
    }

    [TestMethod]
    public void NoMatches_AreAnnounced()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;

        vm.Query = "qqqzzz";

        Assert.AreEqual(vm.EmptyTitle, vm.Announcement);
    }

    [TestMethod]
    public void TheActionPanel_AnnouncesItsSelection()
    {
        using var fixture = new LauncherFixture();
        var vm = fixture.ViewModel;
        vm.Query = "firefox";

        vm.OpenActionPanel();
        var first = vm.ActionPanel.Rows[0];
        StringAssert.StartsWith(vm.Announcement, first.Title);
        StringAssert.EndsWith(vm.Announcement, $"action 1 of {vm.ActionPanel.Rows.Count}");

        vm.ActionPanel.Move(1);
        StringAssert.StartsWith(vm.Announcement, vm.ActionPanel.Rows[1].Title);

        vm.CloseActionPanel();
        StringAssert.StartsWith(vm.Announcement, "Firefox", "back to the result");
    }

    [TestMethod]
    public void TheSearchBox_ExplainsTheKeys()
    {
        using var fixture = new LauncherFixture();

        StringAssert.Contains(fixture.ViewModel.SearchHelp, "Up and Down");
        StringAssert.Contains(fixture.ViewModel.SearchHelp, "Escape");
    }

    [TestMethod]
    public void ListItems_AreReadByName()
    {
        Assert.AreEqual("Appearance", new SettingsNavItem(SettingsSection.Appearance, "Appearance", "palette").ToString());
        Assert.AreEqual("Teal", new AccentSwatch(AccentColor.Teal, "Teal", Brushes.Teal, false).ToString());
        Assert.AreEqual("High contrast", new Choice<ThemeMode>(ThemeMode.HighContrast, "High contrast").ToString());
    }
}

[TestClass]
public sealed class HighContrastThemeTests
{
    [TestMethod]
    [DataRow(ThemeMode.HighContrast, false, "HighContrastDark")]
    [DataRow(ThemeMode.System, true, "HighContrastDark")]
    [DataRow(ThemeMode.System, false, "Default")]
    [DataRow(ThemeMode.Dark, true, "Dark")]
    [DataRow(ThemeMode.Light, true, "Light")]
    public void TheVariant_FollowsTheSettingAndTheSystem(ThemeMode mode, bool systemHighContrast, string expected)
    {
        Assert.AreEqual(expected, ThemeController.Resolve(mode, systemHighContrast, null).Key.ToString());
    }

    [TestMethod]
    public void LightContrastThemes_UseTheLightVariant()
    {
        var desert = new HighContrastPalette(0xFFFFFAEF, 0xFF3D3D3D, 0xFF903909, 0xFFFFF5E3, 0xFF676767, 0xFF1C5E75);

        Assert.AreEqual(KeynovaThemes.HighContrastLight, ThemeController.Resolve(ThemeMode.HighContrast, false, desert));
        Assert.AreEqual(ThemeVariant.Light, KeynovaThemes.HighContrastLight.InheritVariant, "Fluent controls keep their light styles");
        Assert.AreEqual(ThemeVariant.Dark, KeynovaThemes.HighContrastDark.InheritVariant);
    }

    [TestMethod]
    public void EveryColourToken_IsReplaced()
    {
        var tokens = HighContrastTheme.Build(HighContrastTheme.DefaultPalette);

        foreach (var name in new[] { "WindowBackground", "SurfaceBackground", "SelectedBackground", "HoverBackground", "Border", "PrimaryText", "SecondaryText", "MutedText", "Accent", "Error", "Success", "NoticeBackground", "SegmentBackground", "SelectionBorder" })
        {
            Assert.IsTrue(tokens.ContainsKey(name + "Color"), name);
            Assert.IsInstanceOfType<SolidColorBrush>(tokens[name + "Brush"], name);
        }

        Assert.AreEqual(Colors.Black, ((SolidColorBrush)tokens["WindowBackgroundTranslucentBrush"]!).Color, "no translucency");
        Assert.AreEqual(new Avalonia.Thickness(2), tokens["SelectionBorderThickness"], "the selection is a thick outline");
    }

    [TestMethod]
    public void Text_MeetsWcagAaa_OnTheDefaultPalette()
    {
        var tokens = HighContrastTheme.Build(HighContrastTheme.DefaultPalette);
        var background = (Color)tokens["WindowBackgroundColor"]!;

        foreach (var name in new[] { "PrimaryTextColor", "SecondaryTextColor", "MutedTextColor", "AccentColor", "ErrorColor", "SuccessColor", "SelectionBorderColor" })
        {
            Assert.IsGreaterThanOrEqualTo(7.0, HighContrastTheme.ContrastRatio((Color)tokens[name]!, background), name);
        }
    }

    [TestMethod]
    public void TheSystemPalette_IsUsedAsIs()
    {
        var aquatic = new HighContrastPalette(0xFF202020, 0xFFFFFFFF, 0xFF8EE3F0, 0xFF263B50, 0xFFA6A6A6, 0xFF75E9FC);

        var tokens = HighContrastTheme.Build(aquatic);

        Assert.AreEqual(Color.FromUInt32(0xFF202020), tokens["WindowBackgroundColor"]);
        Assert.AreEqual(Color.FromUInt32(0xFF8EE3F0), tokens["SelectionBorderColor"]);
        Assert.AreEqual(Color.FromUInt32(0xFF75E9FC), tokens["AccentColor"]);
        Assert.AreEqual(Color.FromUInt32(0xFFA6A6A6), tokens["MutedTextColor"]);
    }

    [TestMethod]
    public void WindowsColours_AreConvertedFromColorref()
    {
        // COLORREF 0x00BBGGRR.
        Assert.AreEqual(0xFF1AEBFFu, Keynova.Platform.Windows.WindowsSystemPreferences.ToArgb(0x00FFEB1A));
        Assert.AreEqual(0xFF000000u, Keynova.Platform.Windows.WindowsSystemPreferences.ToArgb(0));
    }

    [TestMethod]
    public void PlatformsWithoutAPreference_DontAskForHighContrast()
    {
        ISystemPreferences none = new NoSystemPreferences();

        Assert.IsFalse(none.PrefersHighContrast);
        Assert.IsNull(none.HighContrastColors);
    }
}
