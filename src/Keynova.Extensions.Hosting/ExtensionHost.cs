using System.Text.Json;
using System.Text.Json.Nodes;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Extensions.Hosting;

/// <summary>
/// Runs one extension's program on demand: started by the first command that needs it, stopped after a minute
/// without use, restarted after a crash. Answers the program's calls to Keynova, but only those its approved
/// permissions allow.
/// </summary>
public sealed class ExtensionHost : IAsyncDisposable
{
    /// <summary>An extension's program is stopped after this long without a request; it starts again when needed.</summary>
    public static TimeSpan IdleTimeout { get; internal set; } = TimeSpan.FromSeconds(60);
    public const string ProtocolVersion = "1";

    private readonly ExtensionManifest _manifest;
    private readonly string _directory;
    private readonly string _dataDirectory;
    private readonly IClipboardService _clipboard;
    private readonly IShellService _shell;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly Timer _idle;
    private ExtensionProcess? _process;
    private int _disposed;

    public ExtensionHost(ExtensionManifest manifest, string directory, string dataDirectory, IClipboardService clipboard, IShellService shell, ILogger? logger = null)
    {
        _manifest = manifest;
        _directory = directory;
        _dataDirectory = dataDirectory;
        _clipboard = clipboard;
        _shell = shell;
        _logger = logger ?? NullLogger.Instance;
        _idle = new Timer(_ => _ = StopAsync());
    }

    public ExtensionManifest Manifest => _manifest;

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>Calls the extension, starting it first if needed.</summary>
    public async Task<JsonElement> RequestAsync(string method, JsonNode? parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var process = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        _idle.Change(IdleTimeout, Timeout.InfiniteTimeSpan);
        return await process.RequestAsync(method, parameters, timeout, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        await _startLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_process is { } process)
            {
                // Still "running" until the process has exited.
                await process.DisposeAsync().ConfigureAwait(false);
                _process = null;
                _logger.LogDebug("Extension {Extension} stopped", _manifest.Id);
            }
        }
        finally
        {
            _startLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _idle.DisposeAsync().ConfigureAwait(false);
        await StopAsync().ConfigureAwait(false);
        _startLock.Dispose();
    }

    /// <summary>The program and arguments for <paramref name="main"/>, with the runtime found on this computer.</summary>
    public static (string Program, IReadOnlyList<string> Arguments) ResolveCommand(ExtensionMain main, string directory, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var root = Path.GetFullPath(directory);
        var target = Path.GetFullPath(Path.Combine(root, main.Path));
        if (!target.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ExtensionException("The extension's program is outside its folder.");
        }

        if (!File.Exists(target))
        {
            throw new ExtensionException($"The extension's program {main.Path} is missing.");
        }

        return main.Runtime switch
        {
            ExtensionRuntime.Executable => (target, main.Arguments),
            ExtensionRuntime.Dotnet => (DotnetHost(environment) ?? throw new ExtensionException("This extension needs .NET, which wasn't found."), [target, .. main.Arguments]),
            ExtensionRuntime.Node => (FindOnPath(environment("PATH"), "node") ?? throw new ExtensionException("This extension needs Node.js, which wasn't found."), [target, .. main.Arguments]),
            ExtensionRuntime.Python => (FindOnPath(environment("PATH"), "python3") ?? FindOnPath(environment("PATH"), "python")
                ?? throw new ExtensionException("This extension needs Python, which wasn't found."), [target, .. main.Arguments]),
            _ => throw new ExtensionException("Unknown runtime."),
        };
    }

    /// <summary>The environment an extension gets: enough to run, nothing of Keynova's own.</summary>
    public static IReadOnlyDictionary<string, string> BuildEnvironment(string dataDirectory, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in new[] { "PATH", "HOME", "USERPROFILE", "LANG", "LC_ALL", "TMPDIR", "TMP", "TEMP", "SystemRoot", "SYSTEMROOT", "windir", "APPDATA", "LOCALAPPDATA", "DOTNET_ROOT" })
        {
            if (environment(name) is { Length: > 0 } value)
            {
                result[name] = value;
            }
        }

