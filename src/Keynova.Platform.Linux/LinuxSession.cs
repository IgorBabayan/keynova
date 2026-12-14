namespace Keynova.Platform.Linux;

/// <summary>What the desktop session offers. X11 features are used only in an X11 session, never through XWayland.</summary>
public sealed record LinuxSession(bool IsWayland, bool HasX11Display, IReadOnlyList<string> Desktops)
{
    public static LinuxSession Current { get; } = Detect(Environment.GetEnvironmentVariable, File.Exists);

    public bool IsX11 => HasX11Display && !IsWayland;

    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="exists">
    /// Checks that a path exists. When given, a Wayland session that only the environment claims (a stale
    /// XDG_SESSION_TYPE or WAYLAND_DISPLAY inherited by an X11 desktop such as Cutefish) is confirmed against the
    /// compositor's socket, so X11 features aren't turned off in a real X11 session.
    /// </param>
    public static LinuxSession Detect(Func<string, string?> environment, Func<string, bool>? exists = null)
    {
        var type = environment("XDG_SESSION_TYPE");
        var waylandDisplay = environment("WAYLAND_DISPLAY");
        var hasDisplay = !string.IsNullOrEmpty(environment("DISPLAY"));
        var wayland = string.Equals(type, "wayland", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(type, "x11", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(waylandDisplay));
        if (wayland && hasDisplay && exists is not null && WaylandSocket(environment("XDG_RUNTIME_DIR"), waylandDisplay) is { } socket && !exists(socket))
        {
            wayland = false;
        }

        var desktops = (environment("XDG_CURRENT_DESKTOP") ?? string.Empty)
            .Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new LinuxSession(wayland, hasDisplay, desktops);
    }

    /// <summary>Where a Wayland client would connect (wayland-0 by default), or null when that can't be known.</summary>
    private static string? WaylandSocket(string? runtimeDirectory, string? display)
    {
        var name = string.IsNullOrEmpty(display) ? "wayland-0" : display;
        if (Path.IsPathRooted(name))
        {
            return name;
        }

        return string.IsNullOrEmpty(runtimeDirectory) ? null : Path.Combine(runtimeDirectory, name);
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
