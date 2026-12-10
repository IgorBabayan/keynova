using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Platform.MacOS;
using Keynova.Platform.MacOS.Bundles;
using Keynova.Platform.MacOS.Native;
using SkiaSharp;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class MacBundleTests
{
    private static string Plist(params (string Key, string Value)[] entries) =>
        PropertyList.ToXml(entries.ToDictionary(e => e.Key, e => (object?)(e.Value is "true" ? true : e.Value), StringComparer.Ordinal));

    /// <summary>A minimal .app bundle on disk.</summary>
    internal static string Bundle(TempDirectory temp, string relative, params (string Key, string Value)[] info)
    {
        temp.WriteFile(Path.Combine(relative, "Contents", "Info.plist"), Encoding.UTF8.GetBytes(Plist(info)));
        return temp.Combine(relative.Split('/'));
    }

    private static readonly string[] English = ["en.lproj"];

    [TestMethod]
    public void Bundles_AreFoundAndRead()
    {
        using var temp = new TempDirectory();
        var notes = Bundle(temp, "Applications/Notes.app", ("CFBundleIdentifier", "com.apple.Notes"), ("CFBundleName", "Notes"), ("CFBundleExecutable", "Notes"), ("CFBundleIconFile", "AppIcon"), ("CFBundlePackageType", "APPL"));
        Bundle(temp, "Applications/Visual Studio Code.app", ("CFBundleIdentifier", "com.microsoft.VSCode"), ("CFBundleName", "Code"));
        Bundle(temp, "Applications/Adobe/Photoshop.app", ("CFBundleIdentifier", "com.adobe.Photoshop"));
        Bundle(temp, "Applications/Adobe/Deep/Too Deep.app", ("CFBundleIdentifier", "com.example.deep"));
        Bundle(temp, "Applications/Helper.app", ("CFBundleIdentifier", "com.example.helper"), ("LSBackgroundOnly", "true"));
        Bundle(temp, "Applications/Library.framework/Inner.app", ("CFBundleIdentifier", "com.example.inner"));
        Bundle(temp, "Applications/Plugin.app", ("CFBundleIdentifier", "com.example.plugin"), ("CFBundlePackageType", "BNDL"));
        Bundle(temp, "Applications/Broken.app");
        Bundle(temp, "Applications/Finder.app", ("CFBundleIdentifier", "com.apple.finder"), ("CFBundlePackageType", "FNDR"));
        temp.WriteFile("Applications/NoPlist.app/Contents/MacOS/x", [0]);

        var apps = AppBundles.Scan([temp.Combine("Applications")], [], English, CancellationToken.None);

        CollectionAssert.AreEquivalent(new[] { "Notes", "Visual Studio Code", "Photoshop", "Broken", "Finder" }, apps.Select(a => a.DisplayName).ToArray(), "Finder's names (Finder itself is package type FNDR); helpers, frameworks and plug-ins aren't apps");
        var app = apps.Single(a => a.DisplayName == "Notes");
        Assert.AreEqual("mac:com.apple.Notes", app.Id);
        Assert.AreEqual(notes, app.LaunchTarget);
        Assert.AreEqual(Path.Combine(notes, "Contents", "MacOS", "Notes"), app.ExecutablePath);
        Assert.AreEqual(Path.Combine(notes, "Contents", "Resources", "AppIcon.icns"), app.IconPath);
        Assert.AreEqual(ApplicationSource.Bundle, app.Source);
        CollectionAssert.Contains(apps.Single(a => a.DisplayName == "Visual Studio Code").Keywords.ToArray(), "Code", "the short name still finds it");
    }

    [TestMethod]
    public void LocalizedNames_AreShown_WhenTheAppSaysSo()
    {
        using var temp = new TempDirectory();
        Bundle(temp, "Applications/Calculator.app", ("CFBundleIdentifier", "com.apple.calculator"), ("LSHasLocalizedDisplayName", "true"));
        temp.WriteFile("Applications/Calculator.app/Contents/Resources/uk.lproj/InfoPlist.strings", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("CFBundleDisplayName = \"Калькулятор\";")]);
        Bundle(temp, "Applications/Other.app", ("CFBundleIdentifier", "com.example.other"));
        temp.WriteFile("Applications/Other.app/Contents/Resources/uk.lproj/InfoPlist.strings", Encoding.UTF8.GetBytes("CFBundleDisplayName = \"Інше\";"));

        var apps = AppBundles.Scan([temp.Combine("Applications")], [], AppBundles.LanguageFolders(new CultureInfo("uk-UA")), CancellationToken.None);

        var calculator = apps.Single(a => a.Id == "mac:com.apple.calculator");
        Assert.AreEqual("Калькулятор", calculator.DisplayName);
        CollectionAssert.Contains(calculator.Keywords.ToArray(), "Calculator", "the English name still finds it");
        Assert.AreEqual("Other", apps.Single(a => a.Id == "mac:com.example.other").DisplayName, "only apps that ask for it are localized, like Finder");
    }

    [TestMethod]
    public void LocalizationTables_AreRead()
    {
        using var temp = new TempDirectory();
        Bundle(temp, "Applications/Notes.app", ("CFBundleIdentifier", "com.apple.Notes"), ("LSHasLocalizedDisplayName", "true"));
        var table = new Dictionary<string, object?>
        {
            ["en"] = new Dictionary<string, object?> { ["CFBundleDisplayName"] = "Notes" },
            ["uk"] = new Dictionary<string, object?> { ["CFBundleDisplayName"] = "Нотатки" },
        };
        temp.WriteFile("Applications/Notes.app/Contents/Resources/InfoPlist.loctable", Encoding.UTF8.GetBytes(PropertyList.ToXml(table)));

        var ukrainian = AppBundles.Scan([temp.Combine("Applications")], [], AppBundles.LanguageFolders(new CultureInfo("uk-UA")), CancellationToken.None).Single();
        var german = AppBundles.Scan([temp.Combine("Applications")], [], AppBundles.LanguageFolders(new CultureInfo("de-DE")), CancellationToken.None).Single();

        Assert.AreEqual("Нотатки", ukrainian.DisplayName);
        Assert.AreEqual("Notes", german.DisplayName, "no German entry: Finder's name");
    }

    [TestMethod]
    public void TheFirstFolder_WinsABundleId_AndCopiesStay()
    {
        using var temp = new TempDirectory();
        Bundle(temp, "Applications/Xcode.app", ("CFBundleIdentifier", "com.apple.dt.Xcode"));
        Bundle(temp, "Applications/Xcode-beta.app", ("CFBundleIdentifier", "com.apple.dt.Xcode"));
        Bundle(temp, "User/Xcode.app", ("CFBundleIdentifier", "com.apple.dt.Xcode"));

        var apps = AppBundles.Scan([temp.Combine("Applications"), temp.Combine("User")], [], English, CancellationToken.None);

        Assert.HasCount(3, apps);
        Assert.AreEqual(temp.Combine("Applications", "Xcode-beta.app"), apps.Single(a => a.Id == "mac:com.apple.dt.Xcode").LaunchTarget, "sorted by name within a folder");
        Assert.AreEqual(3, apps.Select(a => a.Id).Distinct().Count(), "every entry keeps a unique ID");
    }

    [TestMethod]
    public void WrappedIosApps_AreFound()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Applications/Game.app/WrappedBundle/Info.plist", Encoding.UTF8.GetBytes(Plist(("CFBundleIdentifier", "com.example.game"), ("CFBundleDisplayName", "Game"))));

        var app = AppBundles.Scan([temp.Combine("Applications")], [], English, CancellationToken.None).Single();

        Assert.AreEqual("mac:com.example.game", app.Id);
        Assert.IsNull(app.IconPath, "their icons come from the system");
    }

    [TestMethod]
    public void UserFolders_AddBundlesAndTools()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Needs Unix file permissions.");
        }

        using var temp = new TempDirectory();
        Bundle(temp, "Tools/Nested/MyApp.app", ("CFBundleIdentifier", "com.example.mine"));
        var tool = temp.WriteFile("Tools/deploy.sh", [0]);
        File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        temp.WriteFile("Tools/notes.txt", [0]);

        var apps = AppBundles.ScanFolders([temp.Combine("Tools")], English, CancellationToken.None);

        CollectionAssert.AreEquivalent(new[] { "MyApp", "deploy" }, apps.Select(a => a.DisplayName).ToArray());
        Assert.IsTrue(apps.All(a => a.Source == ApplicationSource.Manual));
        Assert.IsTrue(apps.All(a => a.Id.StartsWith("mac:path:", StringComparison.Ordinal) || a.Id.StartsWith("mac:file:", StringComparison.Ordinal)), "user copies never shadow installed apps");
    }

    [TestMethod]
    public async Task Installs_AreNoticed()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("Applications"));
        using var discovery = new MacApplicationDiscoveryService(directories: [temp.Combine("Applications")]);
        using var changed = new SemaphoreSlim(0);
        discovery.ApplicationsChanged += (_, _) => changed.Release();
        Assert.IsEmpty(await discovery.DiscoverAsync([], CancellationToken.None));

        Bundle(temp, "Applications/New.app", ("CFBundleIdentifier", "com.example.new"));

        Assert.IsTrue(await changed.WaitAsync(TimeSpan.FromSeconds(10)), "a dropped-in app is picked up without polling");
        Assert.AreEqual("New", (await discovery.DiscoverAsync([], CancellationToken.None)).Single().DisplayName);
    }
}

