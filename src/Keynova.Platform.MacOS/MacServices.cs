using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Platform.MacOS.Bundles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.MacOS;

/// <summary>Finds .app bundles and watches the application folders for installs and removals.</summary>
public sealed class MacApplicationDiscoveryService : IApplicationDiscoveryService, IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2);
    private readonly ILogger _logger;
    private readonly IReadOnlyList<string> _directories;
    private readonly IReadOnlyList<string> _extraBundles;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer _debounce;

    public MacApplicationDiscoveryService(ILogger<MacApplicationDiscoveryService>? logger = null, IReadOnlyList<string>? directories = null, IReadOnlyList<string>? extraBundles = null)
    {
        _logger = logger ?? NullLogger<MacApplicationDiscoveryService>.Instance;
        _directories = directories ?? AppBundles.ApplicationDirectories();
        _extraBundles = extraBundles ?? (directories is null ? AppBundles.ExtraBundles : []);
        _debounce = new Timer(_ => ApplicationsChanged?.Invoke(this, EventArgs.Empty));
        foreach (var directory in _directories.Where(Directory.Exists))
        {
            try
            {
                // Bundles are directories; watching names (not contents) of the top two levels is cheap.
                var watcher = new FileSystemWatcher(directory)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.DirectoryName,
                };
                watcher.Created += OnChanged;
                watcher.Deleted += OnChanged;
                watcher.Renamed += OnChanged;
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                _logger.LogDebug(ex, "Not watching {Directory}", directory);
            }
        }
    }

    public event EventHandler? ApplicationsChanged;

    public Task<IReadOnlyList<AppEntry>> DiscoverAsync(IReadOnlyList<string> additionalDirectories, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<AppEntry>>(
            () =>
            {
                var languages = AppBundles.LanguageFolders();
                var apps = AppBundles.Scan(_directories, _extraBundles, languages, cancellationToken).ToList();
                apps.AddRange(AppBundles.ScanFolders(additionalDirectories, languages, cancellationToken));
                return apps;
            },
            cancellationToken);

    public void Dispose()
    {
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }

        _debounce.Dispose();
    }

    private void OnChanged(object sender, FileSystemEventArgs e)
    {
        if (e.Name?.EndsWith(".app", StringComparison.OrdinalIgnoreCase) == true || (e is RenamedEventArgs r && r.OldName?.EndsWith(".app", StringComparison.OrdinalIgnoreCase) == true))
        {
            _debounce.Change(Debounce, Timeout.InfiniteTimeSpan);
        }
    }
}

/// <summary>Opens bundles with /usr/bin/open (Launch Services), which also brings a running app forward.</summary>
public sealed class MacApplicationLauncher(IProcessRunner runner, IShellService? shell = null, ILogger<MacApplicationLauncher>? logger = null) : IApplicationLauncher
{
    public const string Open = "/usr/bin/open";
    private readonly ILogger _logger = logger ?? NullLogger<MacApplicationLauncher>.Instance;
    private readonly IShellService _shell = shell ?? new ShellService();

    public bool CanElevate(AppEntry entry) => false;

    public bool CanRevealLocation(AppEntry entry) => Path.IsPathFullyQualified(entry.LaunchTarget);

    /// <summary>The program and arguments that open <paramref name="entry"/>; never through a shell.</summary>
    public static (string Program, IReadOnlyList<string> Arguments)? BuildCommand(AppEntry entry)
    {
        var target = entry.LaunchTarget;
        var arguments = SplitArguments(entry.Arguments);
        if (target.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".app/", StringComparison.OrdinalIgnoreCase))
        {
            return arguments.Count == 0 ? (Open, [target]) : (Open, [target, "--args", .. arguments]);
        }

