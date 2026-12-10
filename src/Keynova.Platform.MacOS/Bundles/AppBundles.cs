using System.Globalization;
using Keynova.Domain.Applications;

namespace Keynova.Platform.MacOS.Bundles;

/// <summary>What Keynova reads from one .app bundle's Info.plist.</summary>
public sealed record BundleInfo(
    string? Identifier,
    string? Name,
    string? DisplayName,
    string? Executable,
    string? IconFile,
    string? PackageType,
    bool BackgroundOnly,
    bool HasLocalizedDisplayName,
    string InfoDirectory)
{
    public static BundleInfo? From(object? plist, string infoDirectory) =>
        plist is IReadOnlyDictionary<string, object?> info
            ? new BundleInfo(
                info.GetString("CFBundleIdentifier"),
                info.GetString("CFBundleName"),
                info.GetString("CFBundleDisplayName"),
                info.GetString("CFBundleExecutable"),
                info.GetString("CFBundleIconFile"),
                info.GetString("CFBundlePackageType"),
                info.GetBool("LSBackgroundOnly"),
                info.GetBool("LSHasLocalizedDisplayName"),
                infoDirectory)
            : null;
}

/// <summary>Finds and reads application bundles the way Finder and Launchpad show them.</summary>
public static class AppBundles
{
    public const string IdPrefix = "mac:";

