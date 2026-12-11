using System.Text.RegularExpressions;

namespace Keynova.UnitTests.Packaging;

/// <summary>
/// <c>&lt;Version&gt;</c> in Directory.Build.props is the lowest version the next release may have; the release
/// workflow picks the version it builds (see <see cref="Keynova.Packaging.ReleaseVersion"/>) and stamps it into the
/// app, so no other file carries a version that has to be raised by hand.
/// </summary>
[TestClass]
public sealed partial class VersionTests
{
    [TestMethod]
    public void Version_IsSemanticVersion()
    {
        StringAssert.Matches(BuildVersion(), SemVer());
    }

    [TestMethod]
    public void WindowsManifest_HasAFixedIdentity()
    {
        var manifest = File.ReadAllText(Path.Combine(PackagingTests.RepositoryRoot, "src", "Keynova.Desktop", "app.manifest"));
        var identity = ManifestVersion().Match(manifest);

        Assert.IsTrue(identity.Success, "app.manifest declares an assemblyIdentity version");
        Assert.AreEqual("1.0.0.0", identity.Groups[1].Value, "the release version is stamped by the build, not kept in the manifest");
    }

    private static string BuildVersion()
    {
        var props = File.ReadAllText(Path.Combine(PackagingTests.RepositoryRoot, "Directory.Build.props"));
        var version = PropsVersion().Match(props);
        Assert.IsTrue(version.Success, "Directory.Build.props declares <Version>");
        return version.Groups[1].Value;
    }

    [GeneratedRegex(@"<Version>([^<]+)</Version>")]
    private static partial Regex PropsVersion();

    [GeneratedRegex(@"<assemblyIdentity\s+version=""([^""]+)""")]
    private static partial Regex ManifestVersion();

    [GeneratedRegex(@"^\d+\.\d+\.\d+$")]
    private static partial Regex SemVer();
}