        return (target, arguments);
    }

    public Task<LaunchResult> LaunchAsync(AppEntry entry, bool elevated, CancellationToken cancellationToken)
    {
        if (elevated)
        {
            return Task.FromResult(LaunchResult.Failed("Keynova can't open apps as an administrator on macOS."));
        }

        var isBundle = entry.LaunchTarget.EndsWith(".app", StringComparison.OrdinalIgnoreCase);
        if (isBundle ? !Directory.Exists(entry.LaunchTarget) : !File.Exists(entry.LaunchTarget))
        {
            return Task.FromResult(LaunchResult.Failed($"{entry.DisplayName} is no longer installed."));
        }

        var (program, arguments) = BuildCommand(entry)!.Value;
        return Task.Run(
            () =>
            {
                try
                {
                    if (!isBundle)
                    {
                        runner.Start(program, arguments, entry.WorkingDirectory ?? Path.GetDirectoryName(program));
                        return LaunchResult.Success;
                    }

                    // open returns as soon as Launch Services accepts the request, with a reason when it can't.
                    var (code, output) = runner.Run(program, arguments, TimeSpan.FromSeconds(15));
                    if (code == 0)
                    {
                        return LaunchResult.Success;
                    }

                    _logger.LogWarning("open {App} failed ({Code}): {Output}", entry.DisplayName, code, output);
                    return LaunchResult.Failed(output.Length > 0 ? $"Couldn't open {entry.DisplayName}: {output}" : $"Couldn't open {entry.DisplayName}.");
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
                {
                    _logger.LogWarning(ex, "Couldn't start {App}", entry.DisplayName);
                    return LaunchResult.Failed($"Couldn't open {entry.DisplayName}: {ex.Message}");
                }
            },
            cancellationToken);
    }

    public Task<LaunchResult> RevealLocationAsync(AppEntry entry, CancellationToken cancellationToken) =>
        _shell.RevealPathAsync(entry.LaunchTarget, cancellationToken);

    /// <summary>Splits on spaces, keeping "quoted parts" together.</summary>
    internal static IReadOnlyList<string> SplitArguments(string? arguments)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return result;
        }

        var current = new StringBuilder();
        var quoted = false;
        var any = false;
        foreach (var c in arguments)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    any = false;
                }
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }

        if (any)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}

/// <summary>
/// Launch at login with a per-user LaunchAgent (~/Library/LaunchAgents). This works for unsigned builds,
/// unlike SMAppService; macOS lists it under System Settings → General → Login Items.
/// </summary>
public sealed class MacAutoStartService(IReadOnlyList<string> command, string? home = null) : IAutoStartService
{
    public const string Label = "io.github.igorbabayan.keynova";

    public string FilePath { get; } = Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", Label + ".plist");

    public bool IsSupported => true;

    /// <summary>The hidden-start command for this copy: the app's executable, or dotnet and the entry assembly.</summary>
    public static IReadOnlyList<string> BuildCommand(string processPath, string? entryAssemblyPath) =>
        Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(entryAssemblyPath)
            ? [processPath, entryAssemblyPath, "--hide"]
            : [processPath, "--hide"];

    public bool IsEnabled() =>
        PropertyList.Load(FilePath) is IReadOnlyDictionary<string, object?> agent
        && !agent.GetBool("Disabled")
        && agent.GetBool("RunAtLoad")
        && agent.TryGetValue("ProgramArguments", out var value)
        && value is IReadOnlyList<object?> arguments
        && arguments.SequenceEqual(command);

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

        var agent = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Label"] = Label,
            ["ProgramArguments"] = command.Cast<object?>().ToArray(),
            ["RunAtLoad"] = true,
            ["ProcessType"] = "Interactive",
            ["LimitLoadToSessionType"] = "Aqua",
        };
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, PropertyList.ToXml(agent), new UTF8Encoding(false));
        File.Move(temporary, FilePath, overwrite: true);
    }
}

/// <summary>
/// Lock through the login framework (what the Lock Screen menu item uses), sleep through pmset, and
/// sign out, restart and shut down by asking loginwindow, which lets apps save their work first.
/// macOS asks once before Keynova may send those requests (Automation permission).
/// </summary>
public sealed partial class MacPowerService(IProcessRunner runner, ILogger<MacPowerService>? logger = null, Func<string, bool>? exists = null) : ISystemPowerService
{
    public const string LoginFramework = "/System/Library/PrivateFrameworks/login.framework/Versions/Current/login";
    private readonly ILogger _logger = logger ?? NullLogger<MacPowerService>.Instance;
    private readonly Func<string, bool> _exists = exists ?? File.Exists;

    public bool IsSupported(PowerAction action) => action switch
    {
        PowerAction.Lock => OperatingSystem.IsMacOS() && _exists(LoginFramework),
        PowerAction.Sleep => _exists("/usr/bin/pmset"),
        _ => _exists("/usr/bin/osascript"),
    };

    /// <summary>The command for every action except Lock, which is a direct call.</summary>
    public static (string Program, IReadOnlyList<string> Arguments)? BuildCommand(PowerAction action) => action switch
    {
        PowerAction.Sleep => ("/usr/bin/pmset", ["sleepnow"]),
        PowerAction.SignOut => ("/usr/bin/osascript", ["-e", "tell application \"loginwindow\" to «event aevtrlgo»"]),
        PowerAction.Restart => ("/usr/bin/osascript", ["-e", "tell application \"loginwindow\" to «event aevtrrst»"]),
        PowerAction.ShutDown => ("/usr/bin/osascript", ["-e", "tell application \"loginwindow\" to «event aevtrsdn»"]),
        _ => null,
    };

