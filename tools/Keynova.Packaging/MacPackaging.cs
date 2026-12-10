using System.Buffers.Binary;
using System.Security;

namespace Keynova.Packaging;

/// <summary>
/// Builds Keynova.app (Info.plist, icon, the published build in Contents/MacOS and its bundled extensions in
/// Contents/Resources) and the folder the disk image is made from. Signing, the disk image and notarization are done
/// by the workflow with Apple's tools.
/// </summary>
public static class MacPackaging
{
    /// <summary>.NET 10 runs on macOS 14 and later.</summary>
    public const string MinimumSystemVersion = "14.0";

    public sealed record Layout(string AppBundle, string DiskImageRoot, string Entitlements);

    public static Layout Prepare(Release release, string publishDirectory, string outputDirectory, string repositoryRoot)
    {
        if (release.Os != TargetOs.MacOS)
        {
            throw new ArgumentException("Not a macOS build.", nameof(release));
        }

        var root = Files.Fresh(Path.Combine(outputDirectory, "dmg"));
        var app = Path.Combine(root, Release.Name + ".app");
        var contents = Path.Combine(app, "Contents");
        Files.CopyDirectory(publishDirectory, Path.Combine(contents, "MacOS"));

        // Contents/MacOS holds code: codesign takes a folder there with a dot in its name (keynova.themes) for a
        // nested bundle and refuses to sign the app. The extensions are data; Keynova finds them in Resources.
        var extensions = Path.Combine(contents, "MacOS", "extensions");
        if (Directory.Exists(extensions))
        {
            Directory.CreateDirectory(Path.Combine(contents, "Resources"));
            Directory.Move(extensions, Path.Combine(contents, "Resources", "extensions"));
        }

        LinuxPackaging.AddNotices(repositoryRoot, Path.Combine(contents, "Resources"));
        Files.MarkExecutable(Path.Combine(contents, "MacOS", Release.Executable));
        Files.Write(Path.Combine(contents, "Info.plist"), InfoPlist(release));
        Files.Write(Path.Combine(contents, "PkgInfo"), "APPL????");
        File.WriteAllBytes(Path.Combine(contents, "Resources", "keynova.icns"), Icns(File.ReadAllBytes(Path.Combine(repositoryRoot, "assets", "keynova.png"))));

        // Drag-to-install: the disk image shows the app next to a link to /Applications.
        File.CreateSymbolicLink(Path.Combine(root, "Applications"), "/Applications");

        var entitlements = Path.Combine(outputDirectory, "keynova.entitlements");
        Files.Write(entitlements, Entitlements());
        return new Layout(app, root, entitlements);
    }

    public static string InfoPlist(Release release) =>
        Plist(
            ("CFBundleDevelopmentRegion", "en"),
            ("CFBundleDisplayName", Release.Name),
            ("CFBundleExecutable", Release.Executable),
            ("CFBundleIconFile", "keynova"),
            ("CFBundleIdentifier", Release.BundleIdentifier),
            ("CFBundleInfoDictionaryVersion", "6.0"),
            ("CFBundleName", Release.Name),
            ("CFBundlePackageType", "APPL"),
            ("CFBundleShortVersionString", release.Version),
            ("CFBundleVersion", release.Version),
            ("LSApplicationCategoryType", "public.app-category.productivity"),
            ("LSMinimumSystemVersion", MinimumSystemVersion),

            // A launcher lives in the menu bar, not the Dock (the app also asks for this when it starts).
            ("LSUIElement", true),
            ("NSHighResolutionCapable", true),
            ("NSPrincipalClass", "NSApplication"),

            // Shown when Sign Out / Restart / Shut Down ask System Events through osascript.
            ("NSAppleEventsUsageDescription", "Keynova asks macOS to sign out, restart or shut down when you choose those commands."),
            ("NSHumanReadableCopyright", "Copyright © Keynova contributors"));

    /// <summary>
    /// The hardened runtime needs these for .NET: the JIT writes executable code, and Apple Events for the power
    /// commands. Nothing else (no library validation exceptions: every bundled library is signed with the app).
    /// </summary>
    public static string Entitlements() =>
        Plist(
            ("com.apple.security.cs.allow-jit", true),
            ("com.apple.security.cs.allow-unsigned-executable-memory", true),
            ("com.apple.security.automation.apple-events", true));

    /// <summary>
    /// An .icns holding the 512 px PNG as both 512x512 and 256x256@2x; macOS scales it for smaller sizes.
    /// </summary>
    public static byte[] Icns(byte[] png512)
    {
        if (png512.Length < 24 || BinaryPrimitives.ReadUInt32BigEndian(png512.AsSpan(16)) != 512 || BinaryPrimitives.ReadUInt32BigEndian(png512.AsSpan(20)) != 512)
        {
            throw new ArgumentException("The icon must be a 512x512 PNG.", nameof(png512));
        }

        string[] types = ["ic09", "ic14"];
        var length = 8 + types.Length * (8 + png512.Length);
        var icns = new byte[length];
        "icns"u8.CopyTo(icns);
        BinaryPrimitives.WriteUInt32BigEndian(icns.AsSpan(4), (uint)length);
        var offset = 8;
        foreach (var type in types)
        {
            System.Text.Encoding.ASCII.GetBytes(type).CopyTo(icns, offset);
            BinaryPrimitives.WriteUInt32BigEndian(icns.AsSpan(offset + 4), (uint)(8 + png512.Length));
            png512.CopyTo(icns, offset + 8);
            offset += 8 + png512.Length;
        }

        return icns;
    }

    private static string Plist(params (string Key, object Value)[] entries)
    {
        var body = string.Concat(entries.Select(e => $"\n  <key>{SecurityElement.Escape(e.Key)}</key>\n  " + e.Value switch
        {
            true => "<true/>",
            false => "<false/>",
            var value => $"<string>{SecurityElement.Escape(value.ToString())}</string>",
        }));
        return LinuxPackaging.Lf($"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>{body}
            </dict>
            </plist>

            """);
    }
}
