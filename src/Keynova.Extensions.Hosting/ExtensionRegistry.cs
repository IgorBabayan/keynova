using Keynova.Application.Commands;
using Keynova.Application.Extensions;
using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Extensions.Hosting;

/// <summary>Where extensions live: shipped with Keynova, installed by the user, and their private data.</summary>
public sealed record ExtensionDirectories(string Bundled, string User, string Data)
{
    public static ExtensionDirectories For(string dataDirectory) => new(
        BundledDirectory(AppContext.BaseDirectory),
        Path.Combine(dataDirectory, "extensions"),
        Path.Combine(dataDirectory, "extension-data"));

    /// <summary>
    /// The extensions shipped with Keynova: beside the program, or in Keynova.app's Contents/Resources (the program
    /// runs from Contents/MacOS, which holds only code: codesign takes a folder there with a dot in its name, such
    /// as keynova.themes, for a nested bundle and refuses to sign the app).
    /// </summary>
    public static string BundledDirectory(string programDirectory)
    {
        var beside = Path.Combine(programDirectory, "extensions");
        if (Directory.Exists(beside))
        {
            return beside;
        }

        var resources = Path.GetFullPath(Path.Combine(programDirectory, "..", "Resources", "extensions"));
        return Directory.Exists(resources) ? resources : beside;
    }
}

public sealed record InstalledExtension(string Directory, bool IsBundled, ExtensionManifest? Manifest, string? Error, ExtensionState State)
{
    public string Id => Manifest?.Id ?? System.IO.Path.GetFileName(Directory);

    public string Name => Manifest?.Name ?? System.IO.Path.GetFileName(Directory);
}

/// <summary>
/// The installed extensions. Reads manifests only (nothing runs at startup), offers enabled extensions' commands
/// to search and their colour schemes to the theme, and keeps the user's approvals: an extension that runs code
/// is off until the user allows it with the permissions it asks for, and asks again when those change.
/// </summary>
public sealed class ExtensionRegistry : ICommandProvider, IColorSchemeProvider, IExtensionManager, IAsyncDisposable
{
    public const long MaxInstallBytes = 200L * 1024 * 1024;

    private readonly ExtensionDirectories _directories;
    private readonly ISettingsService _settings;
    private readonly IClipboardService _clipboard;
    private readonly IShellService _shell;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ExtensionHost> _hosts = new(StringComparer.Ordinal);

    /// <summary>Programs being stopped in the background (an extension was turned off or updated).</summary>
    private readonly List<Task> _stopping = [];
    private IReadOnlyList<InstalledExtension> _extensions = [];
    private IReadOnlyList<IKeynovaCommand> _commands = [];
    private IReadOnlyList<ColorScheme> _schemes = [];
    private ExtensionSettings _applied;

    public ExtensionRegistry(ExtensionDirectories directories, ISettingsService settings, IClipboardService clipboard, IShellService shell, ILogger<ExtensionRegistry>? logger = null)
    {
        _directories = directories;
        _settings = settings;
        _clipboard = clipboard;
        _shell = shell;
        _logger = logger ?? NullLogger<ExtensionRegistry>.Instance;
        _applied = settings.Current.Extensions;
        Scan();
        settings.Changed += OnSettingsChanged;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<InstalledExtension> Extensions
    {
        get
        {
            lock (_gate)
            {
                return _extensions;
            }
        }
    }

    IReadOnlyList<ExtensionInfo> IExtensionManager.Extensions => Extensions.Select(ToInfo).ToArray();

    public static ExtensionInfo ToInfo(InstalledExtension extension)
    {
        var manifest = extension.Manifest;
        var contributions = new List<string>();
        if (manifest is not null)
        {
            if (manifest.Commands.Count > 0)
            {
                contributions.Add(manifest.Commands.Count == 1 ? "1 command" : $"{manifest.Commands.Count} commands");
            }

            if (manifest.Themes.Count > 0)
            {
                contributions.Add("Themes: " + string.Join(", ", manifest.Themes.Select(t => t.Name)));
            }
        }

        return new ExtensionInfo(
            extension.Id,
            extension.Name,
            manifest?.Version,
            manifest?.Description,
            manifest?.Author,
            extension.IsBundled,
            manifest?.RunsCode == true,
            manifest?.Permissions.Select(ExtensionManifest.Describe).ToArray() ?? [],
            contributions,
            extension.State,
            extension.Error);
    }

    public IReadOnlyList<ColorScheme> Schemes
    {
        get
        {
            lock (_gate)
            {
                return _schemes;
            }
        }
    }

    public IReadOnlyList<IKeynovaCommand> GetCommands()
    {
        lock (_gate)
        {
            return _commands;
        }
    }

    /// <summary>Turns an extension on or off. Turning on one that runs code records the user's approval of it as it is now.</summary>
    public Task SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default)
    {
        var extension = Extensions.FirstOrDefault(e => e.Id == id && e.Manifest is not null)
            ?? throw new InvalidOperationException($"No extension {id}.");
        var manifest = extension.Manifest!;
        return _settings.UpdateAsync(
            s =>
            {
                var approvals = new Dictionary<string, string>(s.Extensions.Approvals, StringComparer.Ordinal);
                var disabled = s.Extensions.Disabled.Where(d => d != id).ToList();
                if (enabled && manifest.RunsCode)
                {
                    approvals[id] = manifest.ApprovalFingerprint;
                }
                else if (!enabled)
                {
                    approvals.Remove(id);
                    disabled.Add(id);
                }

                return s with { Extensions = new ExtensionSettings { Disabled = disabled, Approvals = approvals } };
            },
            cancellationToken);
    }

