using Keynova.Domain.Applications;

namespace Keynova.Platform.Linux.Desktop;

/// <summary>Finds applications from .desktop files in the XDG data directories, in their order of precedence.</summary>
public static class DesktopApplications
{
    public const string IdPrefix = "xdg:";

    /// <summary>applications/ under XDG_DATA_HOME, then XDG_DATA_DIRS, then Flatpak and Snap exports if missing.</summary>
    public static IReadOnlyList<string> ApplicationDirectories(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var home = environment("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataHome = environment("XDG_DATA_HOME") is { Length: > 0 } configured ? configured : Path.Combine(home, ".local", "share");
        var dataDirs = (environment("XDG_DATA_DIRS") is { Length: > 0 } dirs ? dirs : "/usr/local/share:/usr/share")
            .Split(':', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<string> roots =
        [
            dataHome,
            .. dataDirs,
            Path.Combine(home, ".local", "share", "flatpak", "exports", "share"),
            "/var/lib/flatpak/exports/share",
        ];
        return roots
            .Select(r => Path.Combine(r.TrimEnd('/'), "applications"))
            .Append("/var/lib/snapd/desktop/applications")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Scans <paramref name="directories"/>; the first file with a given desktop file ID wins, so a user's copy in
    /// ~/.local/share/applications overrides (or hides, with Hidden=true) the system one.
    /// </summary>
    public static IReadOnlyList<AppEntry> Scan(IReadOnlyList<string> directories, IReadOnlyList<string> desktops, string? locale, CancellationToken cancellationToken, string? path = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var apps = new List<AppEntry>();
        foreach (var directory in directories)
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.desktop", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 })
                    .Order(StringComparer.Ordinal)
                    .ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = DesktopFileId(directory, file);
                if (!seen.Add(id))
                {
                    continue;
                }

                if (DesktopEntry.Load(file) is { } entry && ToApp(id, file, entry, desktops, locale, path) is { } app)
                {
                    apps.Add(app);
                }
            }
        }

        return apps;
    }

    /// <summary>"kde/org.kde.dolphin.desktop" under applications/ has the ID "kde-org.kde.dolphin.desktop".</summary>
    public static string DesktopFileId(string directory, string file) =>
        Path.GetRelativePath(directory, file).Replace('/', '-');

    public static AppEntry? ToApp(string id, string file, DesktopEntry entry, IReadOnlyList<string> desktops, string? locale, string? path = null)
    {
        if (entry.Hidden || entry.NoDisplay || !string.Equals(entry.Type, "Application", StringComparison.Ordinal) || !entry.IsShownIn(desktops))
        {
            return null;
        }

        var name = entry.GetLocalized("Name", locale);
        if (string.IsNullOrWhiteSpace(name) || entry.Exec is not { Length: > 0 } exec)
        {
            return null;
        }

        // TryExec names a program that must be installed for the entry to be usable.
        if (entry.TryExec is { Length: > 0 } tryExec && PathLookup.Find(tryExec, path) is null)
        {
            return null;
        }

        var arguments = ExecLine.Parse(exec, name, entry.Icon, file);
        var program = arguments is { Count: > 0 } ? PathLookup.Find(arguments[0], path) : null;
        var keywords = entry.GetList("Keywords", locale)
            .Concat(entry.GetLocalized("GenericName", locale) is { Length: > 0 } generic ? [generic] : [])
            .Where(k => !k.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new AppEntry
        {
            Id = IdPrefix + id,
            DisplayName = name.Trim(),
            LaunchTarget = file,
            ExecutablePath = program,
            WorkingDirectory = entry.WorkingDirectory,
            Description = entry.GetLocalized("Comment", locale),
            IconPath = entry.Icon,
            Keywords = keywords,
            Source = ApplicationSource.DesktopEntry,
        };
    }

    /// <summary>Executables, AppImages and .desktop files in folders the user added in Settings.</summary>
    public static IReadOnlyList<AppEntry> ScanFolders(IReadOnlyList<string> folders, IReadOnlyList<string> desktops, string? locale, CancellationToken cancellationToken)
    {
        var apps = new List<AppEntry>();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 }).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (file.EndsWith(".desktop", StringComparison.Ordinal))
                {
                    if (DesktopEntry.Load(file) is { } entry && ToApp("manual-" + Path.GetRelativePath(folder, file).Replace('/', '-'), file, entry, desktops, locale) is { } app)
                    {
                        apps.Add(app with { Source = ApplicationSource.Manual });
                    }
                }
                else if (PathLookup.IsExecutable(file) && !Path.GetFileName(file).StartsWith('.'))
                {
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
        }

        return apps;
    }
}