[TestClass]
public sealed class IcnsTests
{
    private static byte[] Png(int size, SKColor color)
    {
        using var bitmap = new SKBitmap(size, size);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    internal static byte[] Build(params (string Type, byte[] Data)[] elements)
    {
        var body = new List<byte>();
        foreach (var (type, data) in elements)
        {
            var header = new byte[8];
            Encoding.ASCII.GetBytes(type).CopyTo(header, 0);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)(data.Length + 8));
            body.AddRange(header);
            body.AddRange(data);
        }

        var file = new byte[8];
        "icns"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), (uint)(body.Count + 8));
        return [.. file, .. body];
    }

    /// <summary>One run of n (≤130) repeated bytes in Apple's encoding.</summary>
    private static IEnumerable<byte> Run(int count, byte value)
    {
        while (count > 0)
        {
            var n = Math.Min(count, 130);
            if (n < 3)
            {
                yield return (byte)(n - 1);
                for (var i = 0; i < n; i++)
                {
                    yield return value;
                }
            }
            else
            {
                yield return (byte)(n - 3 + 0x80);
                yield return value;
            }

            count -= n;
        }
    }

    private static int Center(int size) => (((size / 2) * size) + (size / 2)) * 4;

    [TestMethod]
    public void ThePngClosestAboveTheSize_IsUsed()
    {
        var icns = Build(("ic07", Png(128, SKColors.Red)), ("icp4", Png(16, SKColors.Blue)), ("ic09", Png(512, SKColors.Lime)), ("info", [1, 2, 3]));

        CollectionAssert.AreEqual(new[] { "ic07", "icp4", "ic09", "info" }, Icns.ReadElements(icns).Select(e => e.Type).ToArray());
        var image = Icns.Decode(icns, 64)!;
        Assert.AreEqual((64, 64), (image.Width, image.Height));
        Assert.AreEqual(255, image.Pixels[Center(64) + 2], "red: the 128 px image, not the 16 px one");
        var huge = Icns.Decode(icns, 600)!;
        Assert.AreEqual(255, huge.Pixels[Center(600) + 1], "nothing is large enough: the largest (green) is scaled up");
    }

    [TestMethod]
    public void ArgbImages_AreDecompressed()
    {
        // 16×16: alpha 128, red 255, green 0, blue 64 — each plane run-length encoded.
        var planes = Run(256, 128).Concat(Run(256, 255)).Concat(Run(256, 0)).Concat(Run(256, 64));
        var icns = Build(("ic04", [.. "ARGB"u8.ToArray(), .. planes]));

        var image = Icns.Decode(icns, 16)!;

        var pixel = image.Pixels.AsSpan(Center(16), 4).ToArray();
        CollectionAssert.AreEqual(new byte[] { 64, 0, 255, 128 }, pixel, "BGRA, straight alpha");
    }

    [TestMethod]
    public void ClassicImages_UseTheirMasks()
    {
        var rgb = Run(256, 10).Concat(Run(256, 20)).Concat(Run(256, 30)).ToArray();
        var mask = Enumerable.Repeat((byte)255, 256).ToArray();
        mask[(8 * 16) + 8] = 0;

        var image = Icns.Decode(Build(("is32", rgb), ("s8mk", mask)), 16)!;

        CollectionAssert.AreEqual(new byte[] { 30, 20, 10, 255 }, image.Pixels.AsSpan(0, 4).ToArray());
        Assert.AreEqual(0, image.Pixels[Center(16) + 3], "masked out");
    }

    [TestMethod]
    public void Compression_CopiesLiteralsAndRepeats()
    {
        // Literal run of 2 (control 1), then 0x80 + 1 = repeat 4 times, then literal of 1.
        byte[] data = [1, 7, 8, 0x81, 9, 0, 5];
        CollectionAssert.AreEqual(new byte[] { 7, 8, 9, 9, 9, 9, 5 }, Icns.Planes(data, size: 1, channels: 7));
        Assert.IsNull(Icns.Planes([0x85], 2, 1), "truncated");
        Assert.IsNull(Icns.Planes([0xFF, 1], 1, 1), "longer than the image");
    }

    [TestMethod]
    [DataRow(new byte[] { 1, 2, 3 })]
    [DataRow(new byte[] { (byte)'i', (byte)'c', (byte)'n', (byte)'s', 0, 0, 0, 16, (byte)'i', (byte)'c', (byte)'0', (byte)'7', 0, 0, 0, 200 })]
    public void BrokenFiles_GiveNoIcon(byte[] data)
    {
        Assert.IsNull(Icns.Decode(data, 32));
    }

    [TestMethod]
    public void JpegTwoThousand_IsSkippedForAnotherImage()
    {
        byte[] jp2 = [0, 0, 0, 0x0C, (byte)'j', (byte)'P', 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A];
        var icns = Build(("ic08", jp2), ("ic07", Png(128, SKColors.Red)));

        Assert.AreEqual(255, Icns.Decode(icns, 256)!.Pixels[Center(256) + 2]);
    }

    [TestMethod]
    public void PremultipliedPixels_BecomeStraight()
    {
        byte[] pixels = [64, 32, 0, 128, 10, 20, 30, 255, 0, 0, 0, 0];

        Icns.Unpremultiply(pixels);

        CollectionAssert.AreEqual(new byte[] { 128, 64, 0, 128, 10, 20, 30, 255, 0, 0, 0, 0 }, pixels);
    }
}

