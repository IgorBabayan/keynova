using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Linux.Desktop;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.Linux;

/// <summary>Runs a program with separate arguments (never through a shell) and returns its exit code and output.</summary>
public interface IProcessRunner
{
    /// <summary>Starts and forgets (applications).</summary>
    void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory);

    /// <summary>Runs to completion (system tools).</summary>
    (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout);
}

public sealed class ProcessRunner : IProcessRunner
{
    public void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        using var process = Process.Start(startInfo);
    }

    public (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        var startInfo = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{program} did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
            }

            return (-1, "Timed out.");
        }

        return (process.ExitCode, (output.Result + error.Result).Trim());
    }
}

/// <summary>Discovers .desktop applications and watches their folders for installs and uninstalls.</summary>
public sealed class LinuxApplicationDiscoveryService : IApplicationDiscoveryService, IDisposable
{
    private static readonly TimeSpan ChangeDebounce = TimeSpan.FromSeconds(2);

    private readonly ILogger _logger;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer _debounce;
    private readonly Lock _gate = new();
    private readonly IReadOnlyList<string> _directories;
    private readonly LinuxSession _session;
    private bool _watching;

    public LinuxApplicationDiscoveryService(ILogger<LinuxApplicationDiscoveryService>? logger = null, IReadOnlyList<string>? directories = null, LinuxSession? session = null)
    {
        _logger = logger ?? NullLogger<LinuxApplicationDiscoveryService>.Instance;
        _directories = directories ?? DesktopApplications.ApplicationDirectories();
        _session = session ?? LinuxSession.Current;
        _debounce = new Timer(_ => ApplicationsChanged?.Invoke(this, EventArgs.Empty));
    }

    public event EventHandler? ApplicationsChanged;

    public Task<IReadOnlyList<AppEntry>> DiscoverAsync(IReadOnlyList<string> additionalDirectories, CancellationToken cancellationToken)
    {
        EnsureWatching();
        return Task.Run<IReadOnlyList<AppEntry>>(() =>
        {
            var locale = DesktopEntry.UserLocale();
            var apps = DesktopApplications.Scan(_directories, _session.Desktops, locale, cancellationToken).ToList();
            apps.AddRange(DesktopApplications.ScanFolders(additionalDirectories, _session.Desktops, locale, cancellationToken));
            return apps;
        }, cancellationToken);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var watcher in _watchers)
            {
                watcher.Dispose();
            }

            _watchers.Clear();
        }

        _debounce.Dispose();
    }

    private void EnsureWatching()
    {
        lock (_gate)
        {
            if (_watching)
            {
                return;
            }

            _watching = true;
            foreach (var directory in _directories.Where(Directory.Exists))
            {
                try
                {
                    var watcher = new FileSystemWatcher(directory, "*.desktop")
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                    };
                    watcher.Created += OnChanged;
                    watcher.Deleted += OnChanged;
                    watcher.Renamed += OnChanged;
                    watcher.Changed += OnChanged;
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    // inotify watch limits can be reached on systems with many folders.
                    _logger.LogWarning(ex, "Cannot watch {Folder} for application changes", directory);
                }
            }
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => _debounce.Change(ChangeDebounce, Timeout.InfiniteTimeSpan);
}

/// <summary>
/// Starts .desktop applications by running their Exec line as separate arguments, in a terminal when the entry
/// asks for one. Never elevates: GUI programs can't run as root safely on Linux.
/// </summary>
public sealed class LinuxApplicationLauncher(IProcessRunner? runner = null, IShellService? shell = null, ILogger<LinuxApplicationLauncher>? logger = null, Func<string, string?>? environment = null) : IApplicationLauncher
{
    private readonly IProcessRunner _runner = runner ?? new ProcessRunner();
    private readonly ILogger _logger = logger ?? NullLogger<LinuxApplicationLauncher>.Instance;
    private readonly Func<string, string?> _environment = environment ?? Environment.GetEnvironmentVariable;

    public bool CanElevate(AppEntry entry) => false;

    public bool CanRevealLocation(AppEntry entry) => Path.IsPathFullyQualified(entry.ExecutablePath ?? entry.LaunchTarget);

    public Task<LaunchResult> LaunchAsync(AppEntry entry, bool elevated, CancellationToken cancellationToken)
    {
        if (elevated)
        {
            return Task.FromResult(LaunchResult.Failed("Running applications as administrator is not available on Linux."));
        }

        return Task.Run(() => Launch(entry), cancellationToken);
    }

    public Task<LaunchResult> RevealLocationAsync(AppEntry entry, CancellationToken cancellationToken) =>
        (shell ?? new ShellService()).RevealPathAsync(entry.ExecutablePath ?? entry.LaunchTarget, cancellationToken);

