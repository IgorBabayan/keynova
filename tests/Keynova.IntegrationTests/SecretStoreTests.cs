using System.Diagnostics;
using Keynova.Platform.Abstractions;

namespace Keynova.IntegrationTests;

/// <summary>The real credential store of this OS, under a throwaway name that is removed again.</summary>
[TestClass]
public sealed class SecretStoreTests
{
    private static ISecretStore? StoreForThisPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return new Keynova.Platform.Windows.WindowsSecretStore();
        }

        if (OperatingSystem.IsLinux())
        {
            return new Keynova.Platform.Linux.LinuxSecretStore();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new Keynova.Platform.MacOS.MacSecretStore();
        }

        return null;
    }

    [TestMethod]
    public async Task ASecret_IsSaved_Read_Replaced_AndRemoved()
    {
        if (StoreForThisPlatform() is not { IsSupported: true } store)
        {
            Assert.Inconclusive("No credential store on this machine.");
            return;
        }

        var name = "Keynova/test/" + Guid.NewGuid().ToString("n");
        try
        {
            Assert.IsNull(await store.GetAsync(name, CancellationToken.None));
            await store.SetAsync(name, "sk-first ✓", CancellationToken.None);
        }
        catch (SecretStoreException ex)
        {
            // A Linux session without a keyring daemon, or a keychain that asks for approval (CI).
            Assert.Inconclusive($"The credential store isn't usable here: {ex.Message}");
            return;
        }

        try
        {
            Assert.AreEqual("sk-first ✓", await store.GetAsync(name, CancellationToken.None));
            if (OperatingSystem.IsLinux() && FindSecretTool() is { } secretTool)
            {
                Assert.AreEqual("sk-first ✓", Run(secretTool, "lookup", "application", "keynova", "name", name), "found by the attributes other tools use");
            }

            await store.SetAsync(name, "sk-second", CancellationToken.None);
            Assert.AreEqual("sk-second", await store.GetAsync(name, CancellationToken.None), "saving again replaces it");
        }
        finally
        {
            Assert.IsTrue(await store.DeleteAsync(name, CancellationToken.None));
        }

        Assert.IsNull(await store.GetAsync(name, CancellationToken.None));
        Assert.IsFalse(await store.DeleteAsync(name, CancellationToken.None), "nothing left to remove");
    }

    private static string? FindSecretTool() =>
        new[] { "/usr/bin/secret-tool", "/usr/local/bin/secret-tool" }.FirstOrDefault(File.Exists);

    private static string Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }
}