/// <summary>Real macOS behaviour; these run on the macOS CI runner and are skipped elsewhere.</summary>
[TestClass]
public sealed class MacNativeTests
{
    [TestInitialize]
    public void MacOnly()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Inconclusive("macOS only.");
        }
    }

    [TestMethod]
    public void InstalledApps_AreFound_WithIcons()
    {
        var apps = AppBundles.Scan(AppBundles.ApplicationDirectories(), AppBundles.ExtraBundles, AppBundles.LanguageFolders(), CancellationToken.None);

        var ids = apps.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("mac:com.apple.finder", ids);
        Assert.Contains("mac:com.apple.calculator", ids);
        Assert.AreEqual(apps.Count, ids.Count, "unique IDs");

        var calculator = apps.Single(a => a.Id == "mac:com.apple.calculator");
        var icon = new MacIconProvider().GetIconAsync(calculator, 64, CancellationToken.None).GetAwaiter().GetResult();
        Assert.IsNotNull(icon, calculator.IconPath ?? "no .icns");
        Assert.IsTrue(Enumerable.Range(0, icon.Pixels.Length / 4).Any(i => icon.Pixels[(i * 4) + 3] > 0));
    }

    [TestMethod]
    public void AppsWithoutAnIcnsFile_GetFindersIcon()
    {
        var finder = new AppEntry { Id = "x", DisplayName = "Finder", LaunchTarget = "/System/Library/CoreServices/Finder.app" };

        var icon = new MacIconProvider().GetIconAsync(finder, 32, CancellationToken.None).GetAwaiter().GetResult();

        Assert.IsNotNull(icon);
        Assert.AreEqual(32 * 32 * 4, icon.Pixels.Length);
        Assert.IsTrue(icon.Pixels.Where((_, i) => i % 4 == 3).Any(a => a > 0));
    }

    [TestMethod]
    public void ThePointerAndSystemDetails_AreRead()
    {
        Assert.IsNotNull(new MacWindowPlacementService().GetCursorPosition());
        _ = new MacWindowPlacementService().GetActiveWindowCenter();
        _ = new MacSystemPreferences().PrefersReducedMotion;

        var info = new MacSystemInfoService().GetInfo();
        Assert.IsTrue(info.Any(i => i.Label == "Processor" && i.Value.Length > 0), "sysctl brand string");
        Assert.IsTrue(info.Any(i => i.Section == "Storage" && i.Label == "Macintosh HD"));
    }

    [TestMethod]
    public void Copies_AreRecorded_AndConcealedOnesAreNot()
    {
        using var monitor = new MacClipboardMonitor(interval: TimeSpan.FromMilliseconds(50));
        var copies = new List<string>();
        using var copied = new SemaphoreSlim(0);
        monitor.TextCopied += (_, e) =>
        {
            lock (copies)
            {
                copies.Add(e.Text);
            }

            copied.Release();
        };
        Assert.IsTrue(monitor.Start());

        var marker = "keynova-test-" + Guid.NewGuid().ToString("n");
        if (!SetPasteboard(marker, concealed: false))
        {
            Assert.Inconclusive("The pasteboard isn't available in this session.");
        }

        Assert.IsTrue(copied.Wait(TimeSpan.FromSeconds(5)), "the copy was noticed");
        SetPasteboard("hunter2", concealed: true);
        Assert.IsFalse(copied.Wait(TimeSpan.FromMilliseconds(600)), "password manager copies are skipped");
        monitor.Stop();

        lock (copies)
        {
            CollectionAssert.AreEqual(new[] { marker }, copies);
        }
    }

    private static bool SetPasteboard(string text, bool concealed)
    {
        using var pool = new ObjC.AutoreleasePool();
        var pasteboard = ObjC.Send(ObjC.Class("NSPasteboard"), ObjC.Sel.GeneralPasteboard);
        var before = ObjC.SendLong(pasteboard, ObjC.Sel.ChangeCount);
        ObjC.Send(pasteboard, ObjC.sel_registerName("clearContents"));
        var setString = ObjC.sel_registerName("setString:forType:");
        ObjC.SendBool(pasteboard, setString, ObjC.String(text), ObjC.String("public.utf8-plain-text"));
        if (concealed)
        {
            ObjC.SendBool(pasteboard, setString, ObjC.String(string.Empty), ObjC.String("org.nspasteboard.ConcealedType"));
        }

        return ObjC.SendLong(pasteboard, ObjC.Sel.ChangeCount) != before;
    }
}