    /// <summary>The command line for <paramref name="entry"/>: the parsed Exec line, wrapped in a terminal if needed.</summary>
    public (string Program, IReadOnlyList<string> Arguments, string? WorkingDirectory)? BuildCommand(AppEntry entry)
    {
        if (!entry.LaunchTarget.EndsWith(".desktop", StringComparison.Ordinal))
        {
            return (entry.LaunchTarget, SplitArguments(entry.Arguments), entry.WorkingDirectory);
        }

        if (DesktopEntry.Load(entry.LaunchTarget) is not { Exec: { } exec } desktopEntry
            || ExecLine.Parse(exec, entry.DisplayName, desktopEntry.Icon, entry.LaunchTarget) is not { Count: > 0 } arguments)
        {
            return null;
        }

        var argv = arguments.Concat(SplitArguments(entry.Arguments)).ToList();
        if (desktopEntry.Terminal)
        {
            if (Terminal() is not { } terminal)
            {
                return null;
            }

            argv = [.. terminal.Prefix, .. argv];
            return (terminal.Program, argv, desktopEntry.WorkingDirectory);
        }

        return (argv[0], argv.Skip(1).ToArray(), desktopEntry.WorkingDirectory);
    }

    /// <summary>The user's terminal: $TERMINAL, the Debian alternative, then common ones, with how each takes a command.</summary>
    public (string Program, IReadOnlyList<string> Prefix)? Terminal()
    {
        (string Name, string[] Prefix)[] known =
        [
            ("x-terminal-emulator", ["-e"]),
            ("gnome-terminal", ["--"]),
            ("kgx", ["--"]),
            ("konsole", ["-e"]),
            ("xfce4-terminal", ["-x"]),
            ("alacritty", ["-e"]),
            ("kitty", []),
            ("foot", []),
            ("wezterm", ["start", "--"]),
            ("tilix", ["-e"]),
            ("xterm", ["-e"]),
        ];
        if (_environment("TERMINAL") is { Length: > 0 } preferred && PathLookup.Find(preferred, _environment("PATH")) is { } preferredPath)
        {
            var name = Path.GetFileName(preferredPath);
            return (preferredPath, known.FirstOrDefault(k => k.Name == name).Prefix ?? ["-e"]);
        }

        foreach (var (name, prefix) in known)
        {
            if (PathLookup.Find(name, _environment("PATH")) is { } found)
            {
                return (found, prefix);
            }
        }

        return null;
    }

    private LaunchResult Launch(AppEntry entry)
    {
        if (BuildCommand(entry) is not { } command)
        {
            return LaunchResult.Failed(entry.LaunchTarget.EndsWith(".desktop", StringComparison.Ordinal) && DesktopEntry.Load(entry.LaunchTarget)?.Terminal == true
                ? $"{entry.DisplayName} runs in a terminal, and no terminal was found. Set $TERMINAL or install one."
                : $"{entry.DisplayName} can't be started: its launcher file is missing or invalid.");
        }

        var program = PathLookup.Find(command.Program, _environment("PATH"));
        if (program is null)
        {
            return LaunchResult.Failed($"{entry.DisplayName} is not installed ({command.Program} was not found).");
        }

        try
        {
            _runner.Start(program, command.Arguments, command.WorkingDirectory);
            return LaunchResult.Success;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            _logger.LogWarning(ex, "Failed to start {App}", entry.DisplayName);
            return LaunchResult.Failed($"Couldn't start {entry.DisplayName}: {ex.Message}");
        }
    }

    private static IReadOnlyList<string> SplitArguments(string? arguments) =>
        string.IsNullOrWhiteSpace(arguments) ? [] : ExecLine.Parse(arguments) ?? [];
}

/// <summary>XDG autostart: ~/.config/autostart/keynova.desktop. The file is the source of truth.</summary>
public sealed class LinuxAutoStartService(IReadOnlyList<string> command, Func<string, string?>? environment = null) : IAutoStartService
{
    public const string FileName = "keynova.desktop";

    private readonly Func<string, string?> _environment = environment ?? Environment.GetEnvironmentVariable;

    public bool IsSupported => true;