        result["KEYNOVA_EXTENSION_DATA"] = dataDirectory;
        result["KEYNOVA_PROTOCOL"] = ProtocolVersion;
        return result;
    }

    private static string? DotnetHost(Func<string, string?> environment)
    {
        if (environment("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host))
        {
            return host;
        }

        if (Environment.ProcessPath is { } current && Path.GetFileNameWithoutExtension(current).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return current;
        }

        return FindOnPath(environment("PATH"), "dotnet");
    }

    internal static string? FindOnPath(string? path, string program)
    {
        foreach (var directory in (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in OperatingSystem.IsWindows() ? new[] { program + ".exe", program + ".cmd" } : [program])
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private async Task<ExtensionProcess> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        if (_process is { HasExited: false } running)
        {
            return running;
        }

        await _startLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_process is { HasExited: false } started)
            {
                return started;
            }

            if (_process is { } crashed)
            {
                _logger.LogWarning("Extension {Extension} had stopped; starting it again", _manifest.Id);
                await crashed.DisposeAsync().ConfigureAwait(false);
            }

            var (program, arguments) = ResolveCommand(_manifest.Main ?? throw new ExtensionException("This extension has no program."), _directory);
            Directory.CreateDirectory(_dataDirectory);
            var process = ExtensionProcess.Start(_manifest.Name, program, arguments, _directory, BuildEnvironment(_dataDirectory), HandleCallAsync, _logger);
            try
            {
                await process.RequestAsync(
                    "initialize",
                    new JsonObject
                    {
                        ["protocol"] = ProtocolVersion,
                        ["permissions"] = new JsonArray(_manifest.Permissions.Select(p => (JsonNode?)ExtensionManifest.PermissionName(p)).ToArray()),
                        ["dataDirectory"] = _dataDirectory,
                    },
                    TimeSpan.FromSeconds(10),
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await process.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            _logger.LogInformation("Extension {Extension} started", _manifest.Id);
            _process = process;
            return process;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new ExtensionException($"{_manifest.Name} couldn't start: {ex.Message}");
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>The extension calling Keynova. Anything not covered by an approved permission is refused.</summary>
    internal async Task<JsonNode?> HandleCallAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "clipboard/write":
                Require(ExtensionPermission.Clipboard);
                await _clipboard.SetTextAsync(StringParameter(parameters, "text", 1_000_000), cancellationToken).ConfigureAwait(false);
                return true;
            case "url/open":
                Require(ExtensionPermission.OpenUrls);
                var result = await _shell.OpenUrlAsync(WebUrl(StringParameter(parameters, "url", 8_000)), cancellationToken).ConfigureAwait(false);
                return result.Status == LaunchStatus.Success ? true : throw new ExtensionException(result.Error ?? "The link didn't open.");
            case "log":
                _logger.LogInformation("[{Extension}] {Message}", _manifest.Id, ExtensionProcess.Truncate(StringParameter(parameters, "message", 100_000), 500));
                return null;
            default:
                throw new ExtensionException($"Keynova has no \"{ExtensionProcess.Truncate(method, 60)}\".");
        }
    }

    internal static Uri WebUrl(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri
            : throw new ExtensionException("Only http and https links can be opened.");

    private void Require(ExtensionPermission permission)
    {
        if (!_manifest.Permissions.Contains(permission))
        {
            throw new ExtensionException($"{_manifest.Name} doesn't have permission to {ExtensionManifest.Describe(permission).ToLowerInvariant()}.");
        }
    }

    private static string StringParameter(JsonElement parameters, string name, int maxLength) =>
        parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { } text && text.Length <= maxLength
            ? text
            : throw new ExtensionException($"\"{name}\" is missing or too long.");
}
