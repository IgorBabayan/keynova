using Keynova.Infrastructure;

namespace Keynova.UnitTests.Infrastructure;

[TestClass]
public sealed class AppPathsTests
{
    [TestMethod]
    public void SettingsFile_LivesInTheConfigDirectory()
    {
        var paths = new AppPaths("/cfg", "/data", "/logs");

        Assert.AreEqual(Path.Combine("/cfg", "settings.json"), paths.SettingsFile);
    }

    [TestMethod]
    public void Linux_HonoursXdgVariables()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("XDG directories apply to Linux only.");
        }

        var env = new Dictionary<string, string?>
        {
            ["XDG_CONFIG_HOME"] = "/x/config",
            ["XDG_DATA_HOME"] = "/x/data",
            ["XDG_STATE_HOME"] = "/x/state",
        };

        var paths = AppPaths.Create(name => env.GetValueOrDefault(name));

        Assert.AreEqual("/x/config/keynova", paths.ConfigDirectory);
        Assert.AreEqual("/x/data/keynova", paths.DataDirectory);
        Assert.AreEqual("/x/state/keynova/logs", paths.LogDirectory);
    }

    [TestMethod]
    public void Linux_IgnoresRelativeXdgValues()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("XDG directories apply to Linux only.");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var paths = AppPaths.Create(name => name == "XDG_CONFIG_HOME" ? "relative/dir" : null);

        Assert.AreEqual(Path.Combine(home, ".config", "keynova"), paths.ConfigDirectory);
    }

    [TestMethod]
    public void KeynovaHome_PutsEverythingInOneFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "portable-keynova");

        var paths = AppPaths.Create(name => name == AppPaths.HomeOverrideVariable ? root : null);

        Assert.AreEqual(Path.Combine(root, "config"), paths.ConfigDirectory);
        Assert.AreEqual(Path.Combine(root, "data"), paths.DataDirectory);
        Assert.AreEqual(Path.Combine(root, "logs"), paths.LogDirectory);
        Assert.AreEqual(Path.Combine(root, "run"), paths.RuntimeDirectory);
    }

    [TestMethod]
    public void RelativeKeynovaHome_IsIgnored()
    {
        var paths = AppPaths.Create(name => name == AppPaths.HomeOverrideVariable ? "relative" : null);

        Assert.IsTrue(Path.IsPathRooted(paths.ConfigDirectory));
    }

    [TestMethod]
    public void Linux_UsesTheXdgRuntimeDirectoryForTheSocket()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("XDG directories apply to Linux only.");
        }

        var withRuntime = AppPaths.Create(name => name == "XDG_RUNTIME_DIR" ? "/run/user/1000" : null);
        var without = AppPaths.Create(_ => null);

        Assert.AreEqual("/run/user/1000/keynova", withRuntime.RuntimeDirectory);
        Assert.AreEqual(Path.Combine(without.DataDirectory, "run"), without.RuntimeDirectory);
    }

    [TestMethod]
    public void RuntimeDirectory_DefaultsToTheDataDirectory()
    {
        Assert.AreEqual("/data", new AppPaths("/cfg", "/data", "/logs").RuntimeDirectory);
    }

    [TestMethod]
    public void Default_ReturnsRootedPaths()
    {
        var paths = AppPaths.CreateDefault();

        Assert.IsTrue(Path.IsPathRooted(paths.ConfigDirectory));
        Assert.IsTrue(Path.IsPathRooted(paths.DataDirectory));
        Assert.IsTrue(Path.IsPathRooted(paths.LogDirectory));
    }
}