    public string FilePath
    {
        get
        {
            var config = _environment("XDG_CONFIG_HOME") is { Length: > 0 } configured
                ? configured
                : Path.Combine(_environment("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(config, "autostart", FileName);
        }
    }

    /// <summary>The program and arguments that start Keynova hidden.</summary>
    public static IReadOnlyList<string> BuildCommand(string processPath, string? entryAssemblyPath) =>
        Path.GetFileNameWithoutExtension(processPath) == "dotnet" && !string.IsNullOrEmpty(entryAssemblyPath)
            ? [processPath, entryAssemblyPath, "--hide"]
            : [processPath, "--hide"];

    public bool IsEnabled()
    {
        if (DesktopEntry.Load(FilePath) is not { } entry || entry.Hidden || string.Equals(entry.Get("X-GNOME-Autostart-enabled"), "false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Left over from a copy of Keynova at another location: not ours.
        return entry.Exec is { } exec && ExecLine.Parse(exec) is { } arguments && arguments.SequenceEqual(command);
    }

    public void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var content = new StringBuilder()
            .Append("[Desktop Entry]\n")
            .Append("Type=Application\n")
            .Append("Name=Keynova\n")
            .Append("Comment=Keyboard-first launcher\n")
            .Append("Exec=").Append(ToExec(command)).Append('\n')
            .Append("Terminal=false\n")
            .Append("X-GNOME-Autostart-enabled=true\n")
            .ToString();
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, FilePath, overwrite: true);
    }

    /// <summary>Quotes arguments for an Exec value: exec quoting first, then the general string escapes.</summary>
    public static string ToExec(IReadOnlyList<string> arguments) =>
        string.Join(' ', arguments.Select(argument =>
        {
            var needsQuotes = argument.Length == 0 || argument.Any(c => char.IsWhiteSpace(c) || "\"'\\><~|&;$*?#()`".Contains(c));
            var exec = needsQuotes
                ? "\"" + argument.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$") + "\""
                : argument;
            return exec.Replace("\\", "\\\\");
        }));
}

/// <summary>Lock, sleep, sign out, restart and shut down through systemd-logind; polkit decides what is allowed.</summary>
public sealed class LinuxPowerService(IProcessRunner? runner = null, Func<string, string?>? environment = null, Func<string, bool>? exists = null, ILogger<LinuxPowerService>? logger = null) : ISystemPowerService
{
    private readonly IProcessRunner _runner = runner ?? new ProcessRunner();
    private readonly Func<string, string?> _environment = environment ?? Environment.GetEnvironmentVariable;
    private readonly Func<string, bool> _exists = exists ?? Directory.Exists;
    private readonly ILogger _logger = logger ?? NullLogger<LinuxPowerService>.Instance;

    public bool IsSupported(PowerAction action) => Command(action) is { } command && PathLookup.Find(command.Program, _environment("PATH")) is not null;

    /// <summary>The systemd command for <paramref name="action"/>; null when systemd isn't running (or no session for sign out).</summary>
    public (string Program, IReadOnlyList<string> Arguments)? Command(PowerAction action)
    {
        if (!_exists("/run/systemd/system"))
        {
            return null;
        }

        var session = _environment("XDG_SESSION_ID");
        return action switch
        {
            PowerAction.Lock => ("loginctl", string.IsNullOrEmpty(session) ? ["lock-session"] : ["lock-session", session]),
            PowerAction.Sleep => ("systemctl", ["suspend"]),
            PowerAction.SignOut => string.IsNullOrEmpty(session) ? null : ("loginctl", ["terminate-session", session]),
            PowerAction.Restart => ("systemctl", ["reboot"]),
            PowerAction.ShutDown => ("systemctl", ["poweroff"]),
            _ => null,
        };
    }

    public Task<LaunchResult> ExecuteAsync(PowerAction action, CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (Command(action) is not { } command || PathLookup.Find(command.Program, _environment("PATH")) is not { } program)
        {
            return LaunchResult.Failed("This isn't available here (systemd is required).");
        }

        _logger.LogInformation("Running system action {Action}", action);
        try
        {
            var (exitCode, output) = _runner.Run(program, command.Arguments, TimeSpan.FromSeconds(30));
            return exitCode == 0
                ? LaunchResult.Success
                : LaunchResult.Failed(string.IsNullOrEmpty(output) ? $"The system refused (exit code {exitCode})." : output);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return LaunchResult.Failed(ex.Message);
        }
    }, cancellationToken);
}

/// <summary>Reads "reduce motion" from GNOME (enable-animations) or KDE (AnimationDurationFactor = 0). Cached briefly.</summary>
public sealed class LinuxSystemPreferences(IProcessRunner? runner = null, TimeProvider? time = null, Func<string, string?>? environment = null) : ISystemPreferences
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    private readonly IProcessRunner _runner = runner ?? new ProcessRunner();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Func<string, string?> _environment = environment ?? Environment.GetEnvironmentVariable;
    private readonly Lock _gate = new();
    private (bool Value, DateTimeOffset At)? _cached;

    public bool PrefersReducedMotion
    {
        get
        {
            lock (_gate)
            {
                if (_cached is { } cached && _time.GetUtcNow() - cached.At < CacheFor)
                {
                    return cached.Value;
                }
            }

            var value = Read();
            lock (_gate)
            {
                _cached = (value, _time.GetUtcNow());
            }

            return value;
        }
    }

    private bool Read()
    {
        try
        {
            if (PathLookup.Find("gsettings", _environment("PATH")) is { } gsettings)
            {
                var (code, output) = _runner.Run(gsettings, ["get", "org.gnome.desktop.interface", "enable-animations"], TimeSpan.FromSeconds(2));
                if (code == 0 && output.Trim() is "false" or "true")
                {
                    return output.Trim() == "false";
                }
            }

            foreach (var tool in new[] { "kreadconfig6", "kreadconfig5" })
            {
                if (PathLookup.Find(tool, _environment("PATH")) is { } kread)
                {
                    var (code, output) = _runner.Run(kread, ["--file", "kdeglobals", "--group", "KDE", "--key", "AnimationDurationFactor"], TimeSpan.FromSeconds(2));
                    if (code == 0 && double.TryParse(output.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var factor))
                    {
                        return factor == 0;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
        }

        return false;
    }
}
