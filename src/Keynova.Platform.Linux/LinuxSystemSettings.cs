using System.ComponentModel;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Linux.Desktop;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.Linux;

/// <summary>
/// The panels of the desktop's settings app, read from the hidden .desktop files they install:
/// gnome-*-panel.desktop (GNOME Settings), budgie-*-panel.desktop (Budgie Control Center) and kcm_*.desktop
/// (KDE System Settings). Only panels shown in the current desktop (OnlyShowIn/NotShowIn) whose program is installed
/// are offered, so their names, keywords and translations are the desktop's own. The settings on a panel
/// (<see cref="LinuxPanelSettings"/>) follow the panels, each opening the panel it is on.
/// </summary>
public sealed class LinuxSystemSettings : ISystemSettingsService
{
    /// <summary>The panel's name in the tables of settings is its file name between Prefix and Suffix.</summary>
    private static readonly (string Prefix, string Suffix, string Location, bool Kde)[] Panels =
    [
        ("gnome-", "-panel.desktop", "Settings", false),
        ("budgie-", "-panel.desktop", "Budgie Control Center", false),
        ("kcm_", ".desktop", "System Settings", true),
    ];

    private readonly IProcessRunner _runner;
    private readonly LinuxSession _session;
    private readonly IReadOnlyList<string>? _directories;
    private readonly string? _path;
    private readonly string? _locale;
    private readonly ILogger _logger;
    private volatile Dictionary<string, IReadOnlyList<string>> _commands = new(StringComparer.Ordinal);

    /// <param name="directories">applications/ folders in order of precedence; the XDG ones by default.</param>
    /// <param name="path">The PATH programs are looked up in; the process's by default.</param>
    public LinuxSystemSettings(
        IProcessRunner runner,
        LinuxSession session,
        IReadOnlyList<string>? directories = null,
        string? path = null,
        string? locale = null,
        ILogger<LinuxSystemSettings>? logger = null)
    {
        _runner = runner;
        _session = session;
        _directories = directories;
        _path = path;
        _locale = locale;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>Settings panels belong to a desktop environment; without XDG_CURRENT_DESKTOP there is none to ask.</summary>
    public bool IsSupported => _session.Desktops.Count > 0;

    public string? UnavailableReason => IsSupported ? null : "Needs a desktop session with a settings app, such as GNOME or KDE Plasma.";

    public ValueTask<IReadOnlyList<SystemSettingsPage>> LoadPagesAsync(CancellationToken cancellationToken) =>
        IsSupported
            ? new ValueTask<IReadOnlyList<SystemSettingsPage>>(Task.Run(() => Scan(cancellationToken), cancellationToken))
            : ValueTask.FromResult<IReadOnlyList<SystemSettingsPage>>([]);

    public Task<LaunchResult> OpenAsync(SystemSettingsPage page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (!_commands.TryGetValue(page.Id, out var command))
        {
            return Task.FromResult(LaunchResult.Failed($"{page.Title} isn't a settings page Keynova knows."));
        }

        return Task.Run(() =>
        {
            try
            {
                _runner.Start(command[0], command.Skip(1).ToArray(), null);
                return LaunchResult.Success;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                _logger.LogWarning(ex, "Couldn't open the {Page} settings", page.Title);
                return LaunchResult.Failed($"Couldn't open {page.Title}: {ex.Message}");
            }
        }, cancellationToken);
    }

    /// <summary>Reads the panel files: a few dozen small files, matched by name so nothing else is opened.</summary>
    internal IReadOnlyList<SystemSettingsPage> Scan(CancellationToken cancellationToken)
    {
        var directories = _directories ?? DesktopApplications.ApplicationDirectories();
        var locale = _locale ?? DesktopEntry.UserLocale();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pages = new List<SystemSettingsPage>();
        var settings = new List<SystemSettingsPage>();
        var commands = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var directory in directories)
        {
            foreach (var (prefix, suffix, location, kde) in Panels)
            {
                string[] files;
                try
                {
                    // Panels sit at the top of applications/; sorted so the order is the same on every run.
                    files = Directory.Exists(directory) ? Directory.GetFiles(directory, prefix + "*" + suffix, SearchOption.TopDirectoryOnly) : [];
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                Array.Sort(files, StringComparer.Ordinal);
                foreach (var file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // The first file with an ID wins: a copy in ~/.local/share/applications overrides or (Hidden) hides the system one.
                    var id = Path.GetFileName(file);
                    if (!seen.Add(id) || DesktopEntry.Load(file) is not { } entry || ToPage(id, file, entry, location, locale) is not { } page)
                    {
                        continue;
                    }

                    pages.Add(page.Page);
                    commands[id] = page.Command;

                    // The settings on the panel: found by their own names, opened with the panel's command.
                    if (id.Length <= prefix.Length + suffix.Length
                        || !(kde ? LinuxPanelSettings.Kde : LinuxPanelSettings.Gnome).TryGetValue(id[prefix.Length..^suffix.Length], out var rows))
                    {
                        continue;
                    }

                    var where = location + " › " + page.Page.Title;
                    foreach (var row in rows)
                    {
                        var settingId = id + "#" + row.Name;
                        settings.Add(new SystemSettingsPage(settingId, row.Title, where, row.Keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
                        commands[settingId] = page.Command;
                    }
                }
            }
        }

        // Panels first, so browsing shows the settings app's own list before what is on each panel.
        pages.AddRange(settings);
        _commands = commands;
        return pages;
    }

    private (SystemSettingsPage Page, IReadOnlyList<string> Command)? ToPage(string id, string file, DesktopEntry entry, string location, string? locale)
    {
        // Panels are NoDisplay (they belong in the settings app, not the app grid), so that isn't checked.
        if (entry.Hidden || !string.Equals(entry.Type, "Application", StringComparison.Ordinal) || !entry.IsShownIn(_session.Desktops))
        {
            return null;
        }

        var name = entry.GetLocalized("Name", locale)?.Trim();
        if (string.IsNullOrEmpty(name) || entry.Exec is not { Length: > 0 } exec
            || (entry.TryExec is { Length: > 0 } tryExec && PathLookup.Find(tryExec, _path) is null)
            || ExecLine.Parse(exec, name, entry.Icon, file) is not { Count: > 0 } arguments
            || PathLookup.Find(arguments[0], _path) is not { } program)
        {
            return null;
        }

        var keywords = entry.GetList("Keywords", locale)
            // KDE separates its keywords with commas.
            .Concat(entry.GetLocalized("X-KDE-Keywords", locale)?.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries) ?? [])
            .Select(k => k.Trim())
            .Where(k => k.Length > 0 && !k.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return (new SystemSettingsPage(id, name, location, keywords), [program, .. arguments.Skip(1)]);
    }
}
