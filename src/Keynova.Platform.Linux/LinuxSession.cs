namespace Keynova.Platform.Linux;

/// <summary>What the desktop session offers. X11 features are used only in an X11 session, never through XWayland.</summary>
public sealed record LinuxSession(bool IsWayland, bool HasX11Display, IReadOnlyList<string> Desktops)
{
    public static LinuxSession Current { get; } = Detect(Environment.GetEnvironmentVariable);

    public bool IsX11 => HasX11Display && !IsWayland;

    public static LinuxSession Detect(Func<string, string?> environment)
    {
        var type = environment("XDG_SESSION_TYPE");
        var wayland = string.Equals(type, "wayland", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(type, "x11", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(environment("WAYLAND_DISPLAY")));
        var desktops = (environment("XDG_CURRENT_DESKTOP") ?? string.Empty)
            .Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new LinuxSession(wayland, !string.IsNullOrEmpty(environment("DISPLAY")), desktops);
    }
}

/// <summary>Finds programs on PATH, the way a shell would (without using one).</summary>
public static class PathLookup
{
    public static string? Find(string program, string? path = null)
    {
        if (string.IsNullOrWhiteSpace(program))
        {
            return null;
        }

        if (program.Contains('/'))
        {
            return IsExecutable(program) ? program : null;
        }

        foreach (var directory in (path ?? Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, program);
            if (IsExecutable(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static bool IsExecutable(string file)
    {
        try
        {
            return File.Exists(file)
                && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
