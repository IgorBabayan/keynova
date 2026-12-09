using Keynova.Platform.Windows.Discovery;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Windows;

[TestClass]
public sealed class ShellLinkReaderTests
{
    [TestMethod]
    public void UnicodeLink_ExposesAllFields()
    {
        var bytes = ShellLinkBuilder.Build(
            target: @"C:\Program Files\JetBrains\Rider\bin\rider64.exe",
            arguments: "--profile \"My Profile\"",
            workingDirectory: @"C:\Program Files\JetBrains\Rider\bin",
            description: "JetBrains Rider",
            iconLocation: @"C:\Program Files\JetBrains\Rider\bin\rider.ico",
            iconIndex: 2);

        var link = ShellLinkReader.Parse(bytes);

        Assert.IsNotNull(link);
        Assert.AreEqual(@"C:\Program Files\JetBrains\Rider\bin\rider64.exe", link.TargetPath);
        Assert.AreEqual("--profile \"My Profile\"", link.Arguments);
        Assert.AreEqual(@"C:\Program Files\JetBrains\Rider\bin", link.WorkingDirectory);
        Assert.AreEqual("JetBrains Rider", link.Description);
        Assert.AreEqual(@"C:\Program Files\JetBrains\Rider\bin\rider.ico", link.IconLocation);
        Assert.AreEqual(2, link.IconIndex);
        Assert.IsFalse(link.IsAdvertised);
    }

    [TestMethod]
    public void AnsiLinkInfoAndStrings_AreDecoded()
    {
        var bytes = ShellLinkBuilder.Build(target: @"C:\Tools\app.exe", description: "Tool", unicodeLinkInfo: false, unicodeStrings: false);

        var link = ShellLinkReader.Parse(bytes);

        Assert.AreEqual(@"C:\Tools\app.exe", link!.TargetPath);
        Assert.AreEqual("Tool", link.Description);
    }

    [TestMethod]
    public void EnvironmentBlock_IsUsedWhenThereIsNoLinkInfo()
    {
        Environment.SetEnvironmentVariable("KEYNOVA_TEST_ROOT", @"C:\Root");
        var bytes = ShellLinkBuilder.Build(environmentTarget: @"%KEYNOVA_TEST_ROOT%\app.exe");

        var link = ShellLinkReader.Parse(bytes);

        Assert.AreEqual(@"C:\Root\app.exe", link!.TargetPath);
    }

    [TestMethod]
    public void AdvertisedShortcuts_AreFlagged()
    {
        var link = ShellLinkReader.Parse(ShellLinkBuilder.Build(advertised: true, description: "Office"));

        Assert.IsTrue(link!.IsAdvertised);
        Assert.IsNull(link.TargetPath);
    }

    [TestMethod]
    public void RelativePath_IsExposed()
    {
        var link = ShellLinkReader.Parse(ShellLinkBuilder.Build(relativePath: @"..\app\run.exe", includeIdList: false));

        Assert.AreEqual(@"..\app\run.exe", link!.RelativePath);
    }

    [TestMethod]
    public void BlankStrings_BecomeNull()
    {
        var link = ShellLinkReader.Parse(ShellLinkBuilder.Build(target: @"C:\a.exe", arguments: "  ", description: ""));

        Assert.IsNull(link!.Arguments);
        Assert.IsNull(link.Description);
    }

    [TestMethod]
    public void NonLinkData_IsRejected()
    {
        Assert.IsNull(ShellLinkReader.Parse([]));
        Assert.IsNull(ShellLinkReader.Parse(new byte[200]));
        Assert.IsNull(ShellLinkReader.Parse("This is not a shortcut, just some text that is long enough to pass the size check."u8));
    }

    [TestMethod]
    public void TruncatedLinks_AreRejectedWithoutThrowing()
    {
        var bytes = ShellLinkBuilder.Build(target: @"C:\Program Files\App\app.exe", description: "App", arguments: "--flag");

        for (var length = 0x4C; length < bytes.Length - 4; length += 7)
        {
            _ = ShellLinkReader.Parse(bytes.AsSpan(0, length));
        }
    }

    [TestMethod]
    public void ReadFile_ReturnsNullForMissingFiles()
    {
        Assert.IsNull(ShellLinkReader.ReadFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".lnk")));
    }
}
