namespace Keynova.Domain.Applications;

/// <summary>Where an application entry was discovered.</summary>
public enum ApplicationSource
{
    StartMenu,
    Manual,
    Store,
    DesktopEntry,
    Bundle,
}

/// <summary>An installed application that Keynova can search and launch.</summary>
public sealed record AppEntry
{
    /// <summary>Stable identifier, unique within one discovery result.</summary>
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>
    /// What the operating system is asked to open: a shortcut file, an executable,
    /// a package identifier, … Launching through it respects the app's intended launch mechanism.
    /// </summary>
    public required string LaunchTarget { get; init; }

    /// <summary>Resolved executable, when known. Used for search and "open location".</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>Arguments that are passed separately from <see cref="LaunchTarget"/>.</summary>
    public string? Arguments { get; init; }

    public string? WorkingDirectory { get; init; }

    public string? Description { get; init; }

    public string? IconPath { get; init; }

    public int IconIndex { get; init; }

    public IReadOnlyList<string> Keywords { get; init; } = [];

    public ApplicationSource Source { get; init; }
}