    /// <summary>Copies an extension folder into the user's extensions, replacing an older copy. Returns a problem, or null.</summary>
    public async Task<string?> InstallAsync(string sourceDirectory, CancellationToken cancellationToken = default)
    {
        ExtensionManifest manifest;
        try
        {
            manifest = ExtensionManifest.Load(sourceDirectory);
        }
        catch (ManifestException ex)
        {
            return ex.Message;
        }
        catch (IOException ex)
        {
            return ex.Message;
        }

        if (Extensions.Any(e => e.IsBundled && e.Id == manifest.Id))
        {
            return $"{manifest.Name} comes with Keynova and can't be replaced.";
        }

        var target = Path.Combine(_directories.User, manifest.Id);
        if (Path.GetFullPath(sourceDirectory).TrimEnd(Path.DirectorySeparatorChar) == Path.GetFullPath(target))
        {
            Scan();
            return null;
        }

        var staging = target + ".installing";
        await WaitForStopsAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(
                () =>
                {
                    if (Directory.Exists(staging))
                    {
                        Directory.Delete(staging, recursive: true);
                    }

                    Copy(sourceDirectory, staging, cancellationToken);
                    var stopping = Host(manifest.Id);
                    stopping?.StopAsync().GetAwaiter().GetResult();
                    if (Directory.Exists(target))
                    {
                        Directory.Delete(target, recursive: true);
                    }

                    Directory.Move(staging, target);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"Couldn't install {manifest.Name}: {ex.Message}";
        }

        _logger.LogInformation("Installed extension {Extension} {Version}", manifest.Id, manifest.Version);
        Scan();
        return null;
    }

    /// <summary>Removes a user-installed extension, its approval and its data.</summary>
    public async Task UninstallAsync(string id, CancellationToken cancellationToken = default)
    {
        var extension = Extensions.FirstOrDefault(e => e.Id == id && !e.IsBundled)
            ?? throw new InvalidOperationException("Only extensions you installed can be removed.");
        if (Host(id) is { } host)
        {
            await host.DisposeAsync().ConfigureAwait(false);
            lock (_gate)
            {
                _hosts.Remove(id);
            }
        }

        await WaitForStopsAsync().ConfigureAwait(false);
        await Task.Run(
            () =>
            {
                Directory.Delete(extension.Directory, recursive: true);
                var data = Path.Combine(_directories.Data, id);
                if (Directory.Exists(data))
                {
                    Directory.Delete(data, recursive: true);
                }
            },
            cancellationToken).ConfigureAwait(false);
        await _settings.UpdateAsync(
            s =>
            {
                var approvals = s.Extensions.Approvals.Where(p => p.Key != id).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                return s with { Extensions = new ExtensionSettings { Disabled = s.Extensions.Disabled.Where(d => d != id).ToArray(), Approvals = approvals } };
            },
            cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Removed extension {Extension}", id);
        Scan();
    }

    /// <summary>Reads every manifest again and rebuilds commands and schemes.</summary>
    public void Scan()
    {
        var found = new List<InstalledExtension>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var settings = _settings.Current.Extensions;
        foreach (var (root, bundled) in new[] { (_directories.Bundled, true), (_directories.User, false) })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var directory in Directory.GetDirectories(root).Where(d => !d.EndsWith(".installing", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
            {
                InstalledExtension extension;
                try
                {
                    var manifest = ExtensionManifest.Load(directory);
                    extension = !ids.Add(manifest.Id)
                        ? new InstalledExtension(directory, bundled, null, $"Another extension already uses the id {manifest.Id}.", ExtensionState.Broken)
                        : new InstalledExtension(directory, bundled, manifest, null, StateOf(manifest, settings));
                }
                catch (Exception ex) when (ex is ManifestException or IOException or UnauthorizedAccessException)
                {
                    extension = new InstalledExtension(directory, bundled, null, ex.Message, ExtensionState.Broken);
                    _logger.LogWarning("Extension in {Directory} can't be used: {Error}", directory, ex.Message);
                }

                found.Add(extension);
            }
        }

        Apply(found);
        _logger.LogInformation(
            "Extensions: {Count} installed, {Enabled} on, {Waiting} waiting for approval",
            found.Count,
            found.Count(e => e.State == ExtensionState.Enabled),
            found.Count(e => e.State == ExtensionState.NeedsApproval));
    }

    public static ExtensionState StateOf(ExtensionManifest manifest, ExtensionSettings settings)
    {
        if (settings.Disabled.Contains(manifest.Id, StringComparer.Ordinal))
        {
            return ExtensionState.Disabled;
        }

        if (manifest.RunsCode && (!settings.Approvals.TryGetValue(manifest.Id, out var approved) || approved != manifest.ApprovalFingerprint))
        {
            return ExtensionState.NeedsApproval;
        }

        return ExtensionState.Enabled;
    }

    public async ValueTask DisposeAsync()
    {
        _settings.Changed -= OnSettingsChanged;
        ExtensionHost[] hosts;
        lock (_gate)
        {
            hosts = [.. _hosts.Values];
            _hosts.Clear();
        }

        foreach (var host in hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }

        await WaitForStopsAsync().ConfigureAwait(false);
    }

    private void Apply(IReadOnlyList<InstalledExtension> extensions)
    {
        var commands = new List<IKeynovaCommand>();
        var schemes = new List<ColorScheme>();
        var stale = new List<ExtensionHost>();
        lock (_gate)
        {
            foreach (var extension in extensions)
            {
                if (extension is not { State: ExtensionState.Enabled, Manifest: { } manifest })
                {
                    continue;
                }

                schemes.AddRange(manifest.Themes.Select(t => new ColorScheme($"{manifest.Id}/{t.Id}", t.Name, t.IsDark, t.Colors, manifest.Name)));
                if (manifest.Commands.Count == 0)
                {
                    continue;
                }

                if (!_hosts.TryGetValue(manifest.Id, out var host) || host.Manifest != manifest)
                {
                    if (host is not null)
                    {
                        stale.Add(host);
                    }

                    host = new ExtensionHost(manifest, extension.Directory, Path.Combine(_directories.Data, manifest.Id), _clipboard, _shell, _logger);
                    _hosts[manifest.Id] = host;
                }

                commands.AddRange(manifest.Commands.Select(c => ExternalCommands.Create(host, c, _clipboard, _shell)));
            }

            // Programs of extensions that were turned off or removed stop now.
            foreach (var id in _hosts.Keys.Where(id => !extensions.Any(e => e is { State: ExtensionState.Enabled } && e.Id == id)).ToArray())
            {
                stale.Add(_hosts[id]);
                _hosts.Remove(id);
            }

            _extensions = extensions;
            _commands = commands;
            _schemes = schemes;
        }

        foreach (var host in stale.Distinct())
        {
            var stop = host.DisposeAsync().AsTask();
            lock (_stopping)
            {
                _stopping.RemoveAll(t => t.IsCompleted);
                _stopping.Add(stop);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Waits for programs being stopped, so their files can be replaced or deleted (Windows locks them).</summary>
    private async Task WaitForStopsAsync()
    {
        Task[] stopping;
        lock (_stopping)
        {
            stopping = [.. _stopping];
        }

        await Task.WhenAll(stopping).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private ExtensionHost? Host(string id)
    {
        lock (_gate)
        {
            return _hosts.GetValueOrDefault(id);
        }
    }

    private void OnSettingsChanged(object? sender, KeynovaSettings settings)
    {
        // Settings change often (a slider drag); only a change to the extension section rebuilds anything.
        if (Same(settings.Extensions, _applied))
        {
            return;
        }

        _applied = settings.Extensions;
        var extensions = Extensions.Select(e => e.Manifest is { } manifest ? e with { State = StateOf(manifest, settings.Extensions) } : e).ToArray();
        Apply(extensions);
    }

    private static bool Same(ExtensionSettings a, ExtensionSettings b) =>
        a.Disabled.SequenceEqual(b.Disabled, StringComparer.Ordinal)
        && a.Approvals.Count == b.Approvals.Count
        && a.Approvals.All(p => b.Approvals.TryGetValue(p.Key, out var value) && value == p.Value);

    /// <summary>Copies files (not links) up to <see cref="MaxInstallBytes"/>.</summary>
    private static void Copy(string source, string target, CancellationToken cancellationToken)
    {
        long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += new FileInfo(file).Length;
            if (total > MaxInstallBytes)
            {
                throw new IOException("The extension is larger than 200 MB.");
            }

            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(destination, File.GetUnixFileMode(file));
            }
        }
    }
}

public static class ExtensionServiceCollectionExtensions
{
    /// <summary>Registers the extension registry as a command provider and colour scheme provider.</summary>
    public static IServiceCollection AddKeynovaExtensions(this IServiceCollection services, Func<IServiceProvider, ExtensionDirectories> directories)
    {
        services.AddSingleton(sp => new ExtensionRegistry(
            directories(sp),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<IShellService>(),
            sp.GetService<ILogger<ExtensionRegistry>>()));
        services.AddSingleton<ICommandProvider>(sp => sp.GetRequiredService<ExtensionRegistry>());
        services.AddSingleton<IColorSchemeProvider>(sp => sp.GetRequiredService<ExtensionRegistry>());
        services.AddSingleton<IExtensionManager>(sp => sp.GetRequiredService<ExtensionRegistry>());
        return services;
    }
}
