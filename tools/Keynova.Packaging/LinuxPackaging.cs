using System.Globalization;
using System.Text;

namespace Keynova.Packaging;

/// <summary>
/// Lays out the AppImage folder, the .deb tree and the .rpm tree and spec. The workflow then runs appimagetool,
/// dpkg-deb and rpmbuild on them. Installed packages put the app in /opt/keynova with /usr/bin/keynova pointing at it.
/// </summary>
public static class LinuxPackaging
{
    public const string InstallDirectory = "/opt/keynova";

    /// <summary>A native program needs the glibc it was linked with, or a newer one: Ubuntu 20.04's.</summary>
    public const string MinimumGlibc = "2.31";

    /// <summary>
    /// What the self-contained build still needs from the system: ICU (for culture-aware search), fontconfig and
    /// X11 (Avalonia). glibc must be at least the one in the container the release is compiled in (release.yml).
    /// Distributions name the ICU package by version, so the common ones are offered as alternatives.
    /// </summary>
    public static readonly string[] DebianDependencies =
    [
        $"libc6 (>= {MinimumGlibc})", "libgcc-s1", "libstdc++6", "zlib1g", "libfontconfig1", "libx11-6", "libice6", "libsm6",
        "libicu78 | libicu77 | libicu76 | libicu75 | libicu74 | libicu73 | libicu72 | libicu71 | libicu70 | libicu67",
    ];

    public static readonly string[] RpmDependencies = [$"glibc >= {MinimumGlibc}", "libstdc++", "zlib", "fontconfig", "libicu", "libX11", "libICE", "libSM"];

    public sealed record Layout(string AppDir, string DebianRoot, string RpmRoot, string RpmSpec);

    public static Layout Prepare(Release release, string publishDirectory, string outputDirectory, string repositoryRoot, string maintainer)
    {
        if (release.Os != TargetOs.Linux)
        {
            throw new ArgumentException("Not a Linux build.", nameof(release));
        }

        var icon = Path.Combine(repositoryRoot, "assets", "keynova.png");

        // AppImage: everything inside one folder that AppRun starts from.
        var appDir = Files.Fresh(Path.Combine(outputDirectory, "AppDir"));
        Files.CopyPublished(publishDirectory, Path.Combine(appDir, "usr", "lib", Release.PackageName));
        AddNotices(repositoryRoot, Path.Combine(appDir, "usr", "lib", Release.PackageName));
        Files.Write(Path.Combine(appDir, "AppRun"), AppRun(), executable: true);
        Files.Write(Path.Combine(appDir, "keynova.desktop"), DesktopEntry());
        Files.Write(Path.Combine(appDir, "usr", "share", "applications", "keynova.desktop"), DesktopEntry());
        File.Copy(icon, Path.Combine(appDir, "keynova.png"));
        File.Copy(icon, Path.Combine(appDir, ".DirIcon"));
        CopyIcon(icon, appDir);
        Files.MarkExecutable(Path.Combine(appDir, "usr", "lib", Release.PackageName, Release.Executable));

        var debRoot = Files.Fresh(Path.Combine(outputDirectory, "deb"));
        InstallTree(publishDirectory, debRoot, repositoryRoot, icon);
        Files.Write(Path.Combine(debRoot, "usr", "share", "doc", Release.PackageName, "copyright"), File.ReadAllText(Path.Combine(repositoryRoot, "LICENSE")));
        var installedKilobytes = (Files.Size(debRoot) + 1023) / 1024;
        Directory.CreateDirectory(Path.Combine(debRoot, "DEBIAN"));
        Files.MarkDirectory(Path.Combine(debRoot, "DEBIAN"));
        Files.Write(Path.Combine(debRoot, "DEBIAN", "control"), DebianControl(release, maintainer, installedKilobytes));

        var rpmRoot = Files.Fresh(Path.Combine(outputDirectory, "rpm-root"));
        InstallTree(publishDirectory, rpmRoot, repositoryRoot, icon);
        var spec = Path.Combine(outputDirectory, "keynova.spec");
        Files.Write(spec, RpmSpec(release, Path.GetFullPath(rpmRoot)));

        return new Layout(appDir, debRoot, rpmRoot, spec);
    }

    public static string AppRun() => Lf(
        """
        #!/bin/sh
        # Starts Keynova from inside the AppImage; arguments are passed through unchanged.
        HERE="$(dirname "$(readlink -f "$0")")"
        exec "$HERE/usr/lib/keynova/keynova" "$@"

        """);