    /// <summary>Where macOS keeps applications, most specific first (first bundle ID wins).</summary>
    public static IReadOnlyList<string> ApplicationDirectories(string? home = null)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return
        [
            "/Applications",
            "/System/Applications",
            Path.Combine(home, "Applications"),
            "/System/Library/CoreServices/Applications",
        ];
    }

    /// <summary>Single apps that live outside the application folders but people launch.</summary>
    public static IReadOnlyList<string> ExtraBundles { get; } = ["/System/Library/CoreServices/Finder.app"];

    /// <summary>Preferred .lproj folder names for the user's language, most specific first.</summary>
    public static IReadOnlyList<string> LanguageFolders(CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        var names = new List<string>();
        if (!string.IsNullOrEmpty(culture.Name))
        {
            names.Add(culture.Name.Replace('-', '_'));
            names.Add(culture.Name);
            if (culture.Name.Contains('-'))
            {
                names.Add(culture.TwoLetterISOLanguageName);
            }
        }

        if (culture.TwoLetterISOLanguageName == "en" || names.Count == 0)
        {
            names.Add("en");
            names.Add("English");
        }

        return names.Distinct(StringComparer.Ordinal).Select(n => n + ".lproj").ToArray();
    }

    public static IReadOnlyList<AppEntry> Scan(IReadOnlyList<string> directories, IReadOnlyList<string> extraBundles, IReadOnlyList<string> languages, CancellationToken cancellationToken)
    {
        var apps = new List<AppEntry>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bundle in directories.SelectMany(d => FindBundles(d, maxDepth: 2)).Concat(extraBundles.Where(Directory.Exists)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!paths.Add(bundle) || Read(bundle, languages) is not { } app)
            {
                continue;
            }

            // Two copies with one bundle ID (say, two Xcode versions) both stay, the second keyed by path.
            apps.Add(ids.Add(app.Id) ? app : app with { Id = IdPrefix + "path:" + bundle });
        }

        return apps;
    }

    /// <summary>User folders: bundles anywhere inside, plus plain executables (scripts, command-line tools).</summary>
    public static IReadOnlyList<AppEntry> ScanFolders(IReadOnlyList<string> folders, IReadOnlyList<string> languages, CancellationToken cancellationToken)
    {
        var apps = new List<AppEntry>();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            foreach (var bundle in FindBundles(folder, maxDepth: 4))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Read(bundle, languages) is { } app)
                {
                    apps.Add(app with { Id = IdPrefix + "path:" + bundle, Source = ApplicationSource.Manual });
                }
            }

            foreach (var file in Executables(folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                apps.Add(new AppEntry
                {
                    Id = IdPrefix + "file:" + file,
                    DisplayName = Path.GetFileNameWithoutExtension(file),
                    LaunchTarget = file,
                    ExecutablePath = file,
                    Source = ApplicationSource.Manual,
                });
            }
        }

        return apps;
    }

    /// <summary>Reads one bundle; null for anything that isn't a launchable app.</summary>
    public static AppEntry? Read(string bundle, IReadOnlyList<string> languages)
    {
        // Mac apps keep Info.plist in Contents/; iOS apps on Apple silicon are wrapped, with it at the root.
        var contents = Path.Combine(bundle, "Contents");
        var info = BundleInfo.From(PropertyList.Load(Path.Combine(contents, "Info.plist")), contents)
            ?? BundleInfo.From(PropertyList.Load(Path.Combine(bundle, "WrappedBundle", "Info.plist")), Path.Combine(bundle, "WrappedBundle"));
        if (info is null || info.BackgroundOnly || (info.PackageType is { } type && NotApps.Contains(type)))
        {
            return null;
        }

        var fileName = Path.GetFileNameWithoutExtension(Path.TrimEndingDirectorySeparator(bundle));
        var localized = info.HasLocalizedDisplayName ? LocalizedName(info.InfoDirectory, languages) : null;
        var displayName = localized ?? fileName;
        var keywords = new[] { fileName, info.Name, info.DisplayName }
            .Where(k => !string.IsNullOrWhiteSpace(k) && !string.Equals(k, displayName, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var isMacApp = info.InfoDirectory.EndsWith("Contents", StringComparison.Ordinal);
        return new AppEntry
        {
            Id = IdPrefix + (info.Identifier ?? "path:" + bundle),
            DisplayName = displayName,
            LaunchTarget = bundle,
            ExecutablePath = info.Executable is { } exe && isMacApp ? Path.Combine(info.InfoDirectory, "MacOS", exe) : null,
            IconPath = info.IconFile is { } icon && isMacApp
                ? Path.Combine(info.InfoDirectory, "Resources", Path.HasExtension(icon) ? icon : icon + ".icns")
                : null,
            Keywords = keywords!,
            Source = ApplicationSource.Bundle,
        };
    }

    /// <summary>
    /// Package types that are never apps even inside a folder named .app. Apps aren't always "APPL":
    /// Finder, for one, is "FNDR".
    /// </summary>
    private static readonly HashSet<string> NotApps = new(StringComparer.Ordinal) { "BNDL", "FMWK", "XPC!", "KEXT" };

    public static string? BundleIdentifier(AppEntry entry) =>
        entry.Id.StartsWith(IdPrefix, StringComparison.Ordinal) && !entry.Id.AsSpan(IdPrefix.Length).StartsWith("path:") && !entry.Id.AsSpan(IdPrefix.Length).StartsWith("file:")
            ? entry.Id[IdPrefix.Length..]
            : null;

    private static string? LocalizedName(string infoDirectory, IReadOnlyList<string> languages)
    {
        // Newer system apps keep every language in one table instead of .lproj folders.
        if (PropertyList.Load(Path.Combine(infoDirectory, "Resources", "InfoPlist.loctable")) is IReadOnlyDictionary<string, object?> table)
        {
            foreach (var language in languages)
            {
                if (table.TryGetValue(language[..^".lproj".Length], out var entry) && entry is IReadOnlyDictionary<string, object?> strings
                    && (strings.GetString("CFBundleDisplayName") ?? strings.GetString("CFBundleName")) is { } name && !string.IsNullOrWhiteSpace(name))
                {
                    return name.Trim();
                }
            }
        }

        foreach (var language in languages)
        {
            var strings = StringsFile.Load(Path.Combine(infoDirectory, "Resources", language, "InfoPlist.strings"));
            if (strings.TryGetValue("CFBundleDisplayName", out var name) || strings.TryGetValue("CFBundleName", out name))
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return name.Trim();
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> FindBundles(string directory, int maxDepth)
    {
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((directory, 0));
        while (pending.Count > 0)
        {
            var (current, depth) = pending.Pop();
            string[] children;
            try
            {
                children = Directory.GetDirectories(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            Array.Sort(children, StringComparer.Ordinal);
            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (name.StartsWith('.'))
                {
                    continue;
                }

                if (name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                {
                    yield return child;
                }
                else if (depth + 1 < maxDepth && !IsPackage(name))
                {
                    pending.Push((child, depth + 1));
                }
            }
        }
    }

    /// <summary>Bundles of other kinds are opaque; never look inside them for apps.</summary>
    private static bool IsPackage(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".framework" or ".bundle" or ".plugin" or ".kext" or ".xpc" or ".appex" or ".photoslibrary" or ".pkg";

    private static IEnumerable<string> Executables(string folder)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true }).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in files)
        {
            if (!Path.GetFileName(file).StartsWith('.') && IsExecutable(file))
            {
                yield return file;
            }
        }
    }

    internal static bool IsExecutable(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            return (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
