using System.Text;
using Keynova.Presentation.Services;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class TrayMenuWindowTests
{
    /// <summary>
    /// The tray menu is recognised by a name that isn't part of Avalonia's public API. If an Avalonia update changes
    /// it, the menu would quietly open behind the taskbar again.
    /// </summary>
    [TestMethod]
    public void Avalonia_StillNamesItsTrayMenuWindowTheSame()
    {
        var assembly = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Avalonia.Win32.dll"));

        Assert.IsTrue(assembly.AsSpan().IndexOf(Encoding.Unicode.GetBytes(TrayMenuPlacement.MenuWindowNamePrefix)) >= 0);
    }
}
