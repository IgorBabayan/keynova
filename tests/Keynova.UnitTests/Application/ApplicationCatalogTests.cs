using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Application;

[TestClass]
public sealed class ApplicationCatalogTests
{
    [TestMethod]
    public void BeforeDiscovery_TheIndexHoldsOnlyCommands()
    {
        using var catalog = Create(out _, out _);

        Assert.IsFalse(catalog.HasIndexedOnce);
        Assert.IsTrue(catalog.Index.Items.All(i => i.Kind == SearchItemKind.Command));
    }

    [TestMethod]
    public void ItemIds_ArePrefixedByKind()
    {
        Assert.AreEqual("app:test:firefox", ApplicationCatalog.ItemIdFor(TestApps.Sample[1]));
        Assert.AreEqual("cmd:x.y", ApplicationCatalog.ItemIdFor(new FakeCommand("x.y", "X")));
    }

    [TestMethod]
    public async Task Refresh_IndexesApplicationsAndCommands()
    {
        using var catalog = Create(out var discovery, out _);

        var count = await catalog.RefreshAsync();

        Assert.AreEqual(discovery.Apps.Count, count);
        Assert.AreEqual(discovery.Apps.Count + 1, catalog.Index.Count);
        Assert.IsTrue(catalog.HasIndexedOnce);
        Assert.IsFalse(catalog.IsIndexing);
        Assert.IsNotNull(catalog.FindItem("app:test:terminal"));
        Assert.AreEqual("rider64", catalog.FindItem("app:test:jetbrains-rider")!.ExecutableName);
    }

    [TestMethod]
    public async Task Refresh_ShowsDesktopFileAndShortcutComments_UnderTheName()
    {
        using var catalog = Create(out var discovery, out _);
        discovery.Apps =
        [
            TestApps.Sample[0] with { Description = "Chat for communities and friends" },
            TestApps.Sample[1],
            DesktopApp("Files", "Access and organize files"),
        ];

        await catalog.RefreshAsync();

        var files = catalog.FindItem("app:xdg:files.desktop")!;
        Assert.AreEqual("Access and organize files", files.Caption);
        Assert.AreEqual("Access and organize files", files.Description, "the comment is still searched");
        Assert.AreEqual("Chat for communities and friends", catalog.FindItem("app:test:discord")!.Caption, "a Windows shortcut's comment");
        Assert.IsNull(catalog.FindItem("app:test:firefox")!.Caption, "no comment, no second line");
    }

    [TestMethod]
    [DataRow("Discord.exe")]
    [DataRow(@"C:\Apps\Discord.exe")]
    [DataRow("@%SystemRoot%\\system32\\shell32.dll,-22534")]
    [DataRow("@{Microsoft.WindowsTerminal_8wekyb3d8bbwe?ms-resource://Microsoft.WindowsTerminal/Resources/AppDescription}")]
    public void CaptionFor_ShortcutComments_ThatSayNothing_AreHidden(string comment)
    {
        Assert.IsNull(ApplicationCatalog.CaptionFor(TestApps.Sample[0] with { Description = comment }));
    }

    [TestMethod]
    public void CaptionFor_AnAtSignThatIsNotAReference_IsKept()
    {
        Assert.AreEqual("@home helper", ApplicationCatalog.CaptionFor(TestApps.Sample[0] with { Description = "@home helper" }));
    }

    [TestMethod]
    [DataRow(null, null)]
    [DataRow("", null)]
    [DataRow("   ", null)]
    [DataRow("files", null)]
    [DataRow("  Browse the web  ", "Browse the web")]
    [DataRow("Line one\nline two", "Line one line two")]
    public void CaptionFor_NormalizesTheComment(string? comment, string? expected)
    {
        Assert.AreEqual(expected, ApplicationCatalog.CaptionFor(DesktopApp("Files", comment)));
    }

    [TestMethod]
    public void CaptionFor_ManualDesktopFiles_AreShownToo()
    {
        var app = DesktopApp("Game", "A game") with { Source = Keynova.Domain.Applications.ApplicationSource.Manual };

        Assert.AreEqual("A game", ApplicationCatalog.CaptionFor(app));
    }

    private static Keynova.Domain.Applications.AppEntry DesktopApp(string name, string? comment) => new()
    {
        Id = "xdg:" + name.ToLowerInvariant() + ".desktop",
        DisplayName = name,
        LaunchTarget = "/usr/share/applications/" + name.ToLowerInvariant() + ".desktop",
        Description = comment,
        Source = Keynova.Domain.Applications.ApplicationSource.DesktopEntry,
    };

    [TestMethod]
    public async Task Refresh_PassesConfiguredDirectories()
    {
        using var catalog = Create(out var discovery, out var settings);
        await settings.UpdateAsync(s => s with { AdditionalApplicationDirectories = [@"D:\Tools"] });

        await catalog.RefreshAsync();

        CollectionAssert.AreEqual(new[] { @"D:\Tools" }, discovery.LastDirectories!.ToArray());
    }

    [TestMethod]
    public async Task Favorites_AreBoosted()
    {
        using var catalog = Create(out _, out var settings);
        await catalog.RefreshAsync();

        await settings.UpdateAsync(s => s with { Favorites = ["app:test:visual-studio-code"] });

        Assert.AreEqual(40, catalog.FindItem("app:test:visual-studio-code")!.Boost);
        Assert.AreEqual(0, catalog.FindItem("app:test:visual-studio")!.Boost);
    }

    [TestMethod]
    public async Task CatalogRefresher_DelegatesToTheCatalog()
    {
        var refresher = new CatalogRefresher();
        using var catalog = Create(out var discovery, out _, refresher);

        var count = await refresher.RefreshAsync();

        Assert.AreEqual(discovery.Apps.Count, count);
        Assert.AreEqual(1, discovery.Calls);
    }

    [TestMethod]
    public async Task DetachedRefresher_Throws()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => new CatalogRefresher().RefreshAsync());
    }

    private static ApplicationCatalog Create(out FakeDiscoveryService discovery, out InMemorySettingsService settings, CatalogRefresher? refresher = null)
    {
        discovery = new FakeDiscoveryService();
        settings = new InMemorySettingsService();
        return new ApplicationCatalog(
            discovery,
            new CommandRegistry([new FakeCommand("keynova.test", "Test Command")]),
            settings,
            refresher ?? new CatalogRefresher(),
            NullLogger<ApplicationCatalog>.Instance);
    }
}