    public Task<LaunchResult> ExecuteAsync(PowerAction action, CancellationToken cancellationToken)
    {
        if (!IsSupported(action))
        {
            return Task.FromResult(LaunchResult.Failed("This Mac doesn't offer that action to apps."));
        }

        return Task.Run(
            () =>
            {
                if (action == PowerAction.Lock)
                {
                    return LockNow();
                }

                var (program, arguments) = BuildCommand(action)!.Value;
                try
                {
                    var (code, output) = runner.Run(program, arguments, TimeSpan.FromSeconds(30));
                    if (code == 0)
                    {
                        return LaunchResult.Success;
                    }

                    _logger.LogWarning("{Action} failed ({Code}): {Output}", action, code, output);
                    return LaunchResult.Failed(Explain(output));
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    return LaunchResult.Failed(ex.Message);
                }
            },
            cancellationToken);
    }

    /// <summary>Turns AppleScript's errors into something a person can act on.</summary>
    public static string Explain(string output) =>
        output.Contains("-1743", StringComparison.Ordinal)
            ? "macOS didn't allow Keynova to do this. Allow it in System Settings → Privacy & Security → Automation."
            : output.Contains("-128", StringComparison.Ordinal)
                ? "An app cancelled it (it may have unsaved work)."
                : output.Length > 0 ? output : "macOS refused.";

    private LaunchResult LockNow()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return LaunchResult.Failed("Locking needs macOS.");
        }

        try
        {
            var library = NativeLibrary.Load(LoginFramework);
            try
            {
                if (!NativeLibrary.TryGetExport(library, "SACLockScreenImmediate", out var function))
                {
                    return LaunchResult.Failed("This version of macOS doesn't let apps lock the screen.");
                }

                unsafe
                {
                    return ((delegate* unmanaged<int>)function)() == 0 ? LaunchResult.Success : LaunchResult.Failed("macOS refused to lock the screen.");
                }
            }
            finally
            {
                NativeLibrary.Free(library);
            }
        }
        catch (DllNotFoundException)
        {
            return LaunchResult.Failed("This version of macOS doesn't let apps lock the screen.");
        }
    }
}

/// <summary>Processor, memory and disks the macOS way (sysctl and mounted volumes).</summary>
public sealed partial class MacSystemInfoService : SystemInfoService
{
    protected override string? GetProcessorName() => Sysctl("machdep.cpu.brand_string");

    protected override (ulong Total, ulong? Available)? GetMemory() =>
        SysctlUInt64("hw.memsize") is { } total and > 0 ? (total, null) : base.GetMemory();

    /// <summary>The startup disk and other mounted volumes; the system's own volumes are hidden.</summary>
    protected override IEnumerable<(string Name, ulong Free, ulong Total)> GetDrives()
    {
        var mounts = new List<string> { "/" };
        try
        {
            mounts.AddRange(Directory.GetDirectories("/Volumes").Where(v => !IsLinkToRoot(v)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        foreach (var mount in mounts)
        {
            (string, ulong, ulong)? item = null;
            try
            {
                var drive = new DriveInfo(mount);
                if (drive.IsReady && drive.TotalSize >= 1L << 30)
                {
                    item = (mount == "/" ? "Macintosh HD" : Path.GetFileName(mount), (ulong)drive.AvailableFreeSpace, (ulong)drive.TotalSize);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }

            if (item is { } value)
            {
                yield return value;
            }
        }
    }

    private static bool IsLinkToRoot(string path)
    {
        try
        {
            return new DirectoryInfo(path).LinkTarget is "/" ;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static unsafe string? Sysctl(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return null;
        }

        nuint length = 0;
        if (sysctlbyname(name, null, &length, null, 0) != 0 || length is 0 or > 1024)
        {
            return null;
        }

        var buffer = stackalloc byte[(int)length];
        return sysctlbyname(name, buffer, &length, null, 0) == 0 ? Marshal.PtrToStringUTF8((nint)buffer)?.Trim() : null;
    }

    private static unsafe ulong? SysctlUInt64(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return null;
        }

        ulong value = 0;
        nuint length = sizeof(ulong);
        return sysctlbyname(name, &value, &length, null, 0) == 0 ? value : null;
    }

    [LibraryImport("/usr/lib/libSystem.B.dylib", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int sysctlbyname(string name, void* oldValue, nuint* oldLength, void* newValue, nuint newLength);
}