    public static string DesktopEntry() => Lf(
        $"""
        [Desktop Entry]
        Type=Application
        Name={Release.Name}
        GenericName=Launcher
        Comment={Release.Summary}
        Exec={Release.Executable}
        Icon=keynova
        Terminal=false
        Categories=Utility;
        Keywords=launcher;search;run;
        StartupNotify=false

        """);

    public static string DebianControl(Release release, string maintainer, long installedKilobytes)
    {
        if (string.IsNullOrWhiteSpace(maintainer) || maintainer.Contains('\n'))
        {
            throw new ArgumentException("The maintainer must be one line, like 'Name <email>'.", nameof(maintainer));
        }

        return Lf($"""
            Package: {Release.PackageName}
            Version: {release.Version}
            Architecture: {release.DebianArchitecture}
            Maintainer: {maintainer.Trim()}
            Installed-Size: {installedKilobytes.ToString(CultureInfo.InvariantCulture)}
            Depends: {string.Join(", ", DebianDependencies)}
            Section: utils
            Priority: optional
            Homepage: {Release.Homepage}
            Description: {Release.Summary}
             Keynova opens applications, runs commands and finds files from one
             keyboard shortcut. It runs locally and sends no telemetry.

            """);
    }

    public static string RpmSpec(Release release, string root) => Lf(
        $$"""
        # The tree is already laid out (and the .NET binaries must not be stripped or scanned for dependencies).
        %global debug_package %{nil}
        %global __os_install_post %{nil}
        %define _build_id_links none

        Name:           {{Release.PackageName}}
        Version:        {{release.Version}}
        Release:        1
        Summary:        {{Release.Summary}}
        License:        MIT
        URL:            {{Release.Homepage}}
        BuildArch:      {{release.RpmArchitecture}}
        AutoReqProv:    no
        Requires:       {{string.Join(" ", RpmDependencies)}}

        %description
        Keynova opens applications, runs commands and finds files from one keyboard
        shortcut. It runs locally and sends no telemetry.

        %install
        mkdir -p %{buildroot}
        cp -a "{{ShellSafe(root)}}/." %{buildroot}/

        %files
        {{InstallDirectory}}
        /usr/bin/{{Release.Executable}}
        /usr/share/applications/keynova.desktop
        /usr/share/icons/hicolor/512x512/apps/keynova.png

        """);

    /// <summary>The spec's install step is a shell script; a path that would need quoting tricks is refused instead.</summary>
    internal static string ShellSafe(string path) =>
        path.IndexOfAny(['"', '$', '`', '\\', '%', '\n']) < 0
            ? path
            : throw new ArgumentException($"The staging path can't contain quotes, $, `, \\, % or line breaks: {path}", nameof(path));

    private static void InstallTree(string publishDirectory, string root, string repositoryRoot, string icon)
    {
        var app = Path.Combine(root, InstallDirectory.TrimStart('/'));
        Files.CopyPublished(publishDirectory, app);
        AddNotices(repositoryRoot, app);
        Files.MarkExecutable(Path.Combine(app, Release.Executable));
        Directory.CreateDirectory(Path.Combine(root, "usr", "bin"));
        File.CreateSymbolicLink(Path.Combine(root, "usr", "bin", Release.Executable), $"../..{InstallDirectory}/{Release.Executable}");
        Files.Write(Path.Combine(root, "usr", "share", "applications", "keynova.desktop"), DesktopEntry());
        CopyIcon(icon, root);
    }

    private static void CopyIcon(string icon, string root)
    {
        var directory = Path.Combine(root, "usr", "share", "icons", "hicolor", "512x512", "apps");
        Directory.CreateDirectory(directory);
        File.Copy(icon, Path.Combine(directory, "keynova.png"), overwrite: true);
    }

    /// <summary>Raw string literals take the line endings of the checkout (CRLF on Windows); packages need LF.</summary>
    internal static string Lf(string text) => text.ReplaceLineEndings("\n");

    internal static void AddNotices(string repositoryRoot, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var name in new[] { "LICENSE", "THIRD-PARTY-NOTICES.txt" })
        {
            File.Copy(Path.Combine(repositoryRoot, name), Path.Combine(destination, name), overwrite: true);
        }
    }
}
