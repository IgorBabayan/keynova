using Keynova.Platform.Abstractions;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class ProgramAssemblyTests
{
    [TestMethod]
    public void TheAssemblyNextToTheProgram_IsFound()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(temp.Combine("keynova.dll"), string.Empty);

        Assert.AreEqual(temp.Combine("keynova.dll"), ProgramAssembly.Find(temp.Path, "keynova"));
    }

    [TestMethod]
    public void ANativeProgram_HasNone()
    {
        using var temp = new TempDirectory();

        Assert.IsNull(ProgramAssembly.Find(temp.Path, "keynova"));
        Assert.IsNull(ProgramAssembly.Find(temp.Path, null));
    }
}
