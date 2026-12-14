using System.Text;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Linux.Desktop;

namespace Keynova.Platform.Linux;

/// <summary>
/// The user's applications menu entry: $XDG_DATA_HOME/applications/keynova.desktop with the icon in the user's
/// hicolor theme. Same desktop file ID as the packages' entry, so on a package install it takes that entry's place
/// rather than adding a second one. The file is the source of truth.
/// </summary>
/// <param name="program">The program that starts this copy of Keynova (the .AppImage file inside an AppImage).</param>
/// <param name="icon">The 512×512 PNG to install; Keynova's own icon by default.</param>
public sealed class LinuxApplicationMenuService(IReadOnlyList<string> program, Func<string, string?>? environment = null, Func<Stream?>? icon = null) : IApplicationMenuService
{
    public const string FileName = "keynova.desktop";
    public const string IconName = "keynova";
    public const string Name = "Keynova";
    public const string GenericName = "Launcher";
    public const string Comment = "Keyboard-first launcher for applications, commands and files";
    public const string Categories = "Utility;";
    public const string Keywords = "launcher;search;run;";

    private readonly Func<string, string?> _environment = environment ?? Environment.GetEnvironmentVariable;
    private readonly Func<Stream?> _icon = icon ?? (() => typeof(LinuxApplicationMenuService).Assembly.GetManifestResourceStream("keynova.png"));

    public bool IsSupported => true;

    /// <summary>$XDG_DATA_HOME, or ~/.local/share when it isn't set or isn't absolute (as the spec says to ignore it then).</summary>
    public string DataHome =>
        _environment("XDG_DATA_HOME") is { Length: > 0 } configured && Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(_environment("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

    public string FilePath => Path.Combine(DataHome, "applications", FileName);

    public string IconPath => Path.Combine(DataHome, "icons", "hicolor", "512x512", "apps", IconName + ".png");

    public bool IsEnabled()
    {
        if (DesktopEntry.Load(FilePath) is not { } entry || entry.Hidden || entry.NoDisplay)
        {
            return false;
        }

        // Left by a copy of Keynova at another location (an older AppImage, say): not ours, so turning it on rewrites it.
        return entry.Exec is { } exec && ExecLine.Parse(exec) is { } arguments && arguments.SequenceEqual(program);
    }

    public void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            File.Delete(FilePath);
            File.Delete(IconPath);
            return;
        }

        // The icon first: menus that notice the entry right away then find its icon too.
        WriteIcon();
        WriteAtomically(FilePath, Content(program));
    }

    /// <summary>The menu entry for <paramref name="program"/>; matches the one the packages install, apart from Exec.</summary>
    public static string Content(IReadOnlyList<string> program) => new StringBuilder()
        .Append("[Desktop Entry]\n")
        .Append("Type=Application\n")
        .Append("Name=").Append(Name).Append('\n')
        .Append("GenericName=").Append(GenericName).Append('\n')
        .Append("Comment=").Append(Comment).Append('\n')
        .Append("Exec=").Append(LinuxAutoStartService.ToExec(program)).Append('\n')
        .Append("Icon=").Append(IconName).Append('\n')
        .Append("Terminal=false\n")
        .Append("Categories=").Append(Categories).Append('\n')
        .Append("Keywords=").Append(Keywords).Append('\n')
        .Append("StartupNotify=false\n")
        .ToString();

    private void WriteIcon()
    {
        using var source = _icon() ?? throw new FileNotFoundException("Keynova's icon is missing from this build.");
        Directory.CreateDirectory(Path.GetDirectoryName(IconPath)!);
        var temporary = IconPath + ".tmp";
        using (var target = File.Create(temporary))
        {
            source.CopyTo(target);
        }

        File.Move(temporary, IconPath, overwrite: true);
    }

    private static void WriteAtomically(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temporary, path, overwrite: true);
    }
}
