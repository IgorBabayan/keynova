using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Keynova.Domain.Applications;

namespace Keynova.Platform.Windows.Discovery;

/// <summary>
/// Turns Start Menu shortcuts (and executables in user-configured folders) into application entries.
/// Shortcuts are launched through the shell as-is, so their arguments, working directory and
/// "run as" settings are honoured exactly as Windows would.
/// </summary>
public static partial class StartMenuScanner
{
    private static readonly Regex UninstallWord = UninstallWordRegex();

    private static readonly FrozenSet<string> IgnoredTargetExtensions = new[]
    {
        ".txt", ".chm", ".hlp", ".pdf", ".htm", ".html", ".url", ".rtf", ".ini", ".log", ".md", ".xml", ".doc", ".docx",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        MaxRecursionDepth = 6,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    /// <param name="startMenuRoots">Start Menu folders, user folder first so its entries win duplicates.</param>
    /// <param name="additionalDirectories">User-configured folders; shortcuts and executables are taken from them.</param>
    /// <param name="resolveIndirectString">
    /// Turns a resource reference such as "@%SystemRoot%\system32\shell32.dll,-22534" into its text. Each distinct
    /// reference is resolved once per scan. Without it, such comments are left out.
    /// </param>
    public static IReadOnlyList<AppEntry> Scan(
        IReadOnlyList<string> startMenuRoots,
        IReadOnlyList<string> additionalDirectories,
        CancellationToken cancellationToken,
        Func<string, string?>? resolveIndirectString = null)
    {
        var entries = new List<AppEntry>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Func<string, string?>? resolve = null;
        if (resolveIndirectString is not null)
        {
            var resolved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            resolve = source =>
            {
                if (!resolved.TryGetValue(source, out var text))
                {
                    resolved[source] = text = resolveIndirectString(source);
                }

                return text;
            };
        }

        foreach (var root in startMenuRoots)
        {
            ScanRoot(root, includeExecutables: false, entries, seenIds, seenTargets, resolve, cancellationToken);
        }

        foreach (var directory in additionalDirectories)
        {
            ScanRoot(directory, includeExecutables: true, entries, seenIds, seenTargets, resolve, cancellationToken);
        }

        entries.Sort(static (a, b) =>
        {
            var byName = string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : string.CompareOrdinal(a.Id, b.Id);
        });
        return entries;
    }

    /// <summary>
    /// A shortcut's Comment, as shown under the name and searched: trimmed, with resource references
    /// ("@shell32.dll,-22534", "@{Package?ms-resource://…}") resolved, and null when there is no usable text.
    /// </summary>
    internal static string? ShortcutComment(string? description, Func<string, string?>? resolveIndirectString)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var text = description.Trim();
        if (IsIndirectString(text))
        {
            text = resolveIndirectString?.Invoke(text)?.Trim();
        }

        return string.IsNullOrEmpty(text) ? null : text;
    }

    internal static bool IsIndirectString(string text) =>
        text.Length > 1 && text[0] == '@' && (text[1] == '{' || text.Contains(",-", StringComparison.Ordinal));

    internal static bool IsUninstaller(string name, string? target)
    {
        // Whole word, so "Uninstall Firefox" is skipped but an app such as "Revo Uninstaller" is kept.
        if (UninstallWord.IsMatch(name))
        {
            return true;
        }

        if (target is null)
        {
            return false;
        }

        var file = PathNames.GetFileNameWithoutExtension(target);
        if (file.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && !file.StartsWith("uninstaller", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // e.g. Mozilla's "...\uninstall\helper.exe"
        var directory = target[..Math.Max(0, target.Length - PathNames.GetFileName(target).Length)].TrimEnd('\\', '/');
        return PathNames.GetFileName(directory).Equals("uninstall", StringComparison.OrdinalIgnoreCase);
    }

    private static void ScanRoot(
        string root,
        bool includeExecutables,
        List<AppEntry> entries,
        HashSet<string> seenIds,
        HashSet<string> seenTargets,
        Func<string, string?>? resolveIndirectString,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return;
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*", Enumeration);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(file);
            var entry = extension.ToLowerInvariant() switch
            {
                ".lnk" => FromShortcut(root, file, resolveIndirectString),
                ".appref-ms" => FromPlainFile(root, file, executablePath: null),
                ".exe" when includeExecutables => FromPlainFile(root, file, executablePath: file),
                _ => null,
            };

            if (entry is null || !seenIds.Add(entry.Id))
            {
                continue;
            }

            var targetKey = (entry.ExecutablePath ?? entry.LaunchTarget) + "|" + entry.Arguments + "|" + entry.DisplayName;
            if (seenTargets.Add(targetKey))
            {
                entries.Add(entry);
            }
        }
    }

    private static AppEntry? FromShortcut(string root, string file, Func<string, string?>? resolveIndirectString)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var link = ShellLinkReader.ReadFile(file);
        if (link is null)
        {
            return null;
        }

        var target = link.TargetPath;
        if (target is null && link.RelativePath is { } relative)
        {
            target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, relative));
        }

        if (target is not null)
        {
            if (target.Contains("://", StringComparison.Ordinal) || IgnoredTargetExtensions.Contains(Path.GetExtension(target)))
            {
                return null;
            }
        }

        if (IsUninstaller(name, target))
        {
            return null;
        }

        return new AppEntry
        {
            Id = MakeId(root, file),
            DisplayName = name,
            LaunchTarget = file,
            ExecutablePath = target,
            WorkingDirectory = link.WorkingDirectory,
            Description = ShortcutComment(link.Description, resolveIndirectString),
            IconPath = link.IconLocation ?? target ?? file,
            IconIndex = link.IconLocation is null ? 0 : link.IconIndex,
            Keywords = BuildKeywords(root, file),
            Source = ApplicationSource.StartMenu,
        };
    }

    private static AppEntry? FromPlainFile(string root, string file, string? executablePath)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        if (IsUninstaller(name, executablePath))
        {
            return null;
        }

        return new AppEntry
        {
            Id = MakeId(root, file),
            DisplayName = name,
            LaunchTarget = file,
            ExecutablePath = executablePath,
            IconPath = file,
            Keywords = BuildKeywords(root, file),
            Source = executablePath is null ? ApplicationSource.StartMenu : ApplicationSource.Manual,
        };
    }

    /// <summary>Folder names ("JetBrains", "Microsoft Office Tools") make useful search keywords.</summary>
    private static IReadOnlyList<string> BuildKeywords(string root, string file)
    {
        var relativeDirectory = Path.GetDirectoryName(Path.GetRelativePath(root, file));
        if (string.IsNullOrEmpty(relativeDirectory))
        {
            return [];
        }

        return relativeDirectory
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !part.Equals("Programs", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    /// <summary>Stable across runs, so favorites and per-app settings survive reindexing.</summary>
    private static string MakeId(string root, string file) =>
        "win:" + Path.GetRelativePath(root, file).Replace('\\', '/').ToLowerInvariant();

    [GeneratedRegex(@"\buninstall\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UninstallWordRegex();
}
