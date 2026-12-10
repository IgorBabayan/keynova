namespace Keynova.Infrastructure;

/// <summary>Per-user directories following each operating system's conventions.</summary>
public sealed class AppPaths : Keynova.Application.Launcher.IAppDirectories
{
    public const string SettingsFileName = "settings.json";

    public const string HomeOverrideVariable = "KEYNOVA_HOME";

    public AppPaths(string configDirectory, string dataDirectory, string logDirectory, string? runtimeDirectory = null)
    {
        ConfigDirectory = configDirectory;
        DataDirectory = dataDirectory;
        LogDirectory = logDirectory;
        RuntimeDirectory = runtimeDirectory ?? dataDirectory;
    }

    /// <summary>Windows: %APPDATA%\Keynova · Linux: $XDG_CONFIG_HOME/keynova · macOS: ~/Library/Application Support/Keynova.</summary>
    public string ConfigDirectory { get; }

    /// <summary>Windows: %LOCALAPPDATA%\Keynova · Linux: $XDG_DATA_HOME/keynova · macOS: ~/Library/Application Support/Keynova.</summary>
    public string DataDirectory { get; }

    /// <summary>Windows: %LOCALAPPDATA%\Keynova\logs · Linux: $XDG_STATE_HOME/keynova/logs · macOS: ~/Library/Logs/Keynova.</summary>
    public string LogDirectory { get; }

    /// <summary>Private per-user directory for the instance socket. Linux: $XDG_RUNTIME_DIR/keynova when available.</summary>
    public string RuntimeDirectory { get; }

    public string SettingsFile => Path.Combine(ConfigDirectory, SettingsFileName);

    public static AppPaths CreateDefault() => Create(Environment.GetEnvironmentVariable);

    internal static AppPaths Create(Func<string, string?> getEnvironmentVariable)
    {
        // Portable mode (and test isolation): everything lives under one folder.
        if (getEnvironmentVariable(HomeOverrideVariable) is { Length: > 0 } portable && Path.IsPathRooted(portable))
        {
            return new AppPaths(Path.Combine(portable, "config"), Path.Combine(portable, "data"), Path.Combine(portable, "logs"), Path.Combine(portable, "run"));
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return new AppPaths(Path.Combine(roaming, "Keynova"), Path.Combine(local, "Keynova"), Path.Combine(local, "Keynova", "logs"));
        }

        if (OperatingSystem.IsMacOS())
        {
            var support = Path.Combine(home, "Library", "Application Support", "Keynova");
            return new AppPaths(support, support, Path.Combine(home, "Library", "Logs", "Keynova"));
        }

        string Xdg(string variable, string fallback) =>
            getEnvironmentVariable(variable) is { Length: > 0 } value && Path.IsPathRooted(value) ? value : Path.Combine(home, fallback);

        var data = Path.Combine(Xdg("XDG_DATA_HOME", Path.Combine(".local", "share")), "keynova");
        var runtime = getEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run && Path.IsPathRooted(run)
            ? Path.Combine(run, "keynova")
            : Path.Combine(data, "run");
        return new AppPaths(
            Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), "keynova"),
            data,
            Path.Combine(Xdg("XDG_STATE_HOME", Path.Combine(".local", "state")), "keynova", "logs"),
            runtime);
    }
}
