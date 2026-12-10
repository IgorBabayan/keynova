namespace Keynova.Application.Extensions;

public enum ExtensionState
{
    /// <summary>Turned on: its themes are offered and its commands are in search.</summary>
    Enabled,

    /// <summary>Turned off in Settings.</summary>
    Disabled,

    /// <summary>Runs code and hasn't been allowed (or changed since it was).</summary>
    NeedsApproval,

    /// <summary>Its manifest is invalid; see <see cref="ExtensionInfo.Error"/>.</summary>
    Broken,
}

/// <summary>An installed extension as Settings shows it.</summary>
/// <param name="Permissions">What it may ask Keynova to do, in words.</param>
/// <param name="Contributions">What it adds, in words ("2 commands", "Night Owl theme").</param>
public sealed record ExtensionInfo(
    string Id,
    string Name,
    string? Version,
    string? Description,
    string? Author,
    bool IsBundled,
    bool RunsCode,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Contributions,
    ExtensionState State,
    string? Error);

/// <summary>Installs, removes, approves and turns extensions on and off.</summary>
public interface IExtensionManager
{
    event EventHandler? Changed;

    IReadOnlyList<ExtensionInfo> Extensions { get; }

    /// <summary>Turning on an extension that runs code records the user's approval of its current permissions.</summary>
    Task SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>Copies an extension folder in; returns a problem to show, or null.</summary>
    Task<string?> InstallAsync(string sourceDirectory, CancellationToken cancellationToken = default);

    Task UninstallAsync(string id, CancellationToken cancellationToken = default);
}
